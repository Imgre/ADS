namespace Web.Data;

public sealed class DbInitializer(SqliteConnectionFactory factory, TimeProvider clock)
{
    public void Initialize()
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        db.Execute("""
            CREATE TABLE IF NOT EXISTS Districts (
                Id INTEGER PRIMARY KEY, Name TEXT NOT NULL UNIQUE);
            CREATE TABLE IF NOT EXISTS AmbulanceCrews (
                Id INTEGER PRIMARY KEY, Code TEXT NOT NULL UNIQUE,
                Status TEXT NOT NULL CHECK (Status IN ('Available','Busy','Offline')),
                CurrentDistrictId INTEGER NOT NULL REFERENCES Districts(Id));
            CREATE TABLE IF NOT EXISTS Calls (
                Id INTEGER PRIMARY KEY, CallType TEXT NOT NULL, Priority INTEGER NOT NULL CHECK (Priority BETWEEN 1 AND 3),
                DistrictId INTEGER NOT NULL REFERENCES Districts(Id), CreatedAtUtc TEXT NOT NULL,
                Status TEXT NOT NULL CHECK (Status IN ('New','Assigned','Completed')),
                AssignedCrewId INTEGER REFERENCES AmbulanceCrews(Id),
                CHECK ((Status = 'New') = (AssignedCrewId IS NULL)));
            CREATE INDEX IF NOT EXISTS IX_Calls_Time_District ON Calls(CreatedAtUtc, DistrictId);
            CREATE TABLE IF NOT EXISTS CallAssignments (
                Id INTEGER PRIMARY KEY, CallId INTEGER NOT NULL UNIQUE REFERENCES Calls(Id),
                CrewId INTEGER NOT NULL REFERENCES AmbulanceCrews(Id), AssignedAtUtc TEXT NOT NULL, CompletedAtUtc TEXT);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Active_Assignments ON CallAssignments(CrewId) WHERE CompletedAtUtc IS NULL;
            CREATE TABLE IF NOT EXISTS DistrictTravelTimes (
                FromDistrictId INTEGER NOT NULL REFERENCES Districts(Id), ToDistrictId INTEGER NOT NULL REFERENCES Districts(Id),
                Minutes REAL NOT NULL CHECK (Minutes >= 0), PRIMARY KEY (FromDistrictId, ToDistrictId));
            CREATE TABLE IF NOT EXISTS ForecastRuns (
                Id INTEGER PRIMARY KEY, CreatedAtUtc TEXT NOT NULL, HorizonHours INTEGER NOT NULL,
                ModelName TEXT NOT NULL, Mae REAL, TrainingSamples INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS ForecastDetails (
                Id INTEGER PRIMARY KEY, ForecastRunId INTEGER NOT NULL REFERENCES ForecastRuns(Id),
                DistrictId INTEGER NOT NULL REFERENCES Districts(Id), ForecastAtUtc TEXT NOT NULL,
                PredictedCalls REAL NOT NULL, LowerBound REAL NOT NULL, UpperBound REAL NOT NULL,
                UNIQUE (ForecastRunId, DistrictId, ForecastAtUtc));
            CREATE TABLE IF NOT EXISTS OptimizationRuns (
                Id INTEGER PRIMARY KEY, ForecastRunId INTEGER NOT NULL REFERENCES ForecastRuns(Id), CreatedAtUtc TEXT NOT NULL,
                Algorithm TEXT NOT NULL, TotalRelocationMinutes REAL NOT NULL, AppliedAtUtc TEXT);
            CREATE TABLE IF NOT EXISTS OptimizationResults (
                Id INTEGER PRIMARY KEY, OptimizationRunId INTEGER NOT NULL REFERENCES OptimizationRuns(Id),
                CrewId INTEGER NOT NULL REFERENCES AmbulanceCrews(Id),
                OriginDistrictId INTEGER NOT NULL REFERENCES Districts(Id), TargetDistrictId INTEGER NOT NULL REFERENCES Districts(Id),
                EstimatedTravelMinutes REAL NOT NULL, UNIQUE (OptimizationRunId, CrewId));
            """, tx);

