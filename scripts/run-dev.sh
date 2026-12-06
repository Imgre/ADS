#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

PYTHON="$ROOT_DIR/.venv/bin/python"
if [[ ! -x "$PYTHON" ]]; then
    echo "Не найдено .venv. Сначала создайте окружение и установите analytics/requirements.txt." >&2
    exit 1
fi
if ! command -v dotnet >/dev/null 2>&1; then
    echo "Не найден dotnet. Установите .NET 10 SDK (на Arch: dotnet-sdk и aspnet-targeting-pack)." >&2
    exit 1
fi
if ! dotnet --list-sdks | grep -q '^10\.'; then
    echo "Для этого проекта требуется .NET 10 SDK. Установленные SDK:" >&2
    dotnet --list-sdks >&2
    exit 1
fi

if [[ -f "$ROOT_DIR/.env.local" ]]; then
    # This file is a local shell configuration and must never be committed.
    set -a
    # shellcheck disable=SC1091
    source "$ROOT_DIR/.env.local"
    set +a
fi

API_KEY="${ANALYTICS_API_KEY:-${AnalyticsApi__ApiKey:-}}"
if [[ -z "$API_KEY" ]]; then
    API_KEY="$("$PYTHON" -c 'import secrets; print(secrets.token_hex(32))')"
fi
if [[ "${#API_KEY}" -lt 32 ]]; then
    echo "ANALYTICS_API_KEY должен содержать не менее 32 символов." >&2
    exit 1
fi

export ANALYTICS_API_KEY="$API_KEY"
export AnalyticsApi__ApiKey="$API_KEY"
export ANALYTICS_ENVIRONMENT=Development
export ASPNETCORE_ENVIRONMENT=Development

API_PORT="${ANALYTICS_API_PORT:-8000}"
WEB_PORT="${WEB_PORT:-5272}"
export AnalyticsApi__BaseUrl="${AnalyticsApi__BaseUrl:-http://127.0.0.1:${API_PORT}}"
WEB_URL="http://127.0.0.1:${WEB_PORT}"
export ASPNETCORE_URLS="$WEB_URL"

"$PYTHON" -m uvicorn app.main:app --app-dir "$ROOT_DIR/analytics" \
    --host 127.0.0.1 --port "$API_PORT" &
API_PID=$!
cleanup() {
    if kill -0 "$API_PID" 2>/dev/null; then
        kill "$API_PID" 2>/dev/null || true
        wait "$API_PID" 2>/dev/null || true
    fi
}
trap cleanup EXIT INT TERM

for _ in $(seq 1 80); do
    if "$PYTHON" -c "import json, urllib.request; response = urllib.request.urlopen('http://127.0.0.1:${API_PORT}/health', timeout=0.5); payload = json.load(response); assert payload.get('service') == 'ambulance-analytics' and payload.get('status') == 'ok'" >/dev/null 2>&1; then
        break
    fi
    if ! kill -0 "$API_PID" 2>/dev/null; then
        echo "Python API завершился при запуске." >&2
        wait "$API_PID" || true
        exit 1
    fi
    sleep 0.25
done

if ! "$PYTHON" -c "import json, urllib.request; response = urllib.request.urlopen('http://127.0.0.1:${API_PORT}/health', timeout=1); payload = json.load(response); assert payload.get('service') == 'ambulance-analytics' and payload.get('status') == 'ok'" >/dev/null 2>&1; then
    echo "Python API не ответил на health check: http://127.0.0.1:${API_PORT}/health" >&2
    exit 1
fi

printf '\nСайт:       %s\nPython API: %s\n' "$WEB_URL" "http://127.0.0.1:${API_PORT}"
printf 'Swagger:    %s/docs (только Development)\n\n' "http://127.0.0.1:${API_PORT}"
AUTH_DB_PATH="${Authentication__DatabasePath:-App_Data/auth.db}"
if [[ "$AUTH_DB_PATH" != /* ]]; then
    AUTH_DB_PATH="$ROOT_DIR/src/Web/$AUTH_DB_PATH"
fi
if [[ -z "${BootstrapUsers__Admin__Username:-}" || -z "${BootstrapUsers__Admin__Password:-}" ]]; then
    if [[ ! -f "$AUTH_DB_PATH" ]]; then
        echo "Первый запуск: задайте BootstrapUsers__Admin__Username и BootstrapUsers__Admin__Password в .env.local." >&2
        exit 1
    fi
fi

dotnet run --project "$ROOT_DIR/src/Web/Web.csproj" --no-launch-profile
