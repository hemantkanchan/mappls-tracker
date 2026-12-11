using System.Net.WebSockets;
using System.Text.Json;
using TrackerServer;

// Self-test runs without starting the web server:
//   dotnet run -- --selftest
if (args.Contains("--selftest"))
{
    return SelfTest.Run();
}

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseUrls(builder.Configuration["ListenUrl"] ?? "http://0.0.0.0:5080");
builder.Services.AddSingleton<Db>();
builder.Services.AddSingleton<LiveHub>();

var app = builder.Build();

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

app.UseWebSockets();
app.UseDefaultFiles();
app.UseStaticFiles();

var db = app.Services.GetRequiredService<Db>();
var hub = app.Services.GetRequiredService<LiveHub>();
db.Init();

var gapThresholdMs = int.Parse(app.Configuration["GapThresholdMs"] ?? "180000");
var staleAfterMs = int.Parse(app.Configuration["StaleAfterMs"] ?? "300000");

// ---------------------------------------------------------------- helpers

bool IsPlausible(FixIn fix)
{
    if (double.IsNaN(fix.Lat) || double.IsNaN(fix.Lon)) return false;
    if (fix.Lat < -90 || fix.Lat > 90) return false;
    if (fix.Lon < -180 || fix.Lon > 180) return false;
    if (fix.Lat == 0 && fix.Lon == 0) return false;      // classic "no GPS fix yet" placeholder
    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    if (fix.Ts > now + 24 * 3600 * 1000) return false;   // clock far in the future
    if (fix.Ts < now - 90L * 24 * 3600 * 1000) return false;
    return true;
}

void CheckGeofences(string deviceId, FixIn fix)
{
    foreach (var fence in db.GetGeofences())
    {
        var polygon = Geo.ParsePolygon(fence.Polygon);
        if (polygon.Count < 3) continue;

        var inside = Geo.PointInPolygon(fix.Lat, fix.Lon, polygon);
        var previous = db.GetGeofenceState(deviceId, fence.Id);

        if (previous is null)
        {
            db.SetGeofenceState(deviceId, fence.Id, inside);
            continue;
        }

        if (previous.Value == inside) continue;

        db.SetGeofenceState(deviceId, fence.Id, inside);
        var name = db.DeviceName(deviceId) ?? deviceId;
        var type = inside ? "geofence_enter" : "geofence_exit";
        var message = $"{name} {(inside ? "entered" : "left")} {fence.Name}";
        db.AddEvent(deviceId, type, message);

        _ = Broadcast(new
        {
            type,
            deviceId,
            message,
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }
}

async Task Broadcast(object payload)
{
    try
    {
        await hub.BroadcastAsync(JsonSerializer.Serialize(payload, json));
    }
    catch
    {
        // A live socket problem must never fail an ingest request.
    }
}

// ---------------------------------------------------------------- devices

app.MapGet("/api/health", () => Results.Json(new
{
    ok = true,
    time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    sockets = hub.Count
}));

// Enrolment: the app calls this once and keeps the returned token.
app.MapPost("/api/devices", (EnrollRequest request) =>
{
    var name = string.IsNullOrWhiteSpace(request.Name) ? "Unnamed device" : request.Name!.Trim();
    var created = db.CreateDevice(request.DeviceId, name);
    if (created is null) return Results.BadRequest(new { error = "could not create device" });

    return Results.Json(new
    {
        deviceId = created.Value.DeviceId,
        token = created.Value.Token,
        name
    });
});

app.MapGet("/api/devices", () =>
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    var devices = db.GetDevices().Select(d => new
    {
        deviceId = d.DeviceId,
        name = d.Name,
        ts = d.LastTs,
        lat = d.Lat,
        lon = d.Lon,
        speed = d.Speed,
        src = d.Src,
        ageSec = d.LastTs == 0 ? (long?)null : (now - d.LastTs) / 1000,
        stale = d.LastTs == 0 || now - d.LastTs > staleAfterMs
    });
    return Results.Json(new { staleAfterMs, devices });
});

// ---------------------------------------------------------------- ingest

app.MapPost("/api/fixes", async (HttpContext ctx) =>
{
    var deviceId = ctx.Request.Headers["X-Device-Id"].ToString();
    var token = ctx.Request.Headers["X-Device-Token"].ToString();
    if (!db.ValidateDevice(deviceId, token)) return Results.Unauthorized();

    FixBatch? batch;
    try
    {
        batch = await JsonSerializer.DeserializeAsync<FixBatch>(ctx.Request.Body, json);
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "malformed json" });
    }

    if (batch?.Fixes is null || batch.Fixes.Count == 0)
        return Results.BadRequest(new { error = "no fixes in batch" });
    if (batch.Fixes.Count > 2000)
        return Results.BadRequest(new { error = "batch larger than 2000" });

    int accepted = 0, duplicates = 0;
    FixIn? latest = null;

    foreach (var fix in batch.Fixes.OrderBy(f => f.Ts))
    {
        if (!IsPlausible(fix)) continue;

        if (!db.InsertFix(deviceId, fix, "http"))
        {
            // Already have this exact (device, timestamp) — a buffer re-flush, not an error.
            duplicates++;
            continue;
        }

        accepted++;
        db.UpdateDeviceLive(deviceId, fix, "http");
        CheckGeofences(deviceId, fix);
        if (latest is null || fix.Ts > latest.Ts) latest = fix;
    }

    if (latest is not null)
    {
        await Broadcast(new
        {
            type = "fix",
            deviceId,
            ts = latest.Ts,
            lat = latest.Lat,
            lon = latest.Lon,
            speed = latest.Speed,
            src = "http"
        });
    }

    return Results.Json(new { accepted, duplicates });
});

