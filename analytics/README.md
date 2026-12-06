# Python Analytics API

Аналитический сервис СППР: прогнозирует почасовое количество вызовов по районам
на 12 часов и предлагает распределение свободных бригад по районам. Сервис
получает данные через HTTP и **не подключается к SQLite**: источником истории,
справочников и статусов остаётся ASP.NET Core приложение.

> **Демонстрационный прототип.** Исторические данные в примерах синтетические.
> Сервис не предназначен для реальной диспетчеризации, медицинского триажа или
> принятия решений о здоровье людей.

## Требования

- Arch Linux или другой Linux;
- Python 3.10+ (в локальной разработке проекта используется Python из Arch);
- `venv` и `pip`;
- Git.

Для Python 3.14 pip должен подобрать совместимые сборки NumPy, SciPy и
scikit-learn из указанных диапазонов версий. Не устанавливайте Python-пакеты
глобально через `sudo pip`.

## Создание окружения на Arch Linux

Команды выполняются из корня Git-репозитория:

```bash
python --version
python -m venv .venv
source .venv/bin/activate
python -m pip install --upgrade pip
python -m pip install -r analytics/requirements.txt
python -m pip check
```

При следующей работе активируйте уже созданное окружение:

```bash
source .venv/bin/activate
```

`.venv/`, кэши Python и pytest не должны попадать в Git. Убедитесь, что
корневой `.gitignore` содержит как минимум:

```gitignore
.venv/
__pycache__/
*.py[cod]
.pytest_cache/
```

## Тесты

Из корня репозитория и при активированном `.venv`:

```bash
python -m pytest -q analytics/tests
```

Проверка синтаксиса:

```bash
python -m compileall -q analytics/app analytics/tests analytics/examples
```

## Запуск API

Операционные endpoint `/forecast`, `/forecast/nyc` и `/optimize` требуют внутренний заголовок `X-Analytics-Api-Key`. Задайте случайный секрет длиной не менее 32 байт в окружении:

```bash
export ANALYTICS_API_KEY="$(python -c 'import secrets; print(secrets.token_hex(32))')"
export ANALYTICS_ENVIRONMENT=Development
python -m uvicorn app.main:app \
  --app-dir analytics \
  --reload \
  --host 127.0.0.1 \
  --port 8000
```

ASP.NET Core должен использовать то же значение через `AnalyticsApi__ApiKey`. Не передавайте API-ключ в URL или query string. `/health` оставлен без ключа для локальной проверки liveness. В Production установите `ANALYTICS_ENVIRONMENT=Production`: Swagger, ReDoc и OpenAPI JSON тогда отключаются.

После запуска доступны:

- Health check: <http://127.0.0.1:8000/health>
- Swagger UI: <http://127.0.0.1:8000/docs> (только Development)
- ReDoc: <http://127.0.0.1:8000/redoc> (только Development)
- OpenAPI JSON: <http://127.0.0.1:8000/openapi.json> (только Development)

## HTTP-контракты

Все JSON-поля используют `camelCase`; дата и время передаются в ISO 8601 UTC.

| Метод и путь | Назначение | Успех |
|---|---|---|
| `GET /health` | Проверка доступности процесса | `200` |
| `POST /forecast` | Прогноз по районам на 12 часов | `200` |
| `POST /optimize` | Размещение переданных свободных бригад | `200` |

### Прогнозирование

Endpoint принимает `horizonHours`, `startAtUtc`, `districts` и `history`.
Для каждого района ожидается не менее 45 дней непрерывной почасовой истории;
каждый час, включая часы без вызовов, передаётся явно с `callsCount: 0`.

Чтобы создать полный синтетический запрос с четырьмя районами и 45 днями истории:

```bash
python analytics/examples/generate_forecast_request.py \
  --output /tmp/forecast-request.json
```

Отправить запрос запущенному сервису:

```bash
curl --fail-with-body --silent --show-error \
  -X POST http://127.0.0.1:8000/forecast \
  -H 'Content-Type: application/json' \
  --data-binary @/tmp/forecast-request.json \
  | python -m json.tool
```

Ожидаемая структура успешного ответа:

```json
{
  "modelName": "RandomForestRegressor",
  "mae": 1.25,
  "trainingSamples": 4320,
  "horizonHours": 12,
  "items": [
    {
      "districtId": 1,
      "forecastAtUtc": "2026-11-30T12:00:00Z",
      "predictedCalls": 2.4,
      "lowerBound": 0.8,
      "upperBound": 4.1
    }
  ]
}
```

Числа выше иллюстрируют формат, а не фиксированный результат модели. В реальном
ответе `items` содержит 12 точек на каждый переданный район (48 точек для
четырёх районов). `mae` — метрика на последнем хронологическом отрезке; диапазон
`lowerBound`–`upperBound` является эмпирической оценкой, а не клинически
валидированным доверительным интервалом.

### Оптимизация

Готовый валидный пример запроса находится в
`analytics/examples/optimize_request.json`. Отправить его можно так:

```bash
curl --fail-with-body --silent --show-error \
  -X POST http://127.0.0.1:8000/optimize \
  -H 'Content-Type: application/json' \
  --data-binary @analytics/examples/optimize_request.json \
  | python -m json.tool
```

Ответ содержит `algorithm`, `totalRelocationMinutes`, `assignments` и
`districtCoverage`. Каждая переданная бригада встречается ровно в одном
назначении. Матрица `travelTimes` должна содержать все пары «текущий район
бригады → целевой район».

## Ошибки API

| HTTP | Значение |
|---|---|
| `400` | История прогноза недостаточна или не образует непрерывный почасовой ряд |
| `422` | JSON не прошёл валидацию или матрица оптимизации неполная |
| `500` | Внутренняя ошибка вычисления; детали исключения остаются в логах сервера |

Ошибки возвращаются объектом вида `{"detail": "..."}`.

## Зависимости и предупреждения TestClient

`requirements.txt` содержит диапазоны совместимых версий, а не lock-файл.
После успешной установки на целевой машине зафиксируйте фактические версии для
повторяемого демонстрационного окружения:

```bash
python -m pip freeze > analytics/requirements.lock.txt
```

`httpx2` включён для современного адаптера Starlette `TestClient`; `httpx`
оставлен как совместимый fallback для окружений со старыми версиями Starlette.
Приложение не использует ни один из этих клиентов в runtime-коде.

## Структура модуля

```text
analytics/
├── app/
│   ├── main.py           # FastAPI endpoints
│   ├── schemas.py        # Pydantic HTTP contracts
│   ├── forecasting.py    # RandomForest + MAE + empirical bounds
│   └── optimization.py   # Largest remainder + Hungarian assignment
├── examples/
│   ├── generate_forecast_request.py
│   └── optimize_request.json
└── tests/                # Unit and HTTP integration tests
```
