from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path

from fastapi.testclient import TestClient

from analytics.app.main import app
from analytics.examples.generate_forecast_request import build_forecast_payload


client = TestClient(app, headers={"X-Analytics-Api-Key": "test-key-" + ("x" * 48)})
REPOSITORY_ROOT = Path(__file__).resolve().parents[2]


def test_health_endpoint_matches_documented_contract() -> None:
    response = client.get('/health')

    assert response.status_code == 200
    assert response.json() == {
        'status': 'ok',
        'service': 'ambulance-analytics',
    }


def test_forecast_example_generator_produces_a_valid_end_to_end_request() -> None:
    payload = build_forecast_payload(
        datetime(2026, 11, 30, 12, 45, tzinfo=timezone.utc)
    )

    assert payload['horizonHours'] == 12
    assert len(payload['districts']) == 4
    assert len(payload['history']) == 4 * 45 * 24

    response = client.post('/forecast', json=payload)

    assert response.status_code == 200, response.text
    body = response.json()
    assert body['trainingSamples'] == 4 * 45 * 24
    assert body['horizonHours'] == 12
    assert len(body['items']) == 4 * 12


def test_optimization_example_runs_through_http_endpoint() -> None:
    example_path = REPOSITORY_ROOT / 'analytics' / 'examples' / 'optimize_request.json'
    payload = json.loads(example_path.read_text(encoding='utf-8'))

    response = client.post('/optimize', json=payload)

    assert response.status_code == 200, response.text
    body = response.json()
    assert len(body['assignments']) == len(payload['crews'])
    assert sum(item['crewsAssigned'] for item in body['districtCoverage']) == len(
        payload['crews']
    )


def test_openapi_exposes_all_public_endpoints_and_current_version() -> None:
    response = client.get('/openapi.json')

    assert response.status_code == 200
    spec = response.json()
    assert spec['info']['version'] == '0.3.0'
    assert set(spec['paths']) == {'/health', '/forecast', '/forecast/nyc', '/optimize'}
    assert set(spec['paths']['/health']) == {'get'}
    assert set(spec['paths']['/forecast']) == {'post'}
    assert set(spec['paths']['/forecast/nyc']) == {'get'}
    assert set(spec['paths']['/optimize']) == {'post'}
