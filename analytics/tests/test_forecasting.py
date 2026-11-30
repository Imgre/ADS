from datetime import datetime, timedelta, timezone
import random

import pytest

from analytics.app.forecasting import (
    MIN_HISTORY_HOURS,
    MODEL_NAME,
    ForecastDataError,
    build_forecast,
)
from analytics.app.schemas import ForecastRequest


def make_forecast_request(
    *,
    district_ids: tuple[int, ...] = (1, 2),
    hours: int = MIN_HISTORY_HOURS,
) -> ForecastRequest:
    start = datetime(2026, 1, 1, 0, 0, tzinfo=timezone.utc)
    history = []

    for district_id in district_ids:
        rng = random.Random(100 + district_id)
        for offset in range(hours):
            timestamp = start + timedelta(hours=offset)
            hour_profile = 3 if 8 <= timestamp.hour <= 10 else 1
            weekday_profile = 2 if timestamp.weekday() < 5 else 0
            district_baseline = district_id + 1
            calls_count = max(
                0,
                district_baseline + hour_profile + weekday_profile + rng.choice([-1, 0, 1]),
            )
            history.append(
                {
                    "districtId": district_id,
                    "hourUtc": timestamp.isoformat().replace("+00:00", "Z"),
                    "callsCount": calls_count,
                }
            )

    districts = [
        {"districtId": district_id, "name": f"District {district_id}"}
        for district_id in district_ids
    ]
    start_at = start + timedelta(hours=hours)
    return ForecastRequest.model_validate(
        {
            "horizonHours": 12,
            "startAtUtc": start_at.isoformat().replace("+00:00", "Z"),
            "districts": districts,
            "history": history,
        }
    )


def test_build_forecast_returns_one_point_per_district_and_hour() -> None:
    request = make_forecast_request()

    response = build_forecast(request)

    assert response.model_name == MODEL_NAME
    assert response.horizon_hours == 12
    assert response.training_samples == 2 * MIN_HISTORY_HOURS
    assert len(response.items) == 2 * 12
    assert {item.district_id for item in response.items} == {1, 2}
    assert response.mae >= 0

    expected_start = request.start_at_utc
    for district_id in (1, 2):
        district_items = [
            item for item in response.items if item.district_id == district_id
        ]
        assert len(district_items) == 12
        assert [item.forecast_at_utc for item in district_items] == [
            expected_start + timedelta(hours=offset) for offset in range(12)
        ]


def test_forecast_predictions_and_empirical_bounds_are_non_negative() -> None:
    response = build_forecast(make_forecast_request(district_ids=(1,)))

    for item in response.items:
        assert item.predicted_calls >= 0
        assert item.lower_bound >= 0
        assert item.lower_bound <= item.predicted_calls <= item.upper_bound


def test_forecast_is_reproducible() -> None:
    request = make_forecast_request(district_ids=(1,))

    first = build_forecast(request)
    second = build_forecast(request)

    assert first.model_dump() == second.model_dump()


def test_rejects_insufficient_history() -> None:
    request = make_forecast_request(district_ids=(1,), hours=MIN_HISTORY_HOURS - 1)

    with pytest.raises(ForecastDataError, match="at least 1080 hourly samples"):
        build_forecast(request)


def test_rejects_a_gap_in_hourly_history() -> None:
    request = make_forecast_request(district_ids=(1,))
    payload = request.model_dump(mode="json", by_alias=True)
    payload["history"].pop(200)
    incomplete_request = ForecastRequest.model_validate(payload)

    with pytest.raises(ForecastDataError, match="consecutive hourly timestamps"):
        build_forecast(incomplete_request)


def test_rejects_non_hour_aligned_history_timestamp() -> None:
    request = make_forecast_request(district_ids=(1,))
    payload = request.model_dump(mode="json", by_alias=True)
    payload["history"][0]["hourUtc"] = "2026-01-01T00:15:00Z"
    malformed_request = ForecastRequest.model_validate(payload)

    with pytest.raises(ForecastDataError, match="aligned to full hours"):
        build_forecast(malformed_request)


def test_rejects_forecast_start_not_after_history() -> None:
    request = make_forecast_request(district_ids=(1,))
    payload = request.model_dump(mode="json", by_alias=True)
    payload["startAtUtc"] = payload["history"][-1]["hourUtc"]
    invalid_request = ForecastRequest.model_validate(payload)

    with pytest.raises(ForecastDataError, match="later than the latest historical hour"):
        build_forecast(invalid_request)


def test_rejects_districts_with_different_hour_ranges() -> None:
    request = make_forecast_request()
    payload = request.model_dump(mode="json", by_alias=True)
    payload["history"] = [
        row
        for row in payload["history"]
        if not (row["districtId"] == 2 and row["hourUtc"] == "2026-01-01T00:00:00Z")
    ]
    incomplete_request = ForecastRequest.model_validate(payload)

    with pytest.raises(ForecastDataError, match="same hourly history timestamps"):
        build_forecast(incomplete_request)
