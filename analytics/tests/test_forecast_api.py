from datetime import datetime, timedelta, timezone

from fastapi.testclient import TestClient

from analytics.app.main import app
from analytics.app.forecasting import MIN_HISTORY_HOURS, MODEL_NAME


client = TestClient(app, headers={"X-Analytics-Api-Key": "test-key-" + ("x" * 48)})


def make_forecast_payload(
    *,
    district_ids: tuple[int, ...] = (1, 2),
    history_hours: int = MIN_HISTORY_HOURS,
) -> dict:
    history_start = datetime(2026, 1, 1, 0, 0, tzinfo=timezone.utc)
    history = []

    for district_id in district_ids:
        for offset in range(history_hours):
            timestamp = history_start + timedelta(hours=offset)
            calls_count = (
                district_id
                + 1
                + int(8 <= timestamp.hour <= 10)
                + int(timestamp.weekday() < 5)
            )
            history.append(
                {
                    "districtId": district_id,
                    "hourUtc": timestamp.isoformat().replace("+00:00", "Z"),
                    "callsCount": calls_count,
                }
            )

    return {
        "horizonHours": 12,
        "startAtUtc": (history_start + timedelta(hours=history_hours))
        .isoformat()
        .replace("+00:00", "Z"),
        "districts": [
            {"districtId": district_id, "name": f"District {district_id}"}
            for district_id in district_ids
        ],
        "history": history,
    }


def test_forecast_endpoint_returns_contract_shaped_response() -> None:
    payload = make_forecast_payload()

    response = client.post("/forecast", json=payload)

    assert response.status_code == 200
    body = response.json()
    assert body["modelName"] == MODEL_NAME
    assert body["horizonHours"] == 12
    assert body["trainingSamples"] == 2 * MIN_HISTORY_HOURS
    assert body["mae"] >= 0
    assert len(body["items"]) == 2 * 12
    assert {item["districtId"] for item in body["items"]} == {1, 2}
    assert all(
        set(item)
        == {
            "districtId",
            "forecastAtUtc",
            "predictedCalls",
            "lowerBound",
            "upperBound",
        }
        for item in body["items"]
    )
    assert all(
        item["lowerBound"] <= item["predictedCalls"] <= item["upperBound"]
        for item in body["items"]
    )


def test_forecast_endpoint_returns_400_for_insufficient_history() -> None:
    payload = make_forecast_payload(
        district_ids=(1,), history_hours=MIN_HISTORY_HOURS - 1
    )

    response = client.post("/forecast", json=payload)

    assert response.status_code == 400
    assert isinstance(response.json()["detail"], str)
    assert "Not enough historical samples" in response.json()["detail"]


def test_forecast_endpoint_returns_400_for_gaps_in_history() -> None:
    payload = make_forecast_payload(district_ids=(1,))
    payload["history"].pop(200)

    response = client.post("/forecast", json=payload)

    assert response.status_code == 400
    assert "consecutive hourly timestamps" in response.json()["detail"]


def test_forecast_endpoint_returns_422_with_string_detail_for_invalid_payload() -> None:
    payload = make_forecast_payload(district_ids=(1,))
    payload["horizonHours"] = 24

    response = client.post("/forecast", json=payload)

    assert response.status_code == 422
    assert isinstance(response.json()["detail"], str)
    assert "horizonHours" in response.json()["detail"]


def test_forecast_endpoint_returns_generic_500_on_unexpected_failure(
    monkeypatch,
) -> None:
    def fail_forecast(_request):
        raise RuntimeError("sensitive internal details")

    monkeypatch.setattr("analytics.app.main.build_forecast", fail_forecast)
    payload = make_forecast_payload(district_ids=(1,))

    response = client.post("/forecast", json=payload)

    assert response.status_code == 500
    assert response.json() == {"detail": "Forecast calculation failed"}
    assert "sensitive internal details" not in response.text


def test_openapi_documents_forecast_endpoint_and_error_responses() -> None:
    response = client.get("/openapi.json")

    assert response.status_code == 200
    paths = response.json()["paths"]
    assert "/forecast" in paths
    assert "post" in paths["/forecast"]
    assert {"200", "400", "422", "500"}.issubset(
        paths["/forecast"]["post"]["responses"]
    )
