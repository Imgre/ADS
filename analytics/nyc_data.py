"""Fetch hourly FDNY incident counts by borough from NYC Open Data."""

from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor
import csv
from datetime import date, datetime, time, timedelta
import json
from pathlib import Path
from time import sleep
from urllib.error import URLError
from urllib.parse import urlencode
from urllib.request import urlopen


DATASET = "https://data.cityofnewyork.us/resource/76xm-jjuj.json"
ARTIFACTS = Path(__file__).resolve().parent / "artifacts"
DEFAULT_HOURLY = ARTIFACTS / "nyc_hourly.csv"
BOROUGHS = {
    "BRONX": "Bronx",
    "BROOKLYN": "Brooklyn",
    "MANHATTAN": "Manhattan",
    "QUEENS": "Queens",
    "RICHMOND / STATEN ISLAND": "Staten Island",
}
DAY = "date_trunc_ymd(incident_datetime)"
HOUR = "date_extract_hh(incident_datetime)"


def hours(start: datetime, end: datetime):
    while start < end:
        yield start
        start += timedelta(hours=1)


def months(start: date, end: date):
    while start < end:
        next_month = (start.replace(day=28) + timedelta(days=4)).replace(day=1)
        yield start, min(next_month, end)
        start = next_month


def fetch_month(period: tuple[date, date]) -> dict[tuple[datetime, str], int]:
    start, end = period
    boroughs = ", ".join(f"'{borough}'" for borough in BOROUGHS)
    query = (
        f"select {DAY} as day, {HOUR} as hour, borough, count(*) as incidents "
        f"where incident_datetime >= '{start}T00:00:00' "
        f"and incident_datetime < '{end}T00:00:00' and borough in ({boroughs}) "
        f"group by {DAY}, {HOUR}, borough order by {DAY}, {HOUR}, borough limit 4000"
    )
    url = f"{DATASET}?{urlencode({'$query': query})}"
    for attempt in range(3):
        try:
            with urlopen(url, timeout=50) as response:
                rows = json.load(response)
            break
        except (URLError, TimeoutError):
            if attempt == 2:
                raise
            sleep(attempt + 1)

    counts: dict[tuple[datetime, str], int] = {}
    observed_days: set[tuple[date, str]] = set()
    for row in rows:
        day = date.fromisoformat(row["day"][:10])
        timestamp = datetime.combine(day, time(int(row["hour"])))
        borough = BOROUGHS[row["borough"]]
        key = (timestamp, borough)
        if key in counts or not start <= day < end:
            raise ValueError(f"Unexpected NYC aggregate: {key}")
        counts[key] = int(row["incidents"])
        observed_days.add((day, borough))

    expected_days = {
        (start + timedelta(days=offset), borough)
        for offset in range((end - start).days)
        for borough in BOROUGHS.values()
    }
    if expected_days - observed_days:
        raise ValueError(f"NYC data is incomplete in {start}..{end}; a borough/day has no incidents.")
    print(f"{start} to {end}: {sum(counts.values()):,} incidents", flush=True)
    return counts


def download(start: date, end: date, output: Path) -> None:
    if start >= end:
        raise ValueError("The start date must precede the end date.")
    with ThreadPoolExecutor(max_workers=3) as pool:
        counts = {
            key: value
            for batch in pool.map(fetch_month, months(start, end))
            for key, value in batch.items()
        }

    output.parent.mkdir(parents=True, exist_ok=True)
    temp = output.with_suffix(output.suffix + ".tmp")
    with temp.open("w", encoding="utf-8", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(["hour_local", "borough", "calls_count"])
        for hour in hours(datetime.combine(start, time.min), datetime.combine(end, time.min)):
            for borough in BOROUGHS.values():
                writer.writerow([hour.isoformat(), borough, counts.get((hour, borough), 0)])
    temp.replace(output)
    print(f"Saved {sum(counts.values()):,} incidents as hourly counts: {output}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--start", type=date.fromisoformat, default=date(2025, 10, 1))
    parser.add_argument("--end", type=date.fromisoformat, default=date(2026, 10, 1),
                        help="Exclusive local date.")
    parser.add_argument("--output", type=Path, default=DEFAULT_HOURLY)
    args = parser.parse_args()
    download(args.start, args.end, args.output)


if __name__ == "__main__":
    main()
