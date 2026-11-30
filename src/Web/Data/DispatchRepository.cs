using Microsoft.Data.Sqlite;
using Web.Models;

namespace Web.Data;

public sealed class DispatchRepository(SqliteConnectionFactory factory, TimeProvider clock)
{
    public IReadOnlyList<District> Districts()
    {
        using var db = factory.Open();
        return db.Query("SELECT Id, Name FROM Districts ORDER BY Id", ReadDistrict);
    }

    public IReadOnlyList<Crew> Crews()
    {
        using var db = factory.Open();
        return db.Query("""
            SELECT c.Id, c.Code, c.Status, d.Id, d.Name
            FROM AmbulanceCrews c JOIN Districts d ON d.Id = c.CurrentDistrictId ORDER BY c.Code
            """, r => new Crew(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4)));
    }

    public IReadOnlyList<DispatchCall> Calls(string? status, bool activeOnly = false, int limit = -1, int offset = 0)
    {
        using var db = factory.Open();
        return db.Query("""
            SELECT c.Id, c.CallType, c.Priority, d.Name, c.CreatedAtUtc, c.Status, a.Code
            FROM Calls c JOIN Districts d ON d.Id = c.DistrictId
            LEFT JOIN AmbulanceCrews a ON a.Id = c.AssignedCrewId
            WHERE ($status IS NULL OR c.Status = $status) AND ($active = 0 OR c.Status <> 'Completed')
            ORDER BY (c.Status = 'Completed'), c.Priority DESC, c.CreatedAtUtc DESC, c.Id DESC
            LIMIT $limit OFFSET $offset
            """, r => new DispatchCall(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetString(3),
                Sql.ReadTime(r.GetString(4)), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)),
            null, ("$status", status), ("$active", activeOnly), ("$limit", limit), ("$offset", offset));
    }

    public bool Create(NewCall input)
    {
        using var db = factory.Open();
        return db.Execute("""
            INSERT INTO Calls (CallType, Priority, DistrictId, CreatedAtUtc, Status)
            SELECT $type, $priority, Id, $time, 'New' FROM Districts WHERE Id = $district
            """, null, ("$type", input.Type.Trim()), ("$priority", input.Priority),
            ("$district", input.DistrictId), ("$time", Now())) == 1;
    }

    public bool Assign(long callId, int crewId)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        if (db.Execute("UPDATE AmbulanceCrews SET Status = 'Busy' WHERE Id = $crew AND Status = 'Available'",
            tx, ("$crew", crewId)) != 1)
            return false;

        if (db.Execute("UPDATE Calls SET Status = 'Assigned', AssignedCrewId = $crew WHERE Id = $id AND Status = 'New'",
            tx, ("$id", callId), ("$crew", crewId)) != 1)
            return false;

        db.Execute("INSERT INTO CallAssignments (CallId, CrewId, AssignedAtUtc) VALUES ($id, $crew, $time)",
            tx, ("$id", callId), ("$crew", crewId), ("$time", Now()));
        tx.Commit();
        return true;
    }

    public bool Complete(long callId)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        var calls = db.Query("SELECT DistrictId, AssignedCrewId FROM Calls WHERE Id = $id AND Status = 'Assigned'",
            r => (District: r.GetInt32(0), Crew: r.GetInt32(1)), tx, ("$id", callId));
        if (calls.Count == 0)
            return false;

        var (district, crew) = calls[0];
        if (db.Execute("UPDATE CallAssignments SET CompletedAtUtc = $time WHERE CallId = $id AND CrewId = $crew AND CompletedAtUtc IS NULL",
            tx, ("$id", callId), ("$crew", crew), ("$time", Now())) != 1)
            return false;

        if (db.Execute("UPDATE AmbulanceCrews SET Status = 'Available', CurrentDistrictId = $district WHERE Id = $crew AND Status = 'Busy'",
            tx, ("$crew", crew), ("$district", district)) != 1)
            return false;

        db.Execute("UPDATE Calls SET Status = 'Completed' WHERE Id = $id", tx, ("$id", callId));
        tx.Commit();
        return true;
    }

    public bool EditCrew(int id, int district, string status)
    {
        using var db = factory.Open();
        return db.Execute("""
            UPDATE AmbulanceCrews SET Status = $status, CurrentDistrictId = $district
            WHERE Id = $id AND Status IN ('Available', 'Offline')
                AND EXISTS (SELECT 1 FROM Districts WHERE Id = $district)
            """, null, ("$id", id), ("$district", district), ("$status", status)) == 1;
    }

    public bool CreateCrew(string code, int district, string status)
    {
        using var db = factory.Open();
        return db.Execute("""
            INSERT INTO AmbulanceCrews (Code, Status, CurrentDistrictId)
            SELECT $code, $status, Id FROM Districts WHERE Id = $district
            ON CONFLICT (Code) DO NOTHING
            """, null, ("$code", code), ("$status", status), ("$district", district)) == 1;
    }

    internal static District ReadDistrict(SqliteDataReader r) => new(r.GetInt32(0), r.GetString(1));
    private string Now() => Sql.Timestamp(clock.GetUtcNow().UtcDateTime);
}