        using var districts = db.Command("SELECT EXISTS(SELECT 1 FROM Districts)", tx);
        if ((long)districts.ExecuteScalar()! == 0)
            Seed(db, tx, clock.GetUtcNow().UtcDateTime);
        tx.Commit();
    }

    private static void Seed(Microsoft.Data.Sqlite.SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction tx, DateTime now)
    {
        db.Execute("""
            INSERT INTO Districts VALUES (1,'Центральный'),(2,'Северный'),(3,'Южный'),(4,'Западный');
            INSERT INTO AmbulanceCrews VALUES
                (1,'Б-101','Available',1),(2,'Б-102','Busy',1),(3,'Б-201','Available',2),
                (4,'Б-202','Offline',2),(5,'Б-301','Available',3),(6,'Б-302','Available',3),(7,'Б-401','Available',4);
            INSERT INTO DistrictTravelTimes VALUES
                (1,1,0),(1,2,12),(1,3,14),(1,4,9),
                (2,1,12),(2,2,0),(2,3,24),(2,4,15),
                (3,1,14),(3,2,24),(3,3,0),(3,4,17),
                (4,1,9),(4,2,15),(4,3,17),(4,4,0);
            """, tx);

        var random = new Random(42);
        var end = Sql.Hour(now);
        using var history = db.Command("""
            INSERT INTO Calls (CallType, Priority, DistrictId, CreatedAtUtc, Status, AssignedCrewId)
            VALUES ('Учебный вызов', $priority, $district, $time, 'Completed', $crew)
            """, tx, ("$priority", 1), ("$district", 1), ("$time", ""), ("$crew", 1));
        using var assignment = db.Command("""
            INSERT INTO CallAssignments (CallId, CrewId, AssignedAtUtc, CompletedAtUtc)
            VALUES (last_insert_rowid(), $crew, $time, $completed)
            """, tx, ("$crew", 1), ("$time", ""), ("$completed", ""));
        int[] crews = [1, 3, 5, 7];
        for (var hour = end.AddDays(-45); hour < end; hour = hour.AddHours(1))
        {
            var day = hour.Hour is >= 8 and < 22;
            var weekend = hour.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            for (var district = 1; district <= 4; district++)
            {
                var count = Math.Max(0, (day ? 4 - district : 0) + (weekend ? 1 : 0) + random.Next(-1, 2));
                for (var index = 0; index < count; index++)
                {
                    var time = hour.AddMinutes(index * 10);
                    history.Parameters["$priority"].Value = random.Next(1, 4);
                    history.Parameters["$district"].Value = district;
                    history.Parameters["$time"].Value = Sql.Timestamp(time);
                    history.Parameters["$crew"].Value = crews[district - 1];
                    history.ExecuteNonQuery();
                    assignment.Parameters["$crew"].Value = crews[district - 1];
                    assignment.Parameters["$time"].Value = Sql.Timestamp(time);
                    assignment.Parameters["$completed"].Value = Sql.Timestamp(time.AddMinutes(8));
                    assignment.ExecuteNonQuery();
                }
            }
        }

        db.Execute("""
            INSERT INTO Calls (CallType, Priority, DistrictId, CreatedAtUtc, Status, AssignedCrewId)
            VALUES ('Учебный выезд', 2, 1, $time, 'Assigned', 2);
            INSERT INTO CallAssignments (CallId, CrewId, AssignedAtUtc) VALUES (last_insert_rowid(), 2, $time);
            INSERT INTO Calls (CallType, Priority, DistrictId, CreatedAtUtc, Status)
            VALUES ('Учебный запрос', 3, 2, $time, 'New'), ('Учебный выезд', 1, 4, $time, 'New');
            """, tx, ("$time", Sql.Timestamp(now)));
    }
}
