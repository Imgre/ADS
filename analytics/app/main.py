"""HTTP entry point for the ambulance analytics service."""

from __future__ import annotations

import logging

from fastapi import FastAPI, HTTPException, Request
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse

from .forecasting import ForecastDataError, build_forecast
from .schemas import ErrorResponse, ForecastRequest, ForecastResponse, HealthResponse

logger = logging.getLogger(__name__)

app = FastAPI(
    title="Ambulance Analytics API",
    description=(
        "Учебный аналитический сервис СППР: прогнозирование нагрузки "
        "и рекомендации по размещению бригад."
    ),
    version="0.2.0",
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
