using Microsoft.Data.Sqlite;

namespace TrackerServer;

/// <summary>
/// Thin data layer over SQLite. Every write that matters is idempotent:
/// the primary key on fixes(device_id, ts) means a re-sent batch is harmless,
/// which is exactly what happens when a phone flushes its offline buffer.
/// </summary>
public class Db
{
    private readonly string _connectionString;
    public string Path { get; }

    public Db(IConfiguration config)
    {
        Path = config["DbPath"] ?? "tracker.db";
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public void Init()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;

            CREATE TABLE IF NOT EXISTS devices (
                device_id  TEXT PRIMARY KEY,
                name       TEXT NOT NULL,
                token      TEXT NOT NULL,
                created_ts INTEGER NOT NULL,
                last_ts    INTEGER NOT NULL DEFAULT 0,
                last_lat   REAL,
                last_lon   REAL,
                last_speed REAL,
                last_src   TEXT
            );

            CREATE TABLE IF NOT EXISTS fixes (
                device_id TEXT NOT NULL,
                ts        INTEGER NOT NULL,
                lat       REAL NOT NULL,
                lon       REAL NOT NULL,
                speed     REAL,
                bearing   REAL,
                acc       REAL,
                src       TEXT NOT NULL,
                PRIMARY KEY (device_id, ts)
            );

            CREATE INDEX IF NOT EXISTS ix_fixes_device_ts ON fixes (device_id, ts);

            CREATE TABLE IF NOT EXISTS geofences (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                name    TEXT NOT NULL,
                polygon TEXT NOT NULL,
                active  INTEGER NOT NULL DEFAULT 1
            );

            CREATE TABLE IF NOT EXISTS geofence_state (
                device_id   TEXT NOT NULL,
                geofence_id INTEGER NOT NULL,
                inside      INTEGER NOT NULL,
                updated_ts  INTEGER NOT NULL,
                PRIMARY KEY (device_id, geofence_id)
            );

            CREATE TABLE IF NOT EXISTS events (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                ts        INTEGER NOT NULL,
                device_id TEXT NOT NULL,
                type      TEXT NOT NULL,
                message   TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    // ---------- devices ----------

    public (string DeviceId, string Token)? CreateDevice(string? deviceId, string name)
    {
        var id = string.IsNullOrWhiteSpace(deviceId) ? Guid.NewGuid().ToString("N") : deviceId.Trim();
        var token = Guid.NewGuid().ToString("N");
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO devices (device_id, name, token, created_ts, last_ts)
            VALUES ($id, $name, $token, $now, 0)
            ON CONFLICT(device_id) DO UPDATE SET name = excluded.name, token = excluded.token
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$token", token);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.ExecuteNonQuery();
        return (id, token);
    }

    /// <summary>True when the device exists and the token matches.</summary>
    public bool ValidateDevice(string? deviceId, string? token)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(token)) return false;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT token FROM devices WHERE device_id = $id";
        cmd.Parameters.AddWithValue("$id", deviceId);
        var found = cmd.ExecuteScalar() as string;
        return found is not null && found == token;
    }

    public string? DeviceName(string deviceId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM devices WHERE device_id = $id";
        cmd.Parameters.AddWithValue("$id", deviceId);
        return cmd.ExecuteScalar() as string;
    }

