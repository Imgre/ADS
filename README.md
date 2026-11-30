# СППР для скорой помощи — README

Учебный веб-прототип системы поддержки диспетчерских решений: прогнозирование количества вызовов по районам на 12 часов и рекомендации по размещению свободных бригад.

> Учебный прототип. Диспетчерский сценарий использует синтетические данные. Прогноз Нью-Йорка использует открытые исторические данные FDNY. Приложение не предназначено для реальной диспетчеризации.

## Документы

- [`TZ_ambulance_decision_support.md`](TZ_ambulance_decision_support.md) — бизнес-ТЗ, функции, ограничения и критерии приёмки.
- [`SPECIFICATION.md`](SPECIFICATION.md) — структура проекта, схема SQLite, HTTP-контракты, разделение задач, тесты и подробный запуск.

## Стек

- ASP.NET Core MVC + Razor Views — веб-приложение.
- ADO.NET (`Microsoft.Data.Sqlite`) + SQLite — хранение данных.
- Python + FastAPI — аналитический HTTP-сервис.
- scikit-learn — прогноз вызовов; SciPy — алгоритм распределения бригад.

## Запуск из Visual Studio

Откройте `ADS.sln` в Visual Studio 2026 с рабочей нагрузкой «Разработка ASP.NET и веб-приложений» и .NET 10 SDK. Стартовый проект — `Web`, созданный по шаблону ASP.NET Core MVC. Для готовой модели FDNY используйте Python 3.11 или новее. Запуск проверен на Python 3.12.

Если в корне репозитория ещё нет настроенного окружения Python, один раз выполните в PowerShell:

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r analytics/requirements.txt
```

Выберите профиль **СППР (MVC + Python)** и нажмите **F5**. Откроется сайт `http://localhost:5272`, аналитический API будет доступен на `http://127.0.0.1:8000`. Если API уже запущен, профиль использует существующий процесс. Профиль **MVC (внешний Python API)** запускает только сайт.

Если Visual Studio сообщит об ошибке восстановления пакетов, выполните `dotnet restore ADS.sln` из корня репозитория и повторите запуск.

## Локальный запуск

Нужны Python 3.10+ и .NET 10 SDK. Запускайте оба процесса из корня репозитория в отдельных терминалах.

### 1. Python API

```bash
python -m venv .venv
# Linux/macOS
source .venv/bin/activate
# Windows PowerShell: .venv\Scripts\Activate.ps1
pip install -r analytics/requirements.txt
python -m uvicorn app.main:app --app-dir analytics --host 127.0.0.1 --port 8000
```

Проверка: `http://localhost:8000/health`; документация API: `http://localhost:8000/docs`.

### 2. ASP.NET Core

Во втором терминале из корня репозитория:

```bash
dotnet restore src/Web
dotnet run --project src/Web --no-launch-profile --urls http://localhost:5272
```

Откройте <http://localhost:5272>. База SQLite создаётся и заполняется демонстрационными данными автоматически при первом запуске. По умолчанию файл хранится в `src/Web/App_Data/dispatch.db`.

Путь к базе, адрес Python API и таймаут настраиваются в `src/Web/appsettings.json` или через переменные окружения `Database__Path`, `AnalyticsApi__BaseUrl` и `AnalyticsApi__TimeoutSeconds`. Относительный путь к базе отсчитывается от корня веб-проекта.

## Модель на данных FDNY

На странице **Прогноз → Прогноз Нью-Йорка** доступен прогноз на 12 часов для Bronx, Brooklyn, Manhattan, Queens и Staten Island. В API ему соответствует `GET /forecast/nyc`. Параметр `startAtUtc` можно задать как полный час в UTC. По умолчанию используется текущий час.

Данные загружаются из [EMS Incident Dispatch Data, NYC Open Data](https://data.cityofnewyork.us/Public-Safety/EMS-Incident-Dispatch-Data/76xm-jjuj) как почасовые количества по районам. Период по умолчанию — 01.10.2025–30.09.2026 включительно. Время признаков — `America/New_York`. Из выборки исключаются пропущенный весенний и повторённый осенний часы. Последние 28 дней отводятся для оценки MAE, затем итоговые модели обучаются на всех пригодных часах. Сравнение в отчёте — среднее число инцидентов в тот же час и день недели на обучающей части.

Готовая модель `analytics/artifacts/nyc_random_forest.joblib` и отчёт `analytics/artifacts/nyc_metrics.json` входят в репозиторий. Чтобы заново скачать почасовые агрегаты и обучить модель, выполните из корня репозитория в активном `.venv`:

```bash
python -m pip install -r analytics/requirements.txt
python -m analytics.nyc_data
python -m analytics.train_nyc
```

Команды сохраняют `nyc_hourly.csv` и обновляют модель и отчёт в `analytics/artifacts/`. После смены версии scikit-learn заново обучите модели из сохранённого CSV. Прогноз FDNY отображается отдельно от учебных запусков и распределения бригад из SQLite.

## Проверка

- `python -m pytest -q analytics/tests` проверяет алгоритмы и HTTP-контракты.
- `dotnet build src/Web` проверяет сборку сайта.
- `python tests/smoke.py` после сборки проверяет сайт, Python API и сохранение данных на временной SQLite-базе.
- На сайте создайте вызов, назначьте и освободите бригаду. Постройте прогноз, рассчитайте и примените план распределения. Перезапустите сайт и откройте сохранённые результаты. Остановите Python API и убедитесь, что дашборд открывается, а расчёт сообщает о недоступности сервиса.

## Разделение работы

- Разработчик A: каталог `src/Web/` — ASP.NET, SQLite/ADO.NET, интерфейс, транзакции и клиент Python API.
- Разработчик B: каталог `analytics/` — FastAPI, прогнозная модель, MAE, оценочный диапазон и алгоритм распределения.

Сначала согласовать JSON-контракты в `SPECIFICATION.md`, затем разрабатывать модули параллельно.
