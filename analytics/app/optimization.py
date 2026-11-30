"""Demand-based crew placement optimization.

The optimizer is intentionally independent from FastAPI and persistence. It
receives validated DTOs and returns the response contract consumed by .NET.
"""

from __future__ import annotations

import math
from collections import Counter
from typing import Sequence

from scipy.optimize import linear_sum_assignment

from .schemas import (
    CrewAssignment,
    DistrictCoverage,
    DistrictDemandInput,
    OptimizeRequest,
    OptimizeResponse,
)

ALGORITHM_NAME = "Demand-proportional slots + Hungarian assignment"


class OptimizationDataError(ValueError):
    """Raised when optimization inputs cannot produce a valid assignment."""


def _allocate_target_slots(
    districts: Sequence[DistrictDemandInput],
    crew_count: int,
) -> list[int]:
    """Allocate exactly ``crew_count`` target slots using largest remainders.

    Ties are resolved by ascending district ID. This makes results stable even
    when the incoming district list order changes.
    """
    if crew_count < 0:
        raise ValueError("crew_count cannot be negative")
    if crew_count == 0:
        return []

    total_demand = sum(float(district.forecast_calls) for district in districts)
    if not math.isfinite(total_demand):
        raise OptimizationDataError("forecastCalls must contain finite values")
    if total_demand <= 0:
        raise OptimizationDataError(
            "target slots cannot be allocated when total demand is zero"
        )

    quotas = [
        crew_count * float(district.forecast_calls) / total_demand
        for district in districts
    ]
    allocated = [math.floor(quota) for quota in quotas]
    remaining = crew_count - sum(allocated)

    ranking = sorted(
        range(len(districts)),
        key=lambda index: (
            -(quotas[index] - allocated[index]),
            districts[index].district_id,
        ),
    )
    for index in ranking[:remaining]:
        allocated[index] += 1

    slots: list[int] = []
    for district, count in zip(districts, allocated, strict=True):
        slots.extend([district.district_id] * count)

    if len(slots) != crew_count:
        raise OptimizationDataError(
            "internal allocation error: target slot count does not match crew count"
        )
    return slots


def _validate_finite_values(request: OptimizeRequest) -> None:
    """Reject non-finite numeric values before building the assignment matrix."""
    for district in request.districts:
        if not math.isfinite(district.forecast_calls):
            raise OptimizationDataError(
                f"forecastCalls must be finite for district {district.district_id}"
            )

    for travel_time in request.travel_times:
        if not math.isfinite(travel_time.minutes):
            raise OptimizationDataError(
                "travel time must be finite for pair "
                f"{travel_time.from_district_id}->{travel_time.to_district_id}"
            )


def build_optimization(request: OptimizeRequest) -> OptimizeResponse:
    """Build the minimum-relocation assignment for the supplied free crews.

    The demand allocation determines how many crews each district should host.
    The Hungarian algorithm then minimizes total relocation time while
    assigning every supplied crew to exactly one target slot.
    """
    _validate_finite_values(request)

    district_by_id = {district.district_id: district for district in request.districts}
    travel_time_by_pair = {
        (item.from_district_id, item.to_district_id): float(item.minutes)
        for item in request.travel_times
    }
    crew_count = len(request.crews)

    # With no free crews, there is nothing to assign or move.
    if crew_count == 0:
        return OptimizeResponse(
            algorithm=ALGORITHM_NAME,
            total_relocation_minutes=0.0,
            assignments=[],
            district_coverage=[
                DistrictCoverage(
                    district_id=district.district_id,
                    forecast_calls=float(district.forecast_calls),
                    crews_assigned=0,
                )
                for district in request.districts
            ],
        )

    total_demand = sum(float(district.forecast_calls) for district in request.districts)

    # With no forecast demand, preserve each crew's current location exactly.
    # This is deliberately not delegated to Hungarian assignment: a matching
    # among the current districts could otherwise swap crews between districts.
    if total_demand == 0:
        assignments = [
            CrewAssignment(
                crew_id=crew.crew_id,
                target_district_id=crew.current_district_id,
                estimated_travel_minutes=0.0,
            )
            for crew in request.crews
        ]
        assigned_counts = Counter(
            assignment.target_district_id for assignment in assignments
        )
        return OptimizeResponse(
            algorithm=ALGORITHM_NAME,
            total_relocation_minutes=0.0,
            assignments=assignments,
            district_coverage=[
                DistrictCoverage(
                    district_id=district.district_id,
                    forecast_calls=float(district.forecast_calls),
                    crews_assigned=assigned_counts[district.district_id],
                )
                for district in request.districts
            ],
        )

    target_slots = _allocate_target_slots(request.districts, crew_count)

    # Rows represent crews; columns represent demand-proportional target slots.
    # OptimizeRequest validation ensures every crew-origin/target pair exists.
    cost_matrix = [
        [
            travel_time_by_pair[(crew.current_district_id, target_district_id)]
            for target_district_id in target_slots
        ]
        for crew in request.crews
    ]

    row_indices, column_indices = linear_sum_assignment(cost_matrix)
    assigned_by_crew_index = {
        int(row_index): int(column_index)
        for row_index, column_index in zip(row_indices, column_indices, strict=True)
    }

    assignments: list[CrewAssignment] = []
    total_relocation_minutes = 0.0
    for crew_index, crew in enumerate(request.crews):
        target_index = assigned_by_crew_index[crew_index]
        target_district_id = target_slots[target_index]
        estimated_minutes = travel_time_by_pair[
            (crew.current_district_id, target_district_id)
        ]
        total_relocation_minutes += estimated_minutes
        assignments.append(
            CrewAssignment(
                crew_id=crew.crew_id,
                target_district_id=target_district_id,
                estimated_travel_minutes=estimated_minutes,
            )
        )

    assigned_counts = Counter(
        assignment.target_district_id for assignment in assignments
    )

    return OptimizeResponse(
        algorithm=ALGORITHM_NAME,
        total_relocation_minutes=float(total_relocation_minutes),
        assignments=assignments,
        district_coverage=[
            DistrictCoverage(
                district_id=district.district_id,
                forecast_calls=float(district.forecast_calls),
                crews_assigned=assigned_counts[district.district_id],
            )
            for district in request.districts
        ],
    )