    public List<DeviceRow> GetDevices()
    {
        var list = new List<DeviceRow>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT device_id, name, last_ts, last_lat, last_lon, last_speed, last_src
            FROM devices ORDER BY name
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new DeviceRow(
                r.GetString(0),
                r.GetString(1),
                r.GetInt64(2),
                r.IsDBNull(3) ? null : r.GetDouble(3),
                r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetDouble(5),
                r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return list;
    }

    // ---------- fixes ----------

    /// <summary>Returns true when the row was new, false when it was a duplicate.</summary>
    public bool InsertFix(string deviceId, FixIn f, string src)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO fixes (device_id, ts, lat, lon, speed, bearing, acc, src)
            VALUES ($id, $ts, $lat, $lon, $speed, $bearing, $acc, $src)
            ON CONFLICT(device_id, ts) DO NOTHING
            """;
        cmd.Parameters.AddWithValue("$id", deviceId);
        cmd.Parameters.AddWithValue("$ts", f.Ts);
        cmd.Parameters.AddWithValue("$lat", f.Lat);
        cmd.Parameters.AddWithValue("$lon", f.Lon);
        cmd.Parameters.AddWithValue("$speed", (object?)f.Speed ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bearing", (object?)f.Bearing ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$acc", (object?)f.Acc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$src", src);
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>Live marker only moves forward in time, so an old replayed fix cannot pull it backwards.</summary>
    public void UpdateDeviceLive(string deviceId, FixIn f, string src)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE devices
            SET last_ts = $ts, last_lat = $lat, last_lon = $lon, last_speed = $speed, last_src = $src
            WHERE device_id = $id AND last_ts <= $ts
            """;
        cmd.Parameters.AddWithValue("$id", deviceId);
        cmd.Parameters.AddWithValue("$ts", f.Ts);
        cmd.Parameters.AddWithValue("$lat", f.Lat);
        cmd.Parameters.AddWithValue("$lon", f.Lon);
        cmd.Parameters.AddWithValue("$speed", (object?)f.Speed ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$src", src);
        cmd.ExecuteNonQuery();
    }

    public List<FixRow> GetTrail(string deviceId, long fromTs)
    {
        var list = new List<FixRow>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ts, lat, lon, speed FROM fixes
            WHERE device_id = $id AND ts >= $from
            ORDER BY ts ASC
            """;
        cmd.Parameters.AddWithValue("$id", deviceId);
        cmd.Parameters.AddWithValue("$from", fromTs);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new FixRow(
                r.GetInt64(0),
                r.GetDouble(1),
                r.GetDouble(2),
                r.IsDBNull(3) ? null : r.GetDouble(3)));
        }
        return list;
    }

    // ---------- geofences ----------

    public long CreateGeofence(string name, string polygonJson)
    {
        using var conn = Open();
        using (var insert = conn.CreateCommand())
        {
            insert.CommandText = "INSERT INTO geofences (name, polygon) VALUES ($name, $poly)";
            insert.Parameters.AddWithValue("$name", name);
            insert.Parameters.AddWithValue("$poly", polygonJson);
            insert.ExecuteNonQuery();
        }
        using var idCmd = conn.CreateCommand();
        idCmd.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt64(idCmd.ExecuteScalar() ?? 0L);
    }

    public List<(long Id, string Name, string Polygon)> GetGeofences()
    {
        var list = new List<(long, string, string)>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, polygon FROM geofences WHERE active = 1";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    /// <summary>Returns the previous inside/outside state, or null when this is the first evaluation.</summary>
    public bool? GetGeofenceState(string deviceId, long geofenceId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT inside FROM geofence_state WHERE device_id = $d AND geofence_id = $g";
        cmd.Parameters.AddWithValue("$d", deviceId);
        cmd.Parameters.AddWithValue("$g", geofenceId);
        var v = cmd.ExecuteScalar();
        return v is null ? null : Convert.ToInt64(v) == 1;
    }

    public void SetGeofenceState(string deviceId, long geofenceId, bool inside)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO geofence_state (device_id, geofence_id, inside, updated_ts)
            VALUES ($d, $g, $i, $now)
            ON CONFLICT(device_id, geofence_id) DO UPDATE SET inside = excluded.inside, updated_ts = excluded.updated_ts
            """;
        cmd.Parameters.AddWithValue("$d", deviceId);
        cmd.Parameters.AddWithValue("$g", geofenceId);
        cmd.Parameters.AddWithValue("$i", inside ? 1 : 0);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.ExecuteNonQuery();
    }

    // ---------- events ----------

    public void AddEvent(string deviceId, string type, string message)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO events (ts, device_id, type, message) VALUES ($ts, $d, $t, $m)";
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$d", deviceId);
        cmd.Parameters.AddWithValue("$t", type);
        cmd.Parameters.AddWithValue("$m", message);
        cmd.ExecuteNonQuery();
    }

    public List<object> GetEvents(int limit)
    {
        var list = new List<object>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ts, device_id, type, message FROM events ORDER BY id DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new { ts = r.GetInt64(0), deviceId = r.GetString(1), type = r.GetString(2), message = r.GetString(3) });
        }
        return list;
    }
}
