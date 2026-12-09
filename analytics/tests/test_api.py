from fastapi.testclient import TestClient

from analytics.app.main import app


client = TestClient(app)


def test_health_returns_contract_payload() -> None:
    response = client.get("/health")

    assert response.status_code == 200
    assert response.json() == {
        "status": "ok",
        "service": "ambulance-analytics",
    }


def test_analytics_endpoint_rejects_missing_internal_api_key() -> None:
    response = client.post("/forecast", json={})

    assert response.status_code == 401
    assert response.json() == {"detail": "Invalid internal API credentials"}


def test_analytics_endpoint_rejects_wrong_internal_api_key() -> None:
    response = client.post(
        "/forecast",
        json={},
        headers={"X-Analytics-Api-Key": "wrong-key-" + ("x" * 48)},
    )

    assert response.status_code == 401
    assert response.json() == {"detail": "Invalid internal API credentials"}
