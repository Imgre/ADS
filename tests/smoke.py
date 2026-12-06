"""Run the main dispatch workflow against ASP.NET Core and the real Python API."""

from contextlib import closing, contextmanager
from html import unescape
from http.cookiejar import CookieJar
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


def run():
    api_port, web_port = port(), port()
    while web_port == api_port:
        web_port = port()
    api_url, web_url = (f"http://127.0.0.1:{selected}" for selected in (api_port, web_port))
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

    with tempfile.TemporaryDirectory() as temporary:
        db_path = Path(temporary) / "smoke.db"

        def rows(query, *parameters):
            with closing(sqlite3.connect(db_path)) as db:
                return db.execute(query, parameters).fetchall()

        env = dict(os.environ, Database__Path=str(db_path), AnalyticsApi__BaseUrl=api_url)
        web_command = ["dotnet", str(DLL), "--urls", web_url]
        api_command = [sys.executable, "-B", "-m", "uvicorn", "app.main:app", "--app-dir", "analytics",
                       "--host", "127.0.0.1", "--port", str(api_port)]
        with serve(web_command, WEB, web_url, env):
            assert "Обстановка" in get("/")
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

            with serve(api_command, ROOT, api_url + "/health"):
                assert "MAE" in post("/Forecast/Calculate", "/Forecast")
                assert rows("SELECT HorizonHours, TrainingSamples, Mae >= 0 FROM ForecastRuns") == [(12, 4320, 1)]
                assert rows("SELECT COUNT(*) FROM ForecastDetails") == [(48,)]
                assert "План #1" in post("/Optimization/Calculate", "/Optimization", forecastId=1)
                assert rows("SELECT COUNT(*) FROM OptimizationResults") == [(5,)]
                assert "Бригада обновлена" in post("/Crews/Edit/1", "/Crews", district=4, status="Available")
                assert "Состав или районы свободных бригад изменились" in post("/Optimization/Apply/1", "/Optimization")
                assert rows("SELECT AppliedAtUtc FROM OptimizationRuns WHERE Id = 1") == [(None,)]

                assert "План #2" in post("/Optimization/Calculate", "/Optimization", forecastId=1)
                assert "План применён" in post("/Optimization/Apply/2", "/Optimization")
                assert "Этот план уже применён" in post("/Optimization/Apply/2", "/Optimization")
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
