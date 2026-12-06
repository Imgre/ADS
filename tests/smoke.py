"""Run the main dispatch workflow against ASP.NET Core and the real Python API."""

from contextlib import closing, contextmanager
from html import unescape
from http.cookiejar import CookieJar
import json
import os
from pathlib import Path
import re
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
from urllib.error import URLError
from urllib.parse import urlencode
from urllib.request import HTTPCookieProcessor, build_opener, urlopen

ROOT = Path(__file__).resolve().parents[1]
WEB = ROOT / "src" / "Web"
DLL = WEB / "bin" / "Debug" / "net10.0" / "Web.dll"


def port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


@contextmanager
def serve(args, directory, url, env=None):
    with tempfile.TemporaryFile(mode="w+b") as output:
        with subprocess.Popen(args, cwd=directory, env=env, stdout=output, stderr=subprocess.STDOUT) as process:
            try:
                for _ in range(150):
                    if process.poll() is not None:
                        raise RuntimeError(f"Process exited: {args[0]}")
                    try:
                        with urlopen(url, timeout=1):
                            break
                    except (TimeoutError, URLError):
                        time.sleep(0.15)
                else:
                    raise RuntimeError(f"No response at {url}")
                yield process
            except Exception:
                output.seek(0)
                print(output.read().decode("utf-8", errors="replace"), file=sys.stderr)
                raise
            finally:
                if process.poll() is None:
                    process.terminate()
                    process.wait(timeout=10)


def create_browser(web_url):
    browser = build_opener(HTTPCookieProcessor(CookieJar()))

    def get(path):
        with browser.open(web_url + path, timeout=40) as response:
            return unescape(response.read().decode("utf-8"))

    def post(path, source, **fields):
        form = get(source)
        token = re.search(r'name="__RequestVerificationToken"[^>]+value="([^"]+)"', form)
        if token is None:
            raise AssertionError(f"Missing antiforgery token in {source}")
        data = urlencode(dict(fields, __RequestVerificationToken=token[1])).encode()
        with browser.open(web_url + path, data=data, timeout=40) as response:
            return unescape(response.read().decode("utf-8"))

    def login(username, password):
        return post("/Account/Login", "/Account/Login",
                    **{"Input.Username": username, "Input.Password": password})

    return get, post, login


