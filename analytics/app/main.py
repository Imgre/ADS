"""HTTP entry point for the ambulance analytics service."""

from fastapi import FastAPI

from .schemas import HealthResponse

app = FastAPI(
    title="Ambulance Analytics API",
    description=(
        "Учебный аналитический сервис СППР: прогнозирование нагрузки "
        "и рекомендации по размещению бригад."
    ),
    version="0.1.0",
)


@app.get("/health", response_model=HealthResponse, tags=["System"])
async def health() -> HealthResponse:
    """Return a lightweight liveness check without touching external services."""
    return HealthResponse(status="ok", service="ambulance-analytics")
