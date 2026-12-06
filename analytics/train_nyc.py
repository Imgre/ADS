"""Train the project Random Forest on hourly FDNY incidents by borough."""

from __future__ import annotations

import argparse
import csv
from datetime import datetime, time, timedelta
import hashlib
import json
from pathlib import Path
from zoneinfo import ZoneInfo

import joblib
import numpy as np
import sklearn

from .app.forecasting import INTERVAL_QUANTILE, MIN_HISTORY_HOURS, build_features, fit_district
from .app.nyc import MODEL_PATH, NYC_TIME_ZONE
from .nyc_data import ARTIFACTS, BOROUGHS, DATASET, DEFAULT_HOURLY, hours


def read_history(path: Path) -> dict[tuple[datetime, str], int]:
    counts: dict[tuple[datetime, str], int] = {}
    with path.open(encoding="utf-8", newline="") as file:
        for row in csv.DictReader(file):
            hour = datetime.fromisoformat(row["hour_local"])
            borough = row["borough"]
            count = int(row["calls_count"])
            key = (hour, borough)
            if (hour.tzinfo is not None or hour.minute or hour.second or hour.microsecond
                    or borough not in BOROUGHS.values() or count < 0 or key in counts):
                raise ValueError(f"Invalid NYC history record: {row}")
            counts[key] = count
    if not counts:
        raise ValueError("NYC history is empty.")
    return counts


def train(history_path: Path, model_path: Path, metrics_path: Path, holdout_days: int) -> dict:
    counts = read_history(history_path)
    start = min(hour for hour, _ in counts)
    end = max(hour for hour, _ in counts) + timedelta(hours=1)
    wall_hours = list(hours(start, end))
    if (start.time() != time.min or end.time() != time.min
            or len(counts) != len(wall_hours) * len(BOROUGHS)):
        raise ValueError("NYC history must contain every borough for every hour of complete days.")

    zone = ZoneInfo(NYC_TIME_ZONE)
    # Floating timestamps cannot disambiguate the repeated fall hour or express the missing spring hour.
    excluded = {hour for hour in wall_hours if
                hour.replace(tzinfo=zone, fold=0).utcoffset() != hour.replace(tzinfo=zone, fold=1).utcoffset()}
    usable_hours = [hour for hour in wall_hours if hour not in excluded]
    holdout_start = end - timedelta(days=holdout_days)
    split = sum(hour < holdout_start for hour in usable_hours)
    validation_size = len(usable_hours) - split
    if split < MIN_HISTORY_HOURS or not validation_size:
        raise ValueError("NYC training requires at least 45 days before a nonempty holdout.")

    features = build_features(usable_hours)
    weekday_hour = np.array([hour.weekday() * 24 + hour.hour for hour in usable_hours])
    borough_results = {}
    estimators = []

    for name in BOROUGHS.values():
        actual = np.array([counts[(hour, name)] for hour in usable_hours])
        estimator, errors = fit_district(features, actual, validation_size)
        means = {
            key: actual[:split][weekday_hour[:split] == key].mean()
            for key in np.unique(weekday_hour[:split])
        }
        baseline = np.array([means[key] for key in weekday_hour[split:]])
        radius = float(np.quantile(errors, INTERVAL_QUANTILE))
        borough_results[name] = {
            "incidents": sum(count for (_, borough), count in counts.items() if borough == name),
            "mae": float(errors.mean()),
            "weekday_hour_baseline_mae": float(np.abs(actual[split:] - baseline).mean()),
            "empirical_error_radius": radius,
        }
        estimators.append({"name": name, "estimator": estimator, "error_radius": radius})

    metrics = {
        "dataset": DATASET,
        "time_zone": NYC_TIME_ZONE,
        "start": start.date().isoformat(),
        "end_exclusive": end.date().isoformat(),
        "holdout_start": holdout_start.date().isoformat(),
        "holdout_samples": validation_size * len(BOROUGHS),
        "evaluation_training_samples": split * len(BOROUGHS),
        "training_samples": len(usable_hours) * len(BOROUGHS),
        "incident_count": sum(counts.values()),
        "excluded_local_hours": [hour.isoformat() for hour in sorted(excluded)],
        "excluded_incident_count": sum(counts[(hour, name)] for hour in excluded for name in BOROUGHS.values()),
        "mae": sum(row["mae"] for row in borough_results.values()) / len(BOROUGHS),
        "weekday_hour_baseline_mae": sum(
            row["weekday_hour_baseline_mae"] for row in borough_results.values()) / len(BOROUGHS),
        "boroughs": borough_results,
        "features": ["hour", "day_of_week", "is_weekend"],
        "estimator_parameters": estimator.get_params(),
        "scikit_learn_version": sklearn.__version__,
        "history_sha256": hashlib.sha256(history_path.read_bytes()).hexdigest(),
    }
    model_path.parent.mkdir(parents=True, exist_ok=True)
    temporary = model_path.with_suffix(".tmp")
    joblib.dump({"metrics": metrics, "boroughs": estimators}, temporary, compress=3)
    temporary.replace(model_path)
    metrics_path.parent.mkdir(parents=True, exist_ok=True)
    metrics_path.write_text(json.dumps(metrics, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return metrics


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--history", type=Path, default=DEFAULT_HOURLY)
    parser.add_argument("--model", type=Path, default=MODEL_PATH)
    parser.add_argument("--metrics", type=Path, default=ARTIFACTS / "nyc_metrics.json")
    parser.add_argument("--holdout-days", type=int, default=28)
    args = parser.parse_args()
    metrics = train(args.history, args.model, args.metrics, args.holdout_days)
    print(f"Random Forest MAE: {metrics['mae']:.3f} calls/hour per borough")
    print(f"Weekday/hour baseline MAE: {metrics['weekday_hour_baseline_mae']:.3f}")
    print(f"Model: {args.model}\nMetrics: {args.metrics}")


if __name__ == "__main__":
    main()
