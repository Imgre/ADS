"""Pydantic models matching the public .NET ↔ Python JSON contract.

Python attributes use snake_case; JSON aliases use the camelCase names fixed in
``docs/SPECIFICATION.md``. Unknown fields are rejected to catch integration
mistakes early instead of silently ignoring misspelled contract fields.
"""

from datetime import timedelta
from typing import Literal

from pydantic import (
    AwareDatetime,
    BaseModel,
    ConfigDict,
    Field,
    field_validator,
    model_validator,
)
from pydantic.alias_generators import to_camel


class ApiModel(BaseModel):
    """Base model shared by all request and response DTOs."""

    model_config = ConfigDict(
        alias_generator=to_camel,
        populate_by_name=True,
        extra="forbid",
    )


def _require_utc(value: AwareDatetime) -> AwareDatetime:
    """Reject naive timestamps and timestamps with a non-zero UTC offset."""
    if value.utcoffset() != timedelta(0):
        raise ValueError("timestamp must be expressed in UTC")
    return value


class HealthResponse(ApiModel):
    status: Literal["ok"]
    service: Literal["ambulance-analytics"]


class ErrorResponse(ApiModel):
    detail: str = Field(min_length=1)


class ForecastDistrictInput(ApiModel):
    district_id: int = Field(gt=0)
    name: str = Field(min_length=1, max_length=100)


class HistoricalHourInput(ApiModel):
    district_id: int = Field(gt=0)
    hour_utc: AwareDatetime
    calls_count: int = Field(ge=0)

    _hour_must_be_utc = field_validator("hour_utc")(_require_utc)


class ForecastRequest(ApiModel):
    # The MVP intentionally supports only the agreed 12-hour horizon.
    horizon_hours: Literal[12]
    start_at_utc: AwareDatetime
    districts: list[ForecastDistrictInput] = Field(min_length=1)
    history: list[HistoricalHourInput] = Field(min_length=1)

    _start_must_be_utc = field_validator("start_at_utc")(_require_utc)

    @model_validator(mode="after")
    def validate_history_references(self) -> "ForecastRequest":
        district_ids = [district.district_id for district in self.districts]
        if len(district_ids) != len(set(district_ids)):
            raise ValueError("districts contains duplicate districtId values")

        known_districts = set(district_ids)
        seen_hours: set[tuple[int, AwareDatetime]] = set()
        for row in self.history:
            if row.district_id not in known_districts:
                raise ValueError(
                    f"history contains unknown districtId {row.district_id}"
                )
            key = (row.district_id, row.hour_utc)
            if key in seen_hours:
                raise ValueError(
                    "history contains duplicate districtId/hourUtc entries"
                )
            seen_hours.add(key)
        return self


class ForecastItem(ApiModel):
    district_id: int = Field(gt=0)
    forecast_at_utc: AwareDatetime
    predicted_calls: float = Field(ge=0)
    lower_bound: float = Field(ge=0)
    upper_bound: float = Field(ge=0)

    _forecast_time_must_be_utc = field_validator("forecast_at_utc")(_require_utc)

    @model_validator(mode="after")
    def validate_bounds(self) -> "ForecastItem":
        if not self.lower_bound <= self.predicted_calls <= self.upper_bound:
            raise ValueError(
                "forecast bounds must satisfy lowerBound <= predictedCalls <= upperBound"
            )
        return self


class ForecastResponse(ApiModel):
    model_name: str = Field(min_length=1)
    mae: float = Field(ge=0)
    training_samples: int = Field(ge=1)
    horizon_hours: Literal[12]
    items: list[ForecastItem] = Field(min_length=1)


class CrewInput(ApiModel):
    crew_id: int = Field(gt=0)
    current_district_id: int = Field(gt=0)


class DistrictDemandInput(ApiModel):
    district_id: int = Field(gt=0)
    forecast_calls: float = Field(ge=0)


class TravelTimeInput(ApiModel):
    from_district_id: int = Field(gt=0)
    to_district_id: int = Field(gt=0)
    minutes: float = Field(ge=0)


class OptimizeRequest(ApiModel):
    crews: list[CrewInput]
    districts: list[DistrictDemandInput] = Field(min_length=1)
    travel_times: list[TravelTimeInput]

    @model_validator(mode="after")
    def validate_ids_and_travel_times(self) -> "OptimizeRequest":
        district_ids = [district.district_id for district in self.districts]
        if len(district_ids) != len(set(district_ids)):
            raise ValueError("districts contains duplicate districtId values")
        known_districts = set(district_ids)

        crew_ids = [crew.crew_id for crew in self.crews]
        if len(crew_ids) != len(set(crew_ids)):
            raise ValueError("crews contains duplicate crewId values")

        for crew in self.crews:
            if crew.current_district_id not in known_districts:
                raise ValueError(
                    "crew currentDistrictId references an unknown district: "
                    f"{crew.current_district_id}"
                )

        travel_time_keys: set[tuple[int, int]] = set()
        for item in self.travel_times:
            if (
                item.from_district_id not in known_districts
                or item.to_district_id not in known_districts
            ):
                raise ValueError("travelTimes references an unknown districtId")
            key = (item.from_district_id, item.to_district_id)
            if key in travel_time_keys:
                raise ValueError("travelTimes contains duplicate district pairs")
            travel_time_keys.add(key)

        # Only origins occupied by supplied free crews are required. The API
        # contract does not require distances from districts with no free crew.
        required_pairs = {
            (crew.current_district_id, district_id)
            for crew in self.crews
            for district_id in known_districts
        }
        missing_pairs = sorted(required_pairs - travel_time_keys)
        if missing_pairs:
            formatted = ", ".join(f"{origin}->{target}" for origin, target in missing_pairs)
            raise ValueError(f"travelTimes is missing required district pairs: {formatted}")

        return self


class CrewAssignment(ApiModel):
    crew_id: int = Field(gt=0)
    target_district_id: int = Field(gt=0)
    estimated_travel_minutes: float = Field(ge=0)


class DistrictCoverage(ApiModel):
    district_id: int = Field(gt=0)
    forecast_calls: float = Field(ge=0)
    crews_assigned: int = Field(ge=0)


class OptimizeResponse(ApiModel):
    algorithm: str = Field(min_length=1)
    total_relocation_minutes: float = Field(ge=0)
    assignments: list[CrewAssignment]
    district_coverage: list[DistrictCoverage] = Field(min_length=1)
