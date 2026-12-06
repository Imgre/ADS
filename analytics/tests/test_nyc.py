import csv
from datetime import datetime
from functools import partial

from fastapi.testclient import TestClient

from analytics.app import main
from analytics.app.nyc import forecast_nyc
from analytics.nyc_data import BOROUGHS, hours
from analytics.train_nyc import train


def test_trained_nyc_model_serves_all_boroughs_at_utc_hours(tmp_path, monkeypatch):
    history = tmp_path / "hourly.csv"
    model = tmp_path / "model.joblib"
    with history.open("w", newline="", encoding="utf-8") as file:
        writer = csv.writer(file)
        writer.writerow(["hour_local", "borough", "calls_count"])
        for hour in hours(datetime(2026, 2, 1), datetime(2026, 4, 1)):
            for index, name in enumerate(BOROUGHS.values()):
                writer.writerow([hour.isoformat(), name, index + hour.hour])

    metrics = train(history, model, tmp_path / "metrics.json", holdout_days=7)
    assert metrics["excluded_local_hours"] == ["2026-03-08T02:00:00"]
    assert metrics["holdout_samples"] == 7 * 24 * 5

    monkeypatch.setattr(main, "forecast_nyc", partial(forecast_nyc, path=model))
    client = TestClient(main.app, headers={"X-Analytics-Api-Key": "test-key-" + ("x" * 48)})
    response = client.get("/forecast/nyc", params={"startAtUtc": "2026-04-01T04:00:00Z"})
    assert response.status_code == 200, response.text
    result = response.json()
    assert [district["name"] for district in result["districts"]] == list(BOROUGHS.values())
    assert len(result["items"]) == 5 * 12
    assert result["items"][0]["forecastAtUtc"] == "2026-04-01T04:00:00Z"
    assert result["items"][0]["predictedCalls"] < 1
    assert result["mae"] == metrics["mae"]
    assert client.get("/forecast/nyc", params={"startAtUtc": "2026-04-01T04:30:00Z"}).status_code == 400


def test_nyc_endpoint_reports_missing_model(tmp_path, monkeypatch):
    monkeypatch.setattr(main, "forecast_nyc", partial(forecast_nyc, path=tmp_path / "missing.joblib"))
    assert TestClient(main.app, headers={"X-Analytics-Api-Key": "test-key-" + ("x" * 48)}).get("/forecast/nyc").status_code == 503
