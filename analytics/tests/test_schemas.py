from datetime import datetime, timezone

import pytest
from pydantic import ValidationError

from analytics.app.schemas import ForecastRequest, OptimizeRequest


def test_forecast_request_accepts_contract_camel_case_and_serializes_aliases() -> None:
    payload = {
        "horizonHours": 12,
        "startAtUtc": "2026-11-30T12:00:00Z",
        "districts": [{"districtId": 1, "name": "Центральный"}],
        "history": [
            {
                "districtId": 1,
                "hourUtc": "2026-11-29T10:00:00Z",
                "callsCount": 3,
            }
        ],
    }

    request = ForecastRequest.model_validate(payload)
    serialized = request.model_dump(by_alias=True)

    assert request.horizon_hours == 12
    assert serialized["horizonHours"] == 12
    assert serialized["districts"][0]["districtId"] == 1
    assert serialized["history"][0]["callsCount"] == 3


def test_forecast_request_rejects_non_utc_timestamp() -> None:
    payload = {
        "horizonHours": 12,
        "startAtUtc": "2026-11-30T15:00:00+03:00",
        "districts": [{"districtId": 1, "name": "Центральный"}],
        "history": [
            {
                "districtId": 1,
                "hourUtc": "2026-11-29T10:00:00Z",
                "callsCount": 3,
            }
        ],
    }

    with pytest.raises(ValidationError, match="must be expressed in UTC"):
        ForecastRequest.model_validate(payload)


def test_forecast_request_rejects_history_for_unknown_district() -> None:
    payload = {
        "horizonHours": 12,
        "startAtUtc": "2026-11-30T12:00:00Z",
        "districts": [{"districtId": 1, "name": "Центральный"}],
        "history": [
            {
                "districtId": 2,
                "hourUtc": "2026-11-29T10:00:00Z",
                "callsCount": 3,
            }
        ],
    }

    with pytest.raises(ValidationError, match="unknown districtId 2"):
        ForecastRequest.model_validate(payload)


def test_optimize_request_accepts_no_available_crews() -> None:
    request = OptimizeRequest.model_validate(
        {
            "crews": [],
            "districts": [
                {"districtId": 1, "forecastCalls": 3.5},
                {"districtId": 2, "forecastCalls": 1.0},
            ],
            "travelTimes": [],
        }
    )

    assert request.crews == []
    assert request.travel_times == []


def test_optimize_request_requires_all_travel_pairs_for_crew_origins() -> None:
    payload = {
        "crews": [{"crewId": 11, "currentDistrictId": 1}],
        "districts": [
            {"districtId": 1, "forecastCalls": 3.5},
            {"districtId": 2, "forecastCalls": 1.0},
        ],
        "travelTimes": [
            {"fromDistrictId": 1, "toDistrictId": 1, "minutes": 0}
        ],
    }

    with pytest.raises(ValidationError, match="1->2"):
        OptimizeRequest.model_validate(payload)


def test_optimize_request_rejects_duplicate_crews() -> None:
    payload = {
        "crews": [
            {"crewId": 11, "currentDistrictId": 1},
            {"crewId": 11, "currentDistrictId": 2},
        ],
        "districts": [
            {"districtId": 1, "forecastCalls": 3.5},
            {"districtId": 2, "forecastCalls": 1.0},
        ],
        "travelTimes": [
            {"fromDistrictId": 1, "toDistrictId": 1, "minutes": 0},
            {"fromDistrictId": 1, "toDistrictId": 2, "minutes": 10},
            {"fromDistrictId": 2, "toDistrictId": 1, "minutes": 10},
            {"fromDistrictId": 2, "toDistrictId": 2, "minutes": 0},
        ],
    }

    with pytest.raises(ValidationError, match="duplicate crewId"):
        OptimizeRequest.model_validate(payload)


def test_utc_validator_accepts_utc_datetime_object() -> None:
    request = ForecastRequest.model_validate(
        {
            "horizonHours": 12,
            "startAtUtc": datetime(2026, 11, 30, 12, tzinfo=timezone.utc),
            "districts": [{"districtId": 1, "name": "Центральный"}],
            "history": [
                {
                    "districtId": 1,
                    "hourUtc": datetime(2026, 11, 29, 10, tzinfo=timezone.utc),
                    "callsCount": 0,
                }
            ],
        }
    )

    assert request.start_at_utc.utcoffset().total_seconds() == 0
