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
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import HTTPCookieProcessor, Request, build_opener, urlopen

ROOT = Path(__file__).resolve().parents[1]
WEB = ROOT / "src" / "Web"
DLL = WEB / "bin" / "Debug" / "net10.0" / "Web.dll"


def port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


@contextmanager
def serve(args, directory, url, env=None, readiness_headers=None, readiness_path="/"):
    readiness_url = url + readiness_path
    readiness_request = Request(readiness_url, headers=readiness_headers or {})
    with tempfile.TemporaryFile(mode="w+b") as output:
        with subprocess.Popen(args, cwd=directory, env=env, stdout=output, stderr=subprocess.STDOUT) as process:
            try:
                for _ in range(150):
                    if process.poll() is not None:
                        raise RuntimeError(f"Process exited: {args[0]}")
                    try:
                        with urlopen(readiness_request, timeout=1):
                            break
                    except HTTPError as error:
                        body = error.read().decode("utf-8", errors="replace")[:300]
                        raise RuntimeError(
                            f"Readiness endpoint returned HTTP {error.code} at {readiness_url}: {body}"
                        ) from error
                    except (TimeoutError, URLError):
                        time.sleep(0.15)
                else:
                    raise RuntimeError(f"No response at {readiness_url}")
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

        def auth_rows(query, *parameters):
            with closing(sqlite3.connect(auth_db_path)) as db:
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
            live_response = anonymous_get("/health/live")
            assert '"status":"ok"' in live_response
            assert '"service":"ads-web"' in live_response
            assert "Вход в систему" in anonymous_get("/")
            failed_login_get, _, failed_login = create_browser(web_url)
            failed_response = failed_login("admin", "Wrong-Password-For-Audit-2026!")
            assert "Не удалось выполнить вход" in failed_response
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE EventType = 'auth.login.failure' AND Succeeded = 0")[0][0] == 1

            assert "Обстановка" in login("admin", "Smoke-Admin-Password-2026!")
            users_page = get("/Admin/Users")
            assert "Пользователи и роли" in users_page
            assert "admin" in users_page and "dispatcher" in users_page and "observer" in users_page
            assert "Журнал безопасности" in get("/Admin/Audit")
            assert "Успешный вход" in get("/Admin/Audit")
            assert "Неудачная попытка входа" in get("/Admin/Audit")
            admin_user_id = auth_rows("""
                SELECT u.Id FROM AspNetUsers u
                JOIN AspNetUserRoles ur ON ur.UserId = u.Id
                JOIN AspNetRoles r ON r.Id = ur.RoleId
                WHERE u.UserName = 'admin' AND r.Name = 'Administrator'
                """)[0][0]
            self_disable_page = post(f"/Admin/Users/{admin_user_id}/Disable", "/Admin/Users")
            assert "Нельзя отключить или разблокировать собственную учётную запись" in self_disable_page
            self_role_page = post(f"/Admin/Users/{admin_user_id}/Role", "/Admin/Users", roleName="Dispatcher")
            assert "Нельзя менять собственную роль" in self_role_page

            created_user_page = post("/Admin/Users/Create", "/Admin/Users", **{
                "username": "smoke-managed", "password": "Smoke-Managed-Password-2026!", "roleName": "Observer"})
            assert "smoke-managed" in created_user_page
            managed_user_id = auth_rows("SELECT Id FROM AspNetUsers WHERE UserName = ?", "smoke-managed")[0][0]
            assert auth_rows("""
                SELECT r.Name FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                WHERE ur.UserId = ?
                """, managed_user_id) == [("Observer",)]

            role_changed_page = post(f"/Admin/Users/{managed_user_id}/Role", "/Admin/Users", roleName="Dispatcher")
            assert "Роль пользователя smoke-managed изменена" in role_changed_page
            assert auth_rows("""
                SELECT r.Name FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                WHERE ur.UserId = ?
                """, managed_user_id) == [("Dispatcher",)]

            managed_get, _, managed_login = create_browser(web_url)
            assert "Обстановка" in managed_login("smoke-managed", "Smoke-Managed-Password-2026!")
            assert "Недостаточно прав" in managed_get("/Admin")
            disabled_page = post(f"/Admin/Users/{managed_user_id}/Disable", "/Admin/Users")
            assert "Учётная запись smoke-managed отключена" in disabled_page
            assert "Вход в систему" in managed_get("/")
            enabled_page = post(f"/Admin/Users/{managed_user_id}/Enable", "/Admin/Users")
            assert "Учётная запись smoke-managed активирована" in enabled_page

            reset_page = post(f"/Admin/Users/{managed_user_id}/ResetPassword", "/Admin/Users", **{
                "newPassword": "Smoke-Managed-Reset-2026!"})
            assert "Пароль пользователя smoke-managed изменён" in reset_page
            managed_after_reset_get, _, managed_after_reset_login = create_browser(web_url)
            assert "Обстановка" in managed_after_reset_login("smoke-managed", "Smoke-Managed-Reset-2026!")
            audit_page = get("/Admin/Audit")
            assert "Создание пользователя" in audit_page
            assert "Изменение роли" in audit_page
            assert "Отключение пользователя" in audit_page
            assert "Включение пользователя" in audit_page
            assert "Сброс пароля" in audit_page
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE EventType = 'auth.login.success'")[0][0] >= 2
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE EventType = 'admin.user.role_changed' AND Succeeded = 1")[0][0] == 1
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE EventType = 'admin.user.password_reset' AND Succeeded = 1")[0][0] == 1
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE Details LIKE '%Smoke-Managed-Password-2026!%' OR Details LIKE '%Smoke-Managed-Reset-2026!%'")[0][0] == 0
            audit_columns = {row[1] for row in auth_rows("PRAGMA table_info(SecurityAuditEvents)")}
            assert "Password" not in audit_columns and "Token" not in audit_columns

            overview = get("/")
            assert "Распределение бригад по районам" in overview
            assert "Динамика зарегистрированных вызовов" in overview
            assert "Последний прогноз нагрузки" in overview
            assert "Последний план размещения" in overview
            assert "Активные вызовы" in overview
            assert overview.count('data-dashboard-metric=') == 3
            assert "Вызовы за 24 часа" not in overview
            assert "Вызовы за 7 дней" not in overview
            assert "Нагрузка по районам" not in overview
            assert "Оценочный диапазон:" not in overview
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
            architecture_script = get("/js/architecture.js")
            assert "async function refresh()" in architecture_script
            assert "traceCatalog = payload.traces" in architecture_script
            assert "renderStatuses(payload.components)" in architecture_script
            assert "window.setTimeout(refresh, pollInterval)" in architecture_script
            assert "Маршруты обработки данных" in architecture_page
            assert "История действий" in architecture_page
            assert 'data-trace-graph' in architecture_page
            assert 'data-route-play' in architecture_page
            assert 'data-route-replay' in architecture_page
            assert 'data-trace-zoom-in' in architecture_page
            assert 'data-trace-zoom-out' in architecture_page
            assert 'data-trace-zoom-reset' in architecture_page
            initial_architecture = json.loads(get("/Admin/Architecture/Status"))
            assert initial_architecture["components"]["web"]["state"] == "online"
            assert initial_architecture["components"]["database"]["state"] == "online"
            assert initial_architecture["components"]["analytics"]["state"] == "offline"
            trace_catalog = initial_architecture["traces"]
            assert {"call", "assignment", "completion", "forecast", "optimization", "optimization-applied"}.issubset(trace_catalog)
            assert all(item["traceKey"] in trace_catalog for item in initial_architecture["activities"])
            assert any(step["title"] == "CallsController.Create" for step in trace_catalog["call"]["steps"])
            assert any(step["title"] == "DispatchRepository.Assign" for step in trace_catalog["assignment"]["steps"])
            assert any("linear_sum_assignment" in step["technicalDetail"] for step in trace_catalog["optimization"]["steps"])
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
            assert "Недостаточно прав" in dispatcher_get("/Admin/Users")
            assert "Недостаточно прав" in dispatcher_get("/Admin/Audit")
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE EventType = 'auth.access_denied' AND Succeeded = 0")[0][0] >= 1

            observer_get, observer_post, observer_login = create_browser(web_url)
            assert "Обстановка" in observer_login("observer", "Smoke-Observer-Password-2026!")
            assert "Недостаточно прав" in observer_get("/Admin/Architecture")
            assert "Недостаточно прав" in observer_get("/Admin/Architecture/Status")
            assert "Недостаточно прав" in observer_post(
                "/Calls/Create", "/Calls", **{
                    "Input.Type": "Нельзя создать наблюдателю", "Input.Priority": 2, "Input.DistrictId": 1})
            assert rows("SELECT COUNT(*) FROM Calls WHERE CallType = 'Нельзя создать наблюдателю'") == [(0,)]

            # A bootstrap account's role can be managed; startup must not silently restore its original role.
            observer_id = auth_rows("SELECT Id FROM AspNetUsers WHERE UserName = 'observer'")[0][0]
            bootstrap_role_change = post(f"/Admin/Users/{observer_id}/Role", "/Admin/Users", roleName="Dispatcher")
            assert "Роль пользователя observer изменена" in bootstrap_role_change
            assert auth_rows("""
                SELECT r.Name FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                WHERE ur.UserId = ?
                """, observer_id) == [("Dispatcher",)]
            assert auth_rows("SELECT COUNT(*) FROM SecurityAuditEvents WHERE EventType = 'admin.user.role_changed' AND Succeeded = 1")[0][0] == 2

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
                assert "Вызовов за горизонт" in overview_with_forecast
                assert "Ожидаемая нагрузка по районам" in overview_with_forecast
                assert "сумма центральных почасовых прогнозов" in overview_with_forecast
                assert "Оценочный диапазон:" not in overview_with_forecast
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
                assert all(item["traceKey"] in updated_architecture["traces"] for item in updated_architecture["activities"])
                assert "Этот план уже применён" in post("/Optimization/Apply/2", "/Optimization")
                overview_with_plan = get("/")
                assert "План #2" in overview_with_plan
                assert "Применён" in overview_with_plan
                assert "Размещение участников: до и после" in overview_with_plan
                assert "Бригад в расчёте" in overview_with_plan
                assert "Сменят район" in overview_with_plan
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
            observer_id = auth_rows("SELECT Id FROM AspNetUsers WHERE UserName = 'observer'")[0][0]
            assert auth_rows("""
                SELECT r.Name FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId
                WHERE ur.UserId = ?
                """, observer_id) == [("Dispatcher",)]
            assert "Прогноз #1" in get("/Forecast/Index/1")
            assert "Применён" in get("/Optimization/Index/2")
            assert rows("""
                SELECT (SELECT COUNT(*) FROM Calls), (SELECT COUNT(*) FROM ForecastRuns),
                       (SELECT COUNT(*) FROM OptimizationRuns), (SELECT COUNT(*) FROM AmbulanceCrews)
                """) == saved_counts
            assert rows("PRAGMA foreign_key_check") == []

        production_web_port = port()
        production_web_url = f"http://127.0.0.1:{production_web_port}"
        production_env = dict(
            env,
            ASPNETCORE_ENVIRONMENT="Production",
            ReverseProxy__TrustLoopbackProxyHeaders="true",
            DataProtection__KeyRingPath=str(Path(temporary) / "production-key-ring"),
        )
        production_command = ["dotnet", str(DLL), "--urls", production_web_url]
        proxy_headers = {
            "Host": "smoke.trycloudflare.com",
            "X-Forwarded-Proto": "https",
            "X-Forwarded-For": "198.51.100.27",
        }
        with serve(
            production_command,
            WEB,
            production_web_url,
            production_env,
            readiness_headers=proxy_headers,
            readiness_path="/health/live",
        ):
            live_request = Request(production_web_url + "/health/live", headers=proxy_headers)
            with urlopen(live_request, timeout=5) as response:
                live_payload = json.loads(response.read().decode("utf-8"))
                assert live_payload == {"status": "ok", "service": "ads-web"}
                assert "max-age=" in response.headers.get("Strict-Transport-Security", "")

            login_request = Request(production_web_url + "/Account/Login", headers=proxy_headers)
            with urlopen(login_request, timeout=5) as response:
                cookies = response.headers.get_all("Set-Cookie", [])
                assert any(
                    "__Host-Dispatch.Antiforgery=" in cookie and "; secure" in cookie.casefold()
                    for cookie in cookies
                )
                assert "Вход в систему" in response.read().decode("utf-8")

            forbidden_host_request = Request(
                production_web_url + "/health/live",
                headers={"Host": "not-allowed.example.net", "X-Forwarded-Proto": "https"},
            )
            try:
                urlopen(forbidden_host_request, timeout=5)
            except HTTPError as error:
                assert error.code == 400
            else:
                raise AssertionError("Production host filtering accepted an unlisted host.")

        assert list((Path(temporary) / "production-key-ring").glob("*.xml"))
    print("Dispatch workflow and production proxy checks passed.")


if __name__ == "__main__":
    if not DLL.is_file():
        raise SystemExit("Run dotnet build src/Web before the smoke test.")
    run()
