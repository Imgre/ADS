# Проигрыватель маршрутов архитектуры

Страница администратора `/Admin/Architecture` объединяет два типа информации:

1. **Записанные доменные события** из `dispatch.db` (`Calls`, `CallAssignments`, `ForecastRuns`, `OptimizationRuns`). Они подтверждают, что соответствующая операция была сохранена.
2. **Документированные успешные маршруты** из `ArchitectureTraceCatalog`. Они объясняют ожидаемый путь операции через MVC-контроллеры, репозитории, внутренний HTTP-клиент, FastAPI, Python-алгоритмы и SQLite.

Маршрут можно воспроизводить повторно: администратор выбирает одно и то же историческое событие и запускает его схему в любое время. Это не runtime call stack, не распределённая трассировка и не журнал каждого отдельного вызова метода. Выбранное событие определяет, какой документированный маршрут будет показан.

## Поддерживаемые типы событий

| Тип события | Маршрут | Основной путь в коде |
|---|---|---|
| `call` | Регистрация вызова | `CallsController.Create` → `DispatchRepository.Create` → `Calls` |
| `assignment` | Назначение бригады | `CallsController.Assign` → `DispatchRepository.Assign` → `AmbulanceCrews`, `Calls`, `CallAssignments` в одной транзакции |
| `completion` | Завершение вызова | `CallsController.Complete` → `DispatchRepository.Complete` → `CallAssignments`, `AmbulanceCrews`, `Calls` в одной транзакции |
| `forecast` | Построение прогноза | `ForecastController.Calculate` → `AnalyticsRepository` → `AnalyticsApiClient` → FastAPI `/forecast` → `forecasting.py` → `ForecastRuns`, `ForecastDetails` |
| `optimization` | Расчёт размещения бригад | `OptimizationController.Calculate` → `AnalyticsRepository` → `AnalyticsApiClient` → FastAPI `/optimize` → `optimization.py` → `OptimizationRuns`, `OptimizationResults` |
| `optimization-applied` | Применение сохранённого плана | `OptimizationController.Apply` → `AnalyticsRepository.Apply` → проверка актуальности → транзакция `AmbulanceCrews`, `OptimizationRuns` |

## Обновление маршрутов

Если меняются контроллер, сервис, метод репозитория, API endpoint или контракт хранения данных, необходимо обновить соответствующую запись в `ArchitectureTraceCatalog` и синхронизировать проверки контракта в `tests/smoke.py`.

Текущая лента показывает только успешные операции, для которых в бизнес-БД существует запись. Неудачные попытки не представляются как успешно завершённые маршруты. Если позднее понадобится полноценная runtime-трассировка, следует добавить идентификаторы корреляции операций и записывать шаги непосредственно в точках выполнения, а не выдавать документированный каталог за телеметрию реальных вызовов.
