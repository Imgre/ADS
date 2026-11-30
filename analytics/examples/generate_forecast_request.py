"""Generate a complete deterministic-shape request for POST /forecast.

The generated history contains 45 consecutive days of hourly observations for
four demo districts. Values are synthetic and must not be interpreted as real
ambulance demand statistics.
"""

from __future__ import annotations

import argparse
import json
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import TextIO

HISTORY_DAYS = 45
DISTRICTS = (
    (1, "Центральный", 3),
    (2, "Северный", 2),
    (3, "Южный", 2),
    (4, "Западный", 1),
)


def _hourly_calls(district_id: int, timestamp: datetime, offset: int) -> int:
    """Return a repeatable synthetic count with simple time-of-week patterns."""
    hour = timestamp.hour
    rush_hour = 2 if hour in (7, 8, 9, 17, 18, 19) else 1 if hour in (10, 11, 15, 16) else 0
    weekday_factor = 1 if timestamp.weekday() < 5 else 0
    small_variation = ((offset * 17 + district_id * 11) % 5) - 2
    raw_value = DISTRICTS[district_id - 1][2] + rush_hour + weekday_factor + small_variation * 0.25
    return max(0, round(raw_value))


def build_forecast_payload(reference_time: datetime | None = None) -> dict[str, object]:
    """Build a valid 45-day payload using an optional fixed reference time."""
    now = reference_time or datetime.now(timezone.utc)
    if now.tzinfo is None or now.utcoffset() != timedelta(0):
        raise ValueError("reference_time must be timezone-aware UTC")

    start_at = now.replace(minute=0, second=0, microsecond=0)
    history_hours = HISTORY_DAYS * 24
    history_start = start_at - timedelta(hours=history_hours)

    districts = [
        {"districtId": district_id, "name": name}
        for district_id, name, _base in DISTRICTS
    ]
    history: list[dict[str, object]] = []

    for offset in range(history_hours):
        timestamp = history_start + timedelta(hours=offset)
        hour_utc = timestamp.isoformat().replace("+00:00", "Z")
        for district_id, _name, _base in DISTRICTS:
            history.append(
                {
                    "districtId": district_id,
                    "hourUtc": hour_utc,
                    "callsCount": _hourly_calls(district_id, timestamp, offset),
                }
            )

    return {
        "horizonHours": 12,
        "startAtUtc": start_at.isoformat().replace("+00:00", "Z"),
        "districts": districts,
        "history": history,
    }


def write_payload(payload: dict[str, object], output: TextIO) -> None:
    json.dump(payload, output, ensure_ascii=False, indent=2)
    output.write("\n")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--output",
        type=Path,
        help="write JSON to this file instead of stdout",
    )
    args = parser.parse_args()

    payload = build_forecast_payload()
    if args.output is None:
        write_payload(payload, sys.stdout)
        return

    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("w", encoding="utf-8") as output:
        write_payload(payload, output)
    print(f"Wrote {len(payload['history'])} hourly rows to {args.output}")


if __name__ == "__main__":
    main()