// ---------------------------------------------------------------- trail

app.MapGet("/api/devices/{id}/trail", (string id, int? minutes) =>
{
    var window = Math.Clamp(minutes ?? 180, 1, 60 * 24 * 7);
    var from = DateTimeOffset.UtcNow.AddMinutes(-window).ToUnixTimeMilliseconds();
    var rows = db.GetTrail(id, from);
    var segments = Geo.Segment(rows, gapThresholdMs);

    var payload = new List<object>();
    for (int i = 0; i < segments.Count; i++)
    {
        payload.Add(new
        {
            precededByGap = i > 0,
            points = segments[i].Select(p => new { ts = p.Ts, lat = p.Lat, lon = p.Lon, speed = p.Speed })
        });
    }

    return Results.Json(new { deviceId = id, windowMinutes = window, gapThresholdMs, segments = payload });
});

// ---------------------------------------------------------------- geofences

app.MapGet("/api/geofences", () => Results.Json(db.GetGeofences()
    .Select(g => new { id = g.Id, name = g.Name, polygon = Geo.ParsePolygon(g.Polygon) })));

app.MapPost("/api/geofences", (GeofenceRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.Name))
        return Results.BadRequest(new { error = "name is required" });
    if (request.Polygon is null || request.Polygon.Count < 3)
        return Results.BadRequest(new { error = "polygon needs at least 3 [lat,lon] vertices" });

    var vertices = request.Polygon
        .Where(v => v.Count >= 2)
        .Select(v => (Lat: v[0], Lon: v[1]))
        .ToList();

    if (vertices.Count < 3)
        return Results.BadRequest(new { error = "polygon needs at least 3 valid vertices" });

    var id = db.CreateGeofence(request.Name.Trim(), Geo.SerialisePolygon(vertices));
    return Results.Json(new { id, name = request.Name.Trim(), vertices = vertices.Count });
});

app.MapGet("/api/events", (int? limit) =>
    Results.Json(db.GetEvents(Math.Clamp(limit ?? 50, 1, 500))));

// ---------------------------------------------------------------- SMS fallback

// Point your gateway (MSG91 / Kaleyra / Exotel) at this URL. It posts form fields:
//   from, body, received_at
app.MapPost("/api/sms/inbound", async (HttpContext ctx) =>
{
    var form = await ctx.Request.ReadFormAsync();
    var body = form["body"].ToString();
    var sender = form["from"].ToString();

    var parsed = Sms.Parse(body);
    if (parsed is null)
    {
        // Always answer 200 so the gateway does not retry a message we can never parse.
        return Results.Json(new { accepted = false, reason = "unparsed" });
    }

    var (deviceId, fix) = parsed.Value;
    if (db.DeviceName(deviceId) is null)
        return Results.Json(new { accepted = false, reason = "unknown device" });

    var isNew = db.InsertFix(deviceId, fix, "sms");
    db.UpdateDeviceLive(deviceId, fix, "sms");
    CheckGeofences(deviceId, fix);

    await Broadcast(new
    {
        type = "fix",
        deviceId,
        ts = fix.Ts,
        lat = fix.Lat,
        lon = fix.Lon,
        speed = fix.Speed,
        src = "sms"
    });

    return Results.Json(new { accepted = isNew, duplicate = !isNew, deviceId, sender });
});

// ---------------------------------------------------------------- APK updater

app.MapGet("/api/app/latest", () => Results.Json(new
{
    versionCode = 1,
    versionName = "1.0.0",
    url = "https://your-server.example.in/app/tracker-1.0.0.apk",
    notes = "First release",
    mandatory = false
}));

// ---------------------------------------------------------------- live socket

app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    hub.Add(socket);

    var buffer = new byte[1024];
    try
    {
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close) break;
        }
    }
    catch
    {
        // Dropped dashboard connection.
    }
    finally
    {
        hub.Remove(socket);
    }
});

// ---------------------------------------------------------------- mappls config

app.MapGet("/api/map/config", () => Results.Json(new
{
    enabled = bool.TryParse(app.Configuration["Mappls:Enabled"], out var enabled) && enabled,
    apiKey = app.Configuration["Mappls:ApiKey"] ?? "",
    scriptUrl = app.Configuration["Mappls:ScriptUrl"] ?? ""
}));

app.Run();
return 0;