def run():
    api_port, web_port = port(), port()
    while web_port == api_port:
        web_port = port()
    api_url, web_url = (f"http://127.0.0.1:{selected}" for selected in (api_port, web_port))

    with tempfile.TemporaryDirectory() as temporary:
        db_path = Path(temporary) / "smoke.db"
        auth_db_path = Path(temporary) / "auth.db"
        api_key = "smoke-test-" + ("x" * 48)

        def rows(query, *parameters):
            with closing(sqlite3.connect(db_path)) as db:
                return db.execute(query, parameters).fetchall()

        env = dict(
            os.environ,
            Database__Path=str(db_path),
            Authentication__DatabasePath=str(auth_db_path),
            AnalyticsApi__BaseUrl=api_url,
            AnalyticsApi__ApiKey=api_key,
            ANALYTICS_API_KEY=api_key,
            ANALYTICS_ENVIRONMENT="Development",
            BootstrapUsers__Admin__Username="admin",
            BootstrapUsers__Admin__Password="Smoke-Admin-Password-2026!",
            BootstrapUsers__Dispatcher__Username="dispatcher",
            BootstrapUsers__Dispatcher__Password="Smoke-Dispatcher-Password-2026!",
            BootstrapUsers__Observer__Username="observer",
            BootstrapUsers__Observer__Password="Smoke-Observer-Password-2026!",
            ASPNETCORE_ENVIRONMENT="Development",
        )
        web_command = ["dotnet", str(DLL), "--urls", web_url]
        api_command = [sys.executable, "-B", "-m", "uvicorn", "app.main:app", "--app-dir", "analytics",
                       "--host", "127.0.0.1", "--port", str(api_port)]
        get, post, login = create_browser(web_url)
        with serve(web_command, WEB, web_url, env):
            anonymous_get, _, _ = create_browser(web_url)
            assert "Вход в систему" in anonymous_get("/")
            assert "Обстановка" in login("admin", "Smoke-Admin-Password-2026!")
            overview = get("/")
            assert "Бригады по районам" in overview
            assert "Вызовы по дням" in overview
            assert "Нагрузка по районам" in overview
            assert "Последний прогноз" in overview
            assert "Последний план распределения" in overview
            assert "Активные вызовы" in overview
            database_explorer = get("/Admin/Database")
            assert "Database Explorer" in database_explorer
            assert "Карта связей таблиц" in database_explorer
            assert "Интерактивная схема связей таблиц SQLite" in database_explorer
            assert database_explorer.count("data-graph-node") == 9
            assert database_explorer.count("data-graph-edge") == 12
            assert 'data-source="DistrictTravelTimes" data-target="Districts"' in database_explorer
            assert 'data-source="OptimizationResults" data-target="Districts"' in database_explorer
            assert "FromDistrictId" in database_explorer and "ToDistrictId" in database_explorer
            assert "data-graph-zoom-in" in database_explorer
            assert "data-graph-zoom-out" in database_explorer
            assert "data-graph-reset" in database_explorer
            assert "data-graph-zoom-level" in database_explorer
            assert "Несколько дочерних записей могут ссылаться на одну родительскую" in database_explorer
            assert "Каталог таблиц" in database_explorer
            for table_name in ("Districts", "AmbulanceCrews", "Calls", "CallAssignments",
                               "DistrictTravelTimes", "ForecastRuns", "ForecastDetails",
                               "OptimizationRuns", "OptimizationResults"):
                assert f'data-table="{table_name}"' in database_explorer
            architecture_page = get("/Admin/Architecture")
            assert "Архитектура системы" in architecture_page
            assert "Схема взаимодействия" in architecture_page
            assert "Последние события системы" in architecture_page
            initial_architecture = json.loads(get("/Admin/Architecture/Status"))
            assert initial_architecture["components"]["web"]["state"] == "online"
            assert initial_architecture["components"]["database"]["state"] == "online"
            assert initial_architecture["components"]["analytics"]["state"] == "offline"
            assert "Calls" in get("/Admin/Database/Calls")
            assert "CallAssignments" in get("/Admin/Database/CallAssignments")
            assert "Центральный" in get("/Admin/Database/Districts/Record?pk_Id=1")
            assert "12" in get("/Admin/Database/DistrictTravelTimes/Record?pk_FromDistrictId=1&pk_ToDistrictId=2")
            assert "AspNetUsers" not in get("/Admin/Database")
            assert "Записи не найдены" in get("/Admin/Database/Calls?query=%27%20OR%201%3D1--")
            assert "pk_Id=1" in get("/Admin/Database/Districts")

            dispatcher_get, _, dispatcher_login = create_browser(web_url)
            assert "Обстановка" in dispatcher_login("dispatcher", "Smoke-Dispatcher-Password-2026!")
            assert "Недостаточно прав" in dispatcher_get("/Admin")
            assert "Недостаточно прав" in dispatcher_get("/Admin/Architecture")
            assert "Недостаточно прав" in dispatcher_get("/Admin/Architecture/Status")
            assert "Недостаточно прав" in dispatcher_get("/Admin/Database")

            observer_get, observer_post, observer_login = create_browser(web_url)
            assert "Обстановка" in observer_login("observer", "Smoke-Observer-Password-2026!")
            assert "Недостаточно прав" in observer_get("/Admin/Architecture")
            assert "Недостаточно прав" in observer_get("/Admin/Architecture/Status")
            assert "Недостаточно прав" in observer_post(
                "/Calls/Create", "/Calls", **{
                    "Input.Type": "Нельзя создать наблюдателю", "Input.Priority": 2, "Input.DistrictId": 1})
            assert rows("SELECT COUNT(*) FROM Calls WHERE CallType = 'Нельзя создать наблюдателю'") == [(0,)]

            assert rows("SELECT COUNT(*) FROM Districts") == [(4,)]
            assert rows("SELECT COUNT(*) FROM AmbulanceCrews") == [(7,)]
            assert rows("SELECT COUNT(*) FROM DistrictTravelTimes") == [(16,)]
            assert rows("SELECT COUNT(*) FROM Calls WHERE Status='Completed'")[0][0] > 1000
            assert "Аналитический сервис недоступен" in post("/Forecast/Calculate", "/Forecast")

            assert "Вызов зарегистрирован" in post("/Calls/Create", "/Calls", **{
                "Input.Type": "Проверка интеграции", "Input.Priority": 3, "Input.DistrictId": 2})
            call_id = rows("SELECT Id FROM Calls WHERE CallType = 'Проверка интеграции'")[0][0]
            assert "Назначение невозможно" in post(f"/Calls/Assign/{call_id}", "/Calls", crewId=2)
            assert "Бригада назначена" in post(f"/Calls/Assign/{call_id}", "/Calls", crewId=1)
            assert rows("SELECT Status FROM Calls WHERE Id = ?", call_id) == [("Assigned",)]
            assert rows("SELECT Status FROM AmbulanceCrews WHERE Id = 1") == [("Busy",)]
            assert "Назначение невозможно" in post(f"/Calls/Assign/{call_id}", "/Calls", crewId=3)
            assert rows("SELECT Status FROM AmbulanceCrews WHERE Id = 3") == [("Available",)]
            assert "Вызов завершён" in post(f"/Calls/Complete/{call_id}", "/Calls")
            assert rows("SELECT Status, CurrentDistrictId FROM AmbulanceCrews WHERE Id = 1") == [("Available", 2)]
            assert rows("SELECT CompletedAtUtc IS NOT NULL FROM CallAssignments WHERE CallId = ?", call_id) == [(1,)]
            assert "Бригада добавлена" in post("/Crews/Create", "/Crews", code="Б-ТЕСТ", district=1, status="Offline")
            assert "Укажите уникальный код" in post("/Crews/Create", "/Crews", code="Б-ТЕСТ", district=2, status="Available")

            with serve(api_command, ROOT, api_url + "/health", env):
                live_architecture = json.loads(get("/Admin/Architecture/Status"))
                assert live_architecture["components"]["analytics"]["state"] == "online"
                assert "call" in {item["type"] for item in live_architecture["activities"]}
                assert "MAE" in post("/Forecast/Calculate", "/Forecast")
                assert rows("SELECT HorizonHours, TrainingSamples, Mae >= 0 FROM ForecastRuns") == [(12, 4320, 1)]
                assert rows("SELECT COUNT(*) FROM ForecastDetails") == [(48,)]
                overview_with_forecast = get("/")
                assert "Прогноз #1" in overview_with_forecast
                assert "RandomForest" in overview_with_forecast
                assert "Ожидается вызовов" in overview_with_forecast
                assert "План #1" in post("/Optimization/Calculate", "/Optimization", forecastId=1)
                assert rows("SELECT COUNT(*) FROM OptimizationResults") == [(5,)]
                assert "Бригада обновлена" in post("/Crews/Edit/1", "/Crews", district=4, status="Available")
                assert "Состав или районы свободных бригад изменились" in post("/Optimization/Apply/1", "/Optimization")
                assert rows("SELECT AppliedAtUtc FROM OptimizationRuns WHERE Id = 1") == [(None,)]

                assert "План #2" in post("/Optimization/Calculate", "/Optimization", forecastId=1)
                assert "План применён" in post("/Optimization/Apply/2", "/Optimization")
                updated_architecture = json.loads(get("/Admin/Architecture/Status"))
                event_types = {item["type"] for item in updated_architecture["activities"]}
                assert {"forecast", "optimization", "optimization-applied"}.issubset(event_types)
                assert "Этот план уже применён" in post("/Optimization/Apply/2", "/Optimization")
                overview_with_plan = get("/")
                assert "План #2" in overview_with_plan
                assert "Применён" in overview_with_plan
                assert "Участники плана: до и после" in overview_with_plan
                assert rows("""
                    SELECT COUNT(*) FROM OptimizationResults r JOIN AmbulanceCrews c ON c.Id = r.CrewId
                    WHERE r.OptimizationRunId = 2 AND c.CurrentDistrictId = r.TargetDistrictId
                    """) == [(5,)]

            assert "Обстановка" in get("/")
            assert "Аналитический сервис недоступен" in post("/Optimization/Calculate", "/Optimization", forecastId=1)
            saved_counts = rows("""
                SELECT (SELECT COUNT(*) FROM Calls), (SELECT COUNT(*) FROM ForecastRuns),
                       (SELECT COUNT(*) FROM OptimizationRuns), (SELECT COUNT(*) FROM AmbulanceCrews)
                """)

        with serve(web_command, WEB, web_url, env):
            assert "Прогноз #1" in get("/Forecast/Index/1")
            assert "Применён" in get("/Optimization/Index/2")
            assert rows("""
                SELECT (SELECT COUNT(*) FROM Calls), (SELECT COUNT(*) FROM ForecastRuns),
                       (SELECT COUNT(*) FROM OptimizationRuns), (SELECT COUNT(*) FROM AmbulanceCrews)
                """) == saved_counts
            assert rows("PRAGMA foreign_key_check") == []
    print("Dispatch workflow passed.")


if __name__ == "__main__":
    if not DLL.is_file():
        raise SystemExit("Run dotnet build src/Web before the smoke test.")
    run()
