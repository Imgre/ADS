from __future__ import annotations

from collections import Counter

import pytest
from pydantic import ValidationError

from analytics.app.optimization import (
    ALGORITHM_NAME,
    OptimizationDataError,
    _allocate_target_slots,
    build_optimization,
)
from analytics.app.schemas import DistrictDemandInput, OptimizeRequest


def make_request(
    *,
    crews: list[dict] | None = None,
    districts: list[dict] | None = None,
    travel_times: list[dict] | None = None,
) -> OptimizeRequest:
    if crews is None:
        crews = [
            {"crewId": 11, "currentDistrictId": 1},
            {"crewId": 12, "currentDistrictId": 2},
        ]
    if districts is None:
        districts = [
            {"districtId": 1, "forecastCalls": 18.5},
            {"districtId": 2, "forecastCalls": 9.0},
            {"districtId": 3, "forecastCalls": 4.5},
        ]
    if travel_times is None:
        travel_times = [
            {"fromDistrictId": origin, "toDistrictId": target, "minutes": minutes}
            for origin, values in {
                1: {1: 0, 2: 12, 3: 18},
                2: {1: 12, 2: 0, 3: 9},
            }.items()
            for target, minutes in values.items()
        ]
    return OptimizeRequest.model_validate(
        {"crews": crews, "districts": districts, "travelTimes": travel_times}
    )


def test_optimization_assigns_every_crew_once_and_reports_coverage() -> None:
    request = make_request()

    response = build_optimization(request)

    assert response.algorithm == ALGORITHM_NAME
    assert len(response.assignments) == len(request.crews)
    assert {item.crew_id for item in response.assignments} == {11, 12}
    assert response.total_relocation_minutes == pytest.approx(
        sum(item.estimated_travel_minutes for item in response.assignments)
    )
    assert sum(item.crews_assigned for item in response.district_coverage) == 2
    assert [item.crews_assigned for item in response.district_coverage] == [1, 1, 0]


def test_hungarian_assignment_minimizes_total_relocation_cost() -> None:
    request = make_request(
        districts=[
            {"districtId": 1, "forecastCalls": 1},
            {"districtId": 2, "forecastCalls": 1},
        ],
        travel_times=[
            {"fromDistrictId": 1, "toDistrictId": 1, "minutes": 10},
            {"fromDistrictId": 1, "toDistrictId": 2, "minutes": 1},
            {"fromDistrictId": 2, "toDistrictId": 1, "minutes": 2},
            {"fromDistrictId": 2, "toDistrictId": 2, "minutes": 10},
        ],
    )

    response = build_optimization(request)

    assignments = {item.crew_id: item for item in response.assignments}
    assert assignments[11].target_district_id == 2
    assert assignments[12].target_district_id == 1
    assert response.total_relocation_minutes == pytest.approx(3.0)


def test_largest_remainder_ties_are_resolved_by_district_id() -> None:
    districts = [
        DistrictDemandInput(districtId=30, forecastCalls=1),
        DistrictDemandInput(districtId=10, forecastCalls=1),
        DistrictDemandInput(districtId=20, forecastCalls=1),
    ]

    slots = _allocate_target_slots(districts, crew_count=2)

    assert slots == [10, 20]


def test_no_free_crews_returns_empty_assignments_and_zero_coverage() -> None:
    request = make_request(crews=[], travel_times=[])

    response = build_optimization(request)

    assert response.assignments == []
    assert response.total_relocation_minutes == 0
    assert all(item.crews_assigned == 0 for item in response.district_coverage)


def test_zero_demand_keeps_each_crew_in_its_current_district() -> None:
    request = make_request(
        districts=[
            {"districtId": 1, "forecastCalls": 0},
            {"districtId": 2, "forecastCalls": 0},
            {"districtId": 3, "forecastCalls": 0},
        ]
    )

    response = build_optimization(request)

    assignments = {item.crew_id: item for item in response.assignments}
    assert assignments[11].target_district_id == 1
    assert assignments[12].target_district_id == 2
    assert all(item.estimated_travel_minutes == 0 for item in response.assignments)
    assert response.total_relocation_minutes == 0
    assert [item.crews_assigned for item in response.district_coverage] == [1, 1, 0]


def test_one_district_can_receive_multiple_crew_slots() -> None:
    request = make_request(
        districts=[
            {"districtId": 1, "forecastCalls": 10},
            {"districtId": 2, "forecastCalls": 0},
            {"districtId": 3, "forecastCalls": 0},
        ]
    )

    response = build_optimization(request)

    assert all(item.target_district_id == 1 for item in response.assignments)
    assert [item.crews_assigned for item in response.district_coverage] == [2, 0, 0]


def test_incomplete_travel_matrix_is_rejected_by_request_contract() -> None:
    with pytest.raises(ValidationError, match="missing required district pairs"):
        make_request(travel_times=[])


def test_non_finite_demand_is_rejected_before_assignment() -> None:
    request = make_request(
        districts=[
            {"districtId": 1, "forecastCalls": float("inf")},
            {"districtId": 2, "forecastCalls": 1},
            {"districtId": 3, "forecastCalls": 0},
        ]
    )

    with pytest.raises(OptimizationDataError, match="finite"):
        build_optimization(request)


def test_non_finite_travel_time_is_rejected_before_assignment() -> None:
    request = make_request(
        travel_times=[
            {"fromDistrictId": 1, "toDistrictId": 1, "minutes": float("inf")},
            {"fromDistrictId": 1, "toDistrictId": 2, "minutes": 12},
            {"fromDistrictId": 1, "toDistrictId": 3, "minutes": 18},
            {"fromDistrictId": 2, "toDistrictId": 1, "minutes": 12},
            {"fromDistrictId": 2, "toDistrictId": 2, "minutes": 0},
            {"fromDistrictId": 2, "toDistrictId": 3, "minutes": 9},
        ]
    )

    with pytest.raises(OptimizationDataError, match="finite"):
        build_optimization(request)


def test_target_slot_count_always_matches_crew_count() -> None:
    request = make_request(
        crews=[
            {"crewId": 1, "currentDistrictId": 1},
            {"crewId": 2, "currentDistrictId": 2},
            {"crewId": 3, "currentDistrictId": 1},
            {"crewId": 4, "currentDistrictId": 2},
        ],
        travel_times=[
            {"fromDistrictId": origin, "toDistrictId": target, "minutes": abs(origin-target) * 5}
            for origin in (1, 2)
            for target in (1, 2, 3)
        ],
    )

    response = build_optimization(request)

    assert len(response.assignments) == 4
    assert sum(item.crews_assigned for item in response.district_coverage) == 4
    assert Counter(item.crew_id for item in response.assignments) == Counter(
        {1: 1, 2: 1, 3: 1, 4: 1}
    )
