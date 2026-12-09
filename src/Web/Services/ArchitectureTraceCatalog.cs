using Web.Models;

namespace Web.Services;

/// <summary>
/// Documented success-path maps for real operation types stored in the dispatch database.
/// The event confirms that an operation was persisted; the map explains the corresponding
/// code path. It is not a runtime call-stack trace or a claim that every internal method call
/// was individually instrumented.
/// </summary>
public static class ArchitectureTraceCatalog
{
    public static IReadOnlyDictionary<string, ArchitectureTrace> All { get; } =
        new Dictionary<string, ArchitectureTrace>(StringComparer.Ordinal)
        {
            ["call"] = new(
                "Регистрация вызова",
                "Форма диспетчера проходит MVC-валидацию, после чего DispatchRepository записывает новый вызов в dispatch.db.",
                [
                    new("browser", "Клиент", "Форма вызова", "Браузер · POST /Calls/Create",
                        "Диспетчер заполняет тип вызова, приоритет и район. Браузер отправляет форму на сервер; браузер не обращается к SQLite напрямую.",
                        "HTTP POST /Calls/Create · antiforgery token", "POST"),
                    new("mvc", "ASP.NET Core", "CallsController.Create", "Маршрутизация и проверка прав",
                        "MVC направляет POST в CallsController. Атрибут CanDispatch допускает диспетчера или администратора.",
                        "Controllers/CallsController.cs · Create(NewCall input)", "Action"),
                    new("validation", "ASP.NET Core", "Проверка ModelState", "Валидация входной модели",
                        "Контроллер проверяет ModelState. При ошибках форма возвращается пользователю; сохранённое событие означает, что успешная ветка прошла проверку.",
                        "if (ModelState.IsValid)", "Validated"),
                    new("dispatch", "Слой данных", "DispatchRepository.Create", "Подготовка INSERT",
                        "Репозиторий выполняет параметризованный INSERT ... SELECT. Район должен существовать; время создания формируется сервером.",
                        "Data/DispatchRepository.cs · Create(NewCall input)", "SQL"),
                    new("sqlite", "Хранилище", "SQLite · Calls", "Запись новой сущности",
                        "В таблицу Calls добавляется запись со статусом New, типом, приоритетом, районом и UTC-временем. Назначенная бригада пока отсутствует.",
                        "INSERT INTO Calls · Status = 'New'", "INSERT"),
                    new("response", "Ответ пользователю", "TempData и Redirect", "Завершение запроса",
                        "После успешной записи контроллер помещает уведомление в TempData и перенаправляет диспетчера к списку новых вызовов.",
                        "TempData['Notice'] · RedirectToAction(Index)", "Redirect")
                ]),
            ["assignment"] = new(
                "Назначение бригады",
                "Сервер проверяет доступность бригады и статус вызова, затем одной транзакцией обновляет три связанные таблицы.",
                [
                    new("browser", "Клиент", "Выбор бригады", "Браузер · POST /Calls/Assign",
                        "Диспетчер выбирает свободную бригаду для нового вызова и отправляет идентификаторы вызова и бригады.",
                        "HTTP POST /Calls/Assign · callId · crewId", "POST"),
                    new("mvc", "ASP.NET Core", "CallsController.Assign", "Проверка полномочий",
                        "Контроллер принимает запрос только от роли Dispatcher или Administrator и передаёт работу в репозиторий.",
                        "Controllers/CallsController.cs · Assign(long id, int crewId)", "Repository"),
                    new("dispatch", "Слой данных", "DispatchRepository.Assign", "Открытие транзакции",
                        "Репозиторий начинает транзакцию SQLite. Все последующие изменения должны завершиться вместе либо откатиться.",
                        "Data/DispatchRepository.cs · BeginTransaction()", "BEGIN TX"),
                    new("crew", "Проверка ресурса", "Проверка бригады", "UPDATE AmbulanceCrews",
                        "Бригада переводится в Busy только при условии, что её текущий статус Available. Если обновлена не одна строка, операция завершается без commit.",
                        "UPDATE AmbulanceCrews SET Status = 'Busy' WHERE Status = 'Available'", "Crew OK"),
                    new("call", "Проверка вызова", "Обновление вызова", "UPDATE Calls",
                        "Вызов получает статус Assigned и идентификатор бригады только если до операции его статус был New.",
                        "UPDATE Calls · Status = 'Assigned' · AssignedCrewId", "Call OK"),
                    new("assignment", "Хранилище", "История назначения", "INSERT CallAssignments",
                        "В отдельную запись сохраняются CallId, CrewId и время назначения. Затем транзакция фиксирует все три изменения.",
                        "INSERT INTO CallAssignments · transaction.Commit()", "COMMIT"),
                    new("response", "Ответ пользователю", "Уведомление диспетчера", "Redirect к списку вызовов",
                        "После успешного commit контроллер показывает сообщение об успешном назначении. При неуспехе транзакция не фиксируется.",
                        "TempData['Notice'] · RedirectToAction(Index)", "Redirect")
                ]),
            ["completion"] = new(
                "Завершение вызова",
                "Система проверяет активное назначение и согласованно завершает вызов, освобождает бригаду и закрывает запись назначения.",
                [
                    new("browser", "Клиент", "Команда завершения", "Браузер · POST /Calls/Complete",
                        "Диспетчер подтверждает завершение активного вызова.",
                        "HTTP POST /Calls/Complete · callId", "POST"),
                    new("mvc", "ASP.NET Core", "CallsController.Complete", "Проверка полномочий",
                        "Контроллер проверяет право диспетчерской операции и вызывает DispatchRepository.Complete.",
                        "Controllers/CallsController.cs · Complete(long id)", "Repository"),
                    new("dispatch", "Слой данных", "Начало транзакции", "DispatchRepository.Complete",
                        "Репозиторий открывает транзакцию и считывает район и AssignedCrewId только для вызова со статусом Assigned.",
                        "SELECT DistrictId, AssignedCrewId FROM Calls WHERE Status = 'Assigned'", "Read"),
                    new("assignment", "Хранилище", "Закрытие назначения", "UPDATE CallAssignments",
                        "У активной записи назначения устанавливается CompletedAtUtc. Если активной записи нет, операция не фиксируется.",
                        "UPDATE CallAssignments WHERE CompletedAtUtc IS NULL", "Assignment"),
                    new("crew", "Состояние ресурса", "Освобождение бригады", "UPDATE AmbulanceCrews",
                        "Бригада переводится в Available и возвращается в район вызова. Обновляется только бригада со статусом Busy.",
                        "UPDATE AmbulanceCrews · Status = 'Available'", "Crew"),
                    new("call", "Хранилище", "Завершение вызова", "UPDATE Calls",
                        "Статус вызова меняется на Completed. После всех обновлений транзакция фиксируется единым commit.",
                        "UPDATE Calls · Status = 'Completed' · COMMIT", "COMMIT"),
                    new("response", "Ответ пользователю", "Подтверждение завершения", "Redirect к списку вызовов",
                        "Контроллер показывает уведомление, что вызов завершён, а бригада снова доступна.",
                        "TempData['Notice'] · RedirectToAction(Index)", "Redirect")
                ]),
            ["forecast"] = new(
                "Построение прогноза",
                "ASP.NET собирает почасовую историю, передаёт JSON во внутренний FastAPI, проверяет ответ и сохраняет результат прогноза.",
                [
                    new("browser", "Клиент", "Запуск прогноза", "Браузер · POST /Forecast/Calculate",
                        "Диспетчер запускает расчёт прогноза на странице аналитики.",
                        "HTTP POST /Forecast/Calculate", "POST"),
                    new("controller", "ASP.NET Core", "ForecastController.Calculate", "Оркестрация операции",
                        "Контроллер запускает подготовку входных данных, обращение к аналитическому API и последующее сохранение результата.",
                        "Controllers/ForecastController.cs · Calculate()", "Prepare"),
                    new("repository", "Слой данных", "PrepareForecast", "AnalyticsRepository · .NET",
                        "Из dispatch.db читаются районы и вызовы за последние 45 дней. История агрегируется по часам; часы без вызовов добавляются с нулём.",
                        "Data/AnalyticsRepository.cs · PrepareForecast()", "History"),
                    new("client", "Интеграционный слой", "AnalyticsApiClient", "HTTP-клиент .NET",
                        "Клиент сериализует ForecastRequest в JSON и отправляет запрос во внутренний API с заголовком X-Analytics-Api-Key.",
                        "Services/AnalyticsApiClient.cs · POST forecast", "JSON + key"),
                    new("fastapi", "Python API", "FastAPI · POST /forecast", "Контракт и обработчик",
                        "FastAPI проверяет Pydantic-контракт и передаёт данные в функцию построения прогноза. Endpoint защищён внутренним API-ключом.",
                        "analytics/app/main.py · create_forecast()", "Pydantic"),
                    new("model", "Машинное обучение", "RandomForestRegressor", "scikit-learn · по районам",
                        "Python формирует временные признаки, обучает Random Forest по каждому району и возвращает почасовые прогнозы с эмпирическими границами.",
                        "analytics/app/forecasting.py · build_forecast()", "Model output"),
                    new("client-response", "Интеграционный слой", "Проверка ответа API", "Валидация результата в .NET",
                        "AnalyticsApiClient проверяет горизонт, название модели, число точек и соответствие ожидаемым парам район/час. Некорректный ответ отклоняется.",
                        "AnalyticsApiClient.CreateForecastAsync()", "DTO check"),
                    new("save", "Слой данных", "SaveForecast", "AnalyticsRepository · SQLite",
                        "В одной транзакции сохраняются ForecastRuns и все строки ForecastDetails. После commit пользователь переходит к сохранённому прогнозу.",
                        "Data/AnalyticsRepository.cs · SaveForecast() · ForecastRuns / ForecastDetails", "Save TX")
                ]),
            ["optimization"] = new(
                "Расчёт распределения бригад",
                "ASP.NET собирает спрос, доступные бригады и матрицу перемещений; Python рассчитывает целевые места и оптимальное назначение.",
                [
                    new("browser", "Клиент", "Запуск оптимизации", "Браузер · POST /Optimization/Calculate",
                        "Диспетчер выбирает сохранённый прогноз и запускает расчёт распределения свободных бригад.",
                        "HTTP POST /Optimization/Calculate · forecastId", "POST"),
                    new("controller", "ASP.NET Core", "OptimizationController.Calculate", "Оркестрация операции",
                        "Контроллер получает сохранённый прогноз, инициирует подготовку запроса, вызывает Python API и сохраняет полученный план.",
                        "Controllers/OptimizationController.cs · Calculate()", "Подготовить входные данные"),
                    new("repository", "Слой данных", "PrepareOptimization", "AnalyticsRepository · .NET",
                        "В транзакции читаются суммарный прогноз спроса по районам, свободные бригады и полная матрица времени перемещения.",
                        "Data/AnalyticsRepository.cs · PrepareOptimization()", "Input DTO"),
                    new("client", "Интеграционный слой", "AnalyticsApiClient", "HTTP-клиент .NET",
                        "Запрос сериализуется в JSON и отправляется в локальный FastAPI с внутренним API-ключом.",
                        "Services/AnalyticsApiClient.cs · POST optimize", "JSON + key"),
                    new("fastapi", "Python API", "FastAPI · POST /optimize", "Контракт и обработчик",
                        "FastAPI проверяет входной контракт и запускает вычислительную функцию оптимизации.",
                        "analytics/app/main.py · optimize_crews()", "Pydantic"),
                    new("solver", "Оптимизация", "Largest Remainder", "Hungarian · SciPy",
                        "Метод наибольших остатков распределяет количество мест по спросу. SciPy linear_sum_assignment подбирает соответствие бригад и мест с минимальной суммой времени перемещения.",
                        "analytics/app/optimization.py · build_optimization() · linear_sum_assignment", "Model output"),
                    new("validation", "Интеграционный слой", "Проверка плана", "Валидация ответа в .NET",
                        "Клиент проверяет полноту списка назначений: каждая переданная бригада присутствует ровно один раз, а целевые районы принадлежат запросу.",
                        "AnalyticsApiClient.OptimizeAsync()", "DTO check"),
                    new("save", "Слой данных", "SaveOptimization", "AnalyticsRepository · SQLite",
                        "В одной транзакции записываются OptimizationRuns и OptimizationResults. Позиции до перемещения сохраняются как снимок для последующей проверки.",
                        "Data/AnalyticsRepository.cs · SaveOptimization()", "Save TX")
                ]),
            ["optimization-applied"] = new(
                "Применение плана распределения",
                "Сохранённая рекомендация повторно проверяется на актуальность; только после этого позиции бригад обновляются транзакционно.",
                [
                    new("browser", "Клиент", "Подтверждение плана", "Браузер · POST /Optimization/Apply",
                        "Диспетчер нажимает «Применить план» для ранее рассчитанной рекомендации.",
                        "HTTP POST /Optimization/Apply · id", "POST"),
                    new("controller", "ASP.NET Core", "OptimizationController.Apply", "Вызов бизнес-операции",
                        "Контроллер передаёт идентификатор плана в AnalyticsRepository.Apply и показывает сообщение по результату.",
                        "Controllers/OptimizationController.cs · Apply(long id)", "Load plan"),
                    new("repository", "Слой данных", "Apply saved plan", "AnalyticsRepository · .NET",
                        "Репозиторий открывает транзакцию, проверяет существование плана и то, что он ещё не был применён.",
                        "Data/AnalyticsRepository.cs · Apply()", "Pre-check"),
                    new("snapshot", "Контроль согласованности", "Сверка снимка бригад", "Проверка исходных позиций",
                        "Текущий состав свободных бригад и их районы сравниваются с сохранёнными исходными позициями плана. При расхождении операция отклоняется.",
                        "AvailableCrews(db, tx).SequenceEqual(originalPositions)", "Snapshot OK"),
                    new("crew-update", "Слой данных", "Перемещение бригад", "UPDATE AmbulanceCrews",
                        "Для каждой строки плана обновляется CurrentDistrictId. Изменения остаются внутри открытой транзакции.",
                        "UPDATE AmbulanceCrews SET CurrentDistrictId = $target", "UPDATE"),
                    new("run-update", "Хранилище", "Фиксация применения", "UPDATE OptimizationRuns",
                        "В OptimizationRuns записывается AppliedAtUtc, после чего одним commit фиксируются перемещения и факт применения плана.",
                        "UPDATE OptimizationRuns · AppliedAtUtc · COMMIT", "COMMIT"),
                    new("response", "Ответ пользователю", "Подтверждение диспетчеру", "Redirect к результату плана",
                        "Контроллер сообщает об успешном применении. Повторно применить тот же план нельзя.",
                        "TempData['Notice'] · RedirectToAction(Index)", "Redirect")
                ])
        };

    public static string GetTraceKey(string eventType) => All.ContainsKey(eventType) ? eventType : string.Empty;
}
