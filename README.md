# СППР для скорой помощи — README

Учебный веб-прототип системы поддержки диспетчерских решений: прогнозирование количества вызовов по районам на 12 часов и рекомендации по размещению свободных бригад.

> Важно: демонстрационный проект на синтетических данных. Не предназначен для реальной диспетчеризации, медицинского триажа или принятия решений о здоровье людей.

## Документы

- [`TZ_ambulance_decision_support.md`](TZ_ambulance_decision_support.md) — бизнес-ТЗ, функции, ограничения и критерии приёмки.
- [`SPECIFICATION.md`](SPECIFICATION.md) — структура проекта, схема SQLite, HTTP-контракты, разделение задач, тесты и подробный запуск.

## Стек

- ASP.NET Core MVC + Razor Views — веб-приложение.
- ADO.NET (`Microsoft.Data.Sqlite`) + SQLite — хранение данных.
- Python + FastAPI — аналитический HTTP-сервис.
- scikit-learn — прогноз вызовов; SciPy — алгоритм распределения бригад.

## Запуск (целевая структура после создания проектов)

Нужно запустить два процесса в отдельных терминалах.

### 1. Python API

```bash
python -m venv .venv
# Linux/macOS
source .venv/bin/activate
# Windows PowerShell: .venv\Scripts\Activate.ps1
pip install -r analytics/requirements.txt
uvicorn app.main:app --app-dir analytics --reload --port 8000
```

Проверка: `http://localhost:8000/health`; документация API: `http://localhost:8000/docs`.

### 2. ASP.NET Core

Во втором терминале из корня репозитория:

```bash
dotnet restore src/Web
dotnet run --project src/Web
```

Откройте локальный адрес, который напечатает `dotnet run`. База SQLite должна создаваться и заполняться демонстрационными данными автоматически при первом запуске.

## Разделение работы

- Разработчик A: каталог `src/Web/` — ASP.NET, SQLite/ADO.NET, интерфейс, транзакции и клиент Python API.
- Разработчик B: каталог `analytics/` — FastAPI, прогнозная модель, MAE, оценочный диапазон и алгоритм распределения.

Сначала согласовать JSON-контракты в `SPECIFICATION.md`, затем разрабатывать модули параллельно.
