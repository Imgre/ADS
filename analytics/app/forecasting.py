"""Historical-data forecasting engine for the ambulance analytics API.

The engine is deliberately independent from FastAPI and persistence. It accepts
an already validated ``ForecastRequest`` and returns the agreed response DTO.
"""

from __future__ import annotations

from collections import defaultdict
from datetime import datetime, timedelta
from typing import DefaultDict, Sequence

import numpy as np
from sklearn.ensemble import RandomForestRegressor

from .schemas import ForecastItem, ForecastRequest, ForecastResponse

MODEL_NAME = "RandomForestRegressor"
MIN_HISTORY_HOURS = 45 * 24
VALIDATION_HOURS = 7 * 24
INTERVAL_QUANTILE = 0.90


class ForecastDataError(ValueError):
    """Raised when a valid DTO does not contain usable hourly history."""


def _build_features(timestamps: Sequence[datetime]) -> np.ndarray:
    """Build the small, interpretable feature set fixed by the specification."""
    return np.asarray(
        [
            [timestamp.hour, timestamp.weekday(), int(timestamp.weekday() >= 5)]
            for timestamp in timestamps
        ],
        dtype=np.float64,
    )


def _new_model() -> RandomForestRegressor:
    """Create a deterministic model with the agreed MVP parameters."""
    return RandomForestRegressor(
        n_estimators=80,
        max_depth=8,
        random_state=42,
        n_jobs=1,
    )


def _group_and_validate_history(
    request: ForecastRequest,
) -> dict[int, tuple[list[datetime], np.ndarray]]:
    """Sort and validate each district's complete, aligned hourly time series."""
    grouped: DefaultDict[int, list[tuple[datetime, int]]] = defaultdict(list)
    known_districts = {district.district_id for district in request.districts}

    for row in request.history:
        if row.district_id not in known_districts:
            # Normally prevented by ForecastRequest, retained for safe direct use.
            raise ForecastDataError(
                f"history contains unknown districtId {row.district_id}"
            )
        timestamp = row.hour_utc
        if timestamp.minute or timestamp.second or timestamp.microsecond:
            raise ForecastDataError(
                f"history timestamps for district {row.district_id} "
                "must be aligned to full hours"
            )
        grouped[row.district_id].append((timestamp, row.calls_count))

    result: dict[int, tuple[list[datetime], np.ndarray]] = {}
    reference_timestamps: list[datetime] | None = None

    for district in request.districts:
        district_id = district.district_id
        rows = sorted(grouped[district_id], key=lambda item: item[0])
        if not rows:
            raise ForecastDataError(
                f"Not enough historical samples for district {district_id}: no rows received"
            )

        timestamps = [timestamp for timestamp, _ in rows]
        for previous, current in zip(timestamps, timestamps[1:]):
            if current - previous != timedelta(hours=1):
                raise ForecastDataError(
                    f"history for district {district_id} must contain consecutive "
                    "hourly timestamps without gaps"
                )

        if reference_timestamps is None:
            reference_timestamps = timestamps
        elif timestamps != reference_timestamps:
            raise ForecastDataError(
                "all districts must contain the same hourly history timestamps"
            )

        result[district_id] = (
            timestamps,
            np.asarray([count for _, count in rows], dtype=np.float64),
        )

    if reference_timestamps is None:
        raise ForecastDataError("at least one district with history is required")

    for district_id, (timestamps, _) in result.items():
        if len(timestamps) < MIN_HISTORY_HOURS:
            raise ForecastDataError(
                f"Not enough historical samples for district {district_id}: "
                f"received {len(timestamps)}, at least {MIN_HISTORY_HOURS} hourly samples are required"
            )

    if request.start_at_utc <= reference_timestamps[-1]:
        raise ForecastDataError(
            "startAtUtc must be later than the latest historical hour"
        )

    return result


def build_forecast(request: ForecastRequest) -> ForecastResponse:
    """Train one Random Forest per district and forecast the next 12 hours.

    The final seven days are held out chronologically for evaluation. Their
    absolute errors determine the global MAE and each district's empirical
    90th-percentile error radius. The final model for each district is then
    fitted on its complete history.
    """
    district_history = _group_and_validate_history(request)

    all_absolute_errors: list[np.ndarray] = []
    district_error_radii: dict[int, float] = {}
    prepared_features: dict[int, np.ndarray] = {}

    for district_id, (timestamps, actual_calls) in district_history.items():
        features = _build_features(timestamps)
        split_index = len(timestamps) - VALIDATION_HOURS
        if split_index <= 0:
            # The 45-day guard above should make this unreachable.
            raise ForecastDataError(
                f"Not enough training data for district {district_id}"
            )

        evaluation_model = _new_model()
        evaluation_model.fit(features[:split_index], actual_calls[:split_index])
        validation_predictions = evaluation_model.predict(features[split_index:])
        absolute_errors = np.abs(
            actual_calls[split_index:] - validation_predictions
        )

        if not np.all(np.isfinite(absolute_errors)):
            raise ForecastDataError(
                f"model evaluation produced non-finite errors for district {district_id}"
            )

        all_absolute_errors.append(absolute_errors)
        district_error_radii[district_id] = float(
            np.quantile(absolute_errors, INTERVAL_QUANTILE)
        )
        prepared_features[district_id] = features

    response_items: list[ForecastItem] = []
    forecast_timestamps = [
        request.start_at_utc + timedelta(hours=offset)
        for offset in range(request.horizon_hours)
    ]
    forecast_features = _build_features(forecast_timestamps)

    for district in request.districts:
        district_id = district.district_id
        _, actual_calls = district_history[district_id]
        final_model = _new_model()
        final_model.fit(prepared_features[district_id], actual_calls)
        predictions = final_model.predict(forecast_features)
        error_radius = district_error_radii[district_id]

        for forecast_at, raw_prediction in zip(forecast_timestamps, predictions):
            predicted_calls = max(0.0, float(raw_prediction))
            lower_bound = max(0.0, predicted_calls - error_radius)
            upper_bound = predicted_calls + error_radius
            response_items.append(
                ForecastItem(
                    district_id=district_id,
                    forecast_at_utc=forecast_at,
                    predicted_calls=predicted_calls,
                    lower_bound=lower_bound,
                    upper_bound=upper_bound,
                )
            )

    global_mae = float(np.mean(np.concatenate(all_absolute_errors)))
    training_samples = sum(len(calls) for _, calls in district_history.values())

    return ForecastResponse(
        model_name=MODEL_NAME,
        mae=global_mae,
        training_samples=training_samples,
        horizon_hours=request.horizon_hours,
        items=response_items,
    )
