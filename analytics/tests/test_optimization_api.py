from __future__ import annotations

import json

from fastapi.testclient import TestClient

from analytics.app.main import app
from analytics.app.optimization import ALGORITHM_NAME


client = TestClient(app, headers={"X-Analytics-Api-Key": "test-key-" + ("x" * 48)})


def make_optimization_payload() -> dict:
    return {
        "crews": [
            {"crewId": 11, "currentDistrictId": 1},
            {"crewId": 12, "currentDistrictId": 2},
        ],
        "districts": [
            {"districtId": 1, "forecastCalls": 18.5},
            {"districtId": 2, "forecastCalls": 9.0},
            {"districtId": 3, "forecastCalls": 4.5},
        ],
        "travelTimes": [
            {"fromDistrictId": 1, "toDistrictId": 1, "minutes": 0},
            {"fromDistrictId": 1, "toDistrictId": 2, "minutes": 12},
            {"fromDistrictId": 1, "toDistrictId": 3, "minutes": 18},
            {"fromDistrictId": 2, "toDistrictId": 1, "minutes": 12},
            {"fromDistrictId": 2, "toDistrictId": 2, "minutes": 0},
            {"fromDistrictId": 2, "toDistrictId": 3, "minutes": 9},
        ],
    }


def test_optimize_endpoint_returns_contract_shaped_response() -> None:
    response = client.post("/optimize", json=make_optimization_payload())

    assert response.status_code == 200
    body = response.json()
    assert body["algorithm"] == ALGORITHM_NAME
    assert body["totalRelocationMinutes"] == 0
    assert len(body["assignments"]) == 2
    assert {item["crewId"] for item in body["assignments"]} == {11, 12}
    assert sum(item["crewsAssigned"] for item in body["districtCoverage"]) == 2
    assert [item["crewsAssigned"] for item in body["districtCoverage"]] == [1, 1, 0]
    assert set(body) == {
        "algorithm",
        "totalRelocationMinutes",
        "assignments",
        "districtCoverage",
    }
    assert all(
        set(item)
        == {"crewId", "targetDistrictId", "estimatedTravelMinutes"}
        for item in body["assignments"]
    )
    assert all(
        set(item) == {"districtId", "forecastCalls", "crewsAssigned"}
        for item in body["districtCoverage"]
    )


def test_optimize_endpoint_handles_empty_crew_list() -> None:
    payload = make_optimization_payload()
    payload["crews"] = []
    payload["travelTimes"] = []

    response = client.post("/optimize", json=payload)

    assert response.status_code == 200
    body = response.json()
    assert body["assignments"] == []
    assert body["totalRelocationMinutes"] == 0
    assert all(item["crewsAssigned"] == 0 for item in body["districtCoverage"])


def test_optimize_endpoint_keeps_crews_in_place_when_demand_is_zero() -> None:
    payload = make_optimization_payload()
    payload["districts"] = [
        {"districtId": 1, "forecastCalls": 0},
        {"districtId": 2, "forecastCalls": 0},
        {"districtId": 3, "forecastCalls": 0},
    ]

    response = client.post("/optimize", json=payload)

    assert response.status_code == 200
    body = response.json()
    assignments = {item["crewId"]: item for item in body["assignments"]}
    assert assignments[11]["targetDistrictId"] == 1
    assert assignments[12]["targetDistrictId"] == 2
    assert body["totalRelocationMinutes"] == 0


def test_optimize_endpoint_returns_422_for_incomplete_travel_matrix() -> None:
    payload = make_optimization_payload()
    payload["travelTimes"].pop()

    response = client.post("/optimize", json=payload)

    assert response.status_code == 422
    assert isinstance(response.json()["detail"], str)
    assert "missing required district pairs" in response.json()["detail"]


def test_optimize_endpoint_returns_422_for_invalid_payload() -> None:
    payload = make_optimization_payload()
    payload["crews"].append({"crewId": 11, "currentDistrictId": 2})

    response = client.post("/optimize", json=payload)

    assert response.status_code == 422
    assert isinstance(response.json()["detail"], str)
    assert "duplicate crewId" in response.json()["detail"]


def test_optimize_endpoint_returns_422_for_non_finite_demand() -> None:
    payload = make_optimization_payload()
    # JSON has no Infinity literal. A very large valid JSON exponent is decoded
    # by Python as infinity and exercises the service's finite-value guard.
    raw_payload = json.dumps(payload).replace("18.5", "1e999", 1)
    response = client.post(
        "/optimize",
        content=raw_payload,
        headers={"content-type": "application/json"},
    )

    assert response.status_code == 422
    assert isinstance(response.json()["detail"], str)
    assert "finite" in response.json()["detail"]


def test_optimize_endpoint_returns_generic_500_on_unexpected_failure(monkeypatch) -> None:
    def fail_optimization(_request):
        raise RuntimeError("sensitive internal details")

    monkeypatch.setattr("analytics.app.main.build_optimization", fail_optimization)

    response = client.post("/optimize", json=make_optimization_payload())

    assert response.status_code == 500
    assert response.json() == {"detail": "Optimization calculation failed"}
    assert "sensitive internal details" not in response.text


def test_openapi_documents_optimize_endpoint_and_error_responses() -> None:
    response = client.get("/openapi.json")

    assert response.status_code == 200
    post_operation = response.json()["paths"]["/optimize"]["post"]
    assert {"200", "422", "500"}.issubset(post_operation["responses"])
