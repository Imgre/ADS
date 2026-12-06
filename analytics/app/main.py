"""HTTP entry point for the ambulance analytics service."""

from __future__ import annotations

import hmac
import logging
import os
from datetime import datetime, timezone
from typing import Annotated

from fastapi import Depends, FastAPI, Header, HTTPException, Query, Request
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from pydantic import AwareDatetime
from sklearn.exceptions import InconsistentVersionWarning

from .forecasting import ForecastDataError, build_forecast
from .nyc import NycForecastResponse, forecast_nyc
from .optimization import OptimizationDataError, build_optimization
from .schemas import (
    ErrorResponse,
    ForecastRequest,
    ForecastResponse,
    HealthResponse,
    OptimizeRequest,
    OptimizeResponse,
)

logger = logging.getLogger(__name__)

API_KEY_HEADER = "X-Analytics-Api-Key"


def require_internal_api_key(
    supplied_key: Annotated[str | None, Header(alias=API_KEY_HEADER)] = None,
) -> None:
    expected_key = os.getenv("ANALYTICS_API_KEY", "")
    if len(expected_key.encode("utf-8")) < 32:
        raise HTTPException(status_code=503, detail="Internal API authentication is not configured")
    if supplied_key is None or not hmac.compare_digest(supplied_key, expected_key):
        raise HTTPException(status_code=401, detail="Invalid internal API credentials")


production = os.getenv("ANALYTICS_ENVIRONMENT", "Production").casefold() == "production"

app = FastAPI(
    title="Ambulance Analytics API",
    description=(
        "Учебный аналитический сервис СППР: прогнозирование нагрузки "
        "и рекомендации по размещению бригад."
    ),
    version="0.3.0",
    docs_url=None if production else "/docs",
    redoc_url=None if production else "/redoc",
    openapi_url=None if production else "/openapi.json",
)


@app.exception_handler(RequestValidationError)
async def request_validation_exception_handler(
    request: Request,
    exc: RequestValidationError,
) -> JSONResponse:
    """Keep validation errors in the simple ``{\"detail\": string}`` contract."""
    del request  # The request is part of FastAPI's exception-handler signature.

    messages: list[str] = []
    for error in exc.errors():
        location = ".".join(
            str(part) for part in error.get("loc", ()) if part != "body"
        )
        message = str(error.get("msg", "Invalid request value"))
        messages.append(f"{location}: {message}" if location else message)

    detail = "; ".join(messages) or "Request validation failed"
    return JSONResponse(
        status_code=422,
        content=ErrorResponse(detail=detail).model_dump(by_alias=True),
    )


@app.get("/health", response_model=HealthResponse, tags=["System"])
async def health() -> HealthResponse:
    """Return a lightweight liveness check without touching external services."""
    return HealthResponse(status="ok", service="ambulance-analytics")


@app.post(
    "/forecast",
    response_model=ForecastResponse,
    response_model_by_alias=True,
    tags=["Forecasting"],
    dependencies=[Depends(require_internal_api_key)],
    responses={
        400: {
            "model": ErrorResponse,
            "description": "Invalid forecast data or insufficient history",
        },
        422: {"model": ErrorResponse, "description": "Request validation failed"},
        500: {"model": ErrorResponse, "description": "Unexpected forecasting failure"},
    },
)
def create_forecast(request: ForecastRequest) -> ForecastResponse:
    """Build a 12-hour district-level forecast from the supplied history.

    This is intentionally a regular ``def`` endpoint. FastAPI executes sync
    endpoints in its worker thread pool, so CPU-bound scikit-learn training does
    not block the event loop used by other requests.
    """
    try:
        return build_forecast(request)
    except ForecastDataError as exc:
        raise HTTPException(status_code=400, detail=str(exc)) from exc
    except Exception as exc:  # noqa: BLE001 - convert unexpected failures to API errors
        logger.exception("Unexpected error while building a forecast")
        raise HTTPException(
            status_code=500,
            detail="Forecast calculation failed",
        ) from exc


@app.get(
    "/forecast/nyc",
    response_model=NycForecastResponse,
    tags=["Forecasting"],
    dependencies=[Depends(require_internal_api_key)],
    responses={
        400: {"model": ErrorResponse, "description": "Forecast start must be a full UTC hour"},
        503: {"model": ErrorResponse, "description": "The local NYC model must be trained"},
    },
)
def create_nyc_forecast(
    start_at_utc: Annotated[AwareDatetime | None, Query(alias="startAtUtc")] = None,
) -> NycForecastResponse:
    start = start_at_utc or datetime.now(timezone.utc).replace(minute=0, second=0, microsecond=0)
    try:
        return forecast_nyc(start)
    except ValueError as exc:
        raise HTTPException(status_code=400, detail=str(exc)) from exc
    except (FileNotFoundError, InconsistentVersionWarning) as exc:
        raise HTTPException(status_code=503, detail="Run python -m analytics.train_nyc to prepare the NYC model") from exc


@app.post(
    "/optimize",
    response_model=OptimizeResponse,
    response_model_by_alias=True,
    tags=["Optimization"],
    dependencies=[Depends(require_internal_api_key)],
    responses={
        422: {
            "model": ErrorResponse,
            "description": "Invalid optimization data or request validation failed",
        },
        500: {
            "model": ErrorResponse,
            "description": "Unexpected optimization failure",
        },
    },
)
def optimize_crews(request: OptimizeRequest) -> OptimizeResponse:
    """Calculate demand-proportional crew placement with minimum relocation.

    The synchronous endpoint lets FastAPI run the SciPy assignment calculation
    in its worker thread pool instead of blocking the async event loop.
    """
    try:
        return build_optimization(request)
    except OptimizationDataError as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc
    except Exception as exc:  # noqa: BLE001 - convert unexpected failures to API errors
        logger.exception("Unexpected error while optimizing crew placement")
        raise HTTPException(
            status_code=500,
            detail="Optimization calculation failed",
        ) from exc
