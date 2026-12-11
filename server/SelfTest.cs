using TrackerServer;

namespace TrackerServer;

/// <summary>
/// Runs without a web server: `dotnet run -- --selftest`.
/// Proves the four pieces of logic that are easy to get wrong and expensive to get wrong
/// in the field: distance, geofence containment, gap segmentation and ingest idempotency.
/// </summary>
public static class SelfTest
{
    private static int _failures;

    public static int Run()
    {
        Console.WriteLine("TrackerServer self-test");
        Console.WriteLine("-----------------------");

        DistanceOneDegreeOfLatitude();
        DistanceBengaluruToChennai();
        GeofenceInsideAndOutside();
        GeofenceEdgeCaseEmptyPolygon();
        GapSplitsIntoSegments();
        NoGapKeepsOneSegment();
        SmsParsesGoodPayload();
        SmsRejectsGarbage();
        IngestIsIdempotent();

        Console.WriteLine("-----------------------");
        if (_failures == 0)
        {
            Console.WriteLine("ALL PASSED");
            return 0;
        }
        Console.WriteLine($"{_failures} FAILED");
        return 1;
    }

    private static void Check(string name, bool ok, string detail)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  ({detail})");
        if (!ok) _failures++;
    }

    private static void DistanceOneDegreeOfLatitude()
    {
        var d = Geo.Haversine(12.0, 77.0, 13.0, 77.0);
        Check("1 degree of latitude ~ 111.2 km", Math.Abs(d - 111195) < 500, $"{d:F0} m");
    }

    private static void DistanceBengaluruToChennai()
    {
        // MG Road to Marina Beach, roughly 290 km in a straight line.
        var d = Geo.Haversine(12.9756, 77.6068, 13.0500, 80.2824);
        Check("Bengaluru to Chennai ~ 290 km", d > 270_000 && d < 310_000, $"{d / 1000:F0} km");
    }

    private static void GeofenceInsideAndOutside()
    {
        var campus = new List<(double, double)>
        {
            (12.870, 74.840), (12.870, 74.860), (12.885, 74.860), (12.885, 74.840)
        };
        Check("point inside polygon", Geo.PointInPolygon(12.877, 74.850, campus), "12.877,74.850");
        Check("point outside polygon", !Geo.PointInPolygon(12.900, 74.850, campus), "12.900,74.850");
        Check("point outside on longitude", !Geo.PointInPolygon(12.877, 74.900, campus), "12.877,74.900");
    }

    private static void GeofenceEdgeCaseEmptyPolygon()
    {
        Check("degenerate polygon returns false", !Geo.PointInPolygon(12.8, 74.8, new List<(double, double)>()), "0 vertices");
    }

    private static void GapSplitsIntoSegments()
    {
        long t0 = 1_700_000_000_000;
        var rows = new List<FixRow>
        {
            new(t0, 12.90, 74.85, 10),
            new(t0 + 30_000, 12.91, 74.85, 10),
            new(t0 + 60_000, 12.92, 74.85, 10),
            // phone was offline for 40 minutes
            new(t0 + 60_000 + 2_400_000, 12.95, 74.85, 10),
            new(t0 + 60_000 + 2_430_000, 12.96, 74.85, 10)
        };
        var segments = Geo.Segment(rows, 180_000);
        Check("40 min outage splits the trail in two", segments.Count == 2,
            $"{segments.Count} segments, sizes {string.Join("/", segments.Select(s => s.Count))}");
    }

    private static void NoGapKeepsOneSegment()
    {
        long t0 = 1_700_000_000_000;
        var rows = new List<FixRow>
        {
            new(t0, 12.90, 74.85, 10),
            new(t0 + 30_000, 12.91, 74.85, 10),
            new(t0 + 60_000, 12.92, 74.85, 10)
        };
        var segments = Geo.Segment(rows, 180_000);
        Check("continuous trail stays one segment", segments.Count == 1, $"{segments.Count} segments");
    }

    private static void SmsParsesGoodPayload()
    {
        var parsed = Sms.Parse("V1|abc123|1700000000|12.9716|77.5946|42|180");
        bool ok = parsed is not null
                  && parsed.Value.DeviceId == "abc123"
                  && Math.Abs(parsed.Value.Fix.Lat - 12.9716) < 1e-9
                  && parsed.Value.Fix.Ts == 1_700_000_000_000
                  && parsed.Value.Fix.Speed == 42;
        Check("SMS payload parses", ok, parsed?.Fix.Lat.ToString() ?? "null");
    }

    private static void SmsRejectsGarbage()
    {
        Check("rejects wrong prefix", Sms.Parse("X1|abc|1700000000|12.9|77.5") is null, "X1|...");
        Check("rejects too few fields", Sms.Parse("V1|abc|1700000000") is null, "3 fields");
        Check("rejects impossible latitude", Sms.Parse("V1|abc|1700000000|91.0|77.5") is null, "lat 91");
        Check("rejects empty body", Sms.Parse("") is null, "empty");
    }

    private static void IngestIsIdempotent()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"selftest-{Guid.NewGuid():N}.db");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["DbPath"] = path })
                .Build();
            var db = new Db(config);
            db.Init();

            var created = db.CreateDevice("dev-1", "Test Van");
            if (created is null) { Check("device created", false, "null"); return; }
            Check("device created", db.ValidateDevice("dev-1", created.Value.Token), "token validates");
            Check("wrong token rejected", !db.ValidateDevice("dev-1", "not-the-token"), "bad token");

            var fix = new FixIn(1_700_000_000_000, 12.97, 77.59, 30, 90, 8);
            Check("first insert is new", db.InsertFix("dev-1", fix, "http"), "accepted");
            Check("replayed insert is a duplicate", !db.InsertFix("dev-1", fix, "http"), "ignored");

            // Same timestamp arriving by SMS after the HTTP copy must not duplicate either.
            Check("SMS copy of same point is a duplicate", !db.InsertFix("dev-1", fix, "sms"), "ignored");

            var trail = db.GetTrail("dev-1", 0);
            Check("trail holds exactly one point", trail.Count == 1, $"{trail.Count} rows");

            db.CreateGeofence("Campus", Geo.SerialisePolygon(new List<(double, double)>
            {
                (12.870, 74.840), (12.870, 74.860), (12.885, 74.860), (12.885, 74.840)
            }));
            var fences = db.GetGeofences();
            Check("geofence round-trips through JSON", fences.Count == 1 && Geo.ParsePolygon(fences[0].Polygon).Count == 4,
                $"{fences.Count} fence, {Geo.ParsePolygon(fences[0].Polygon).Count} vertices");
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* temp file, best effort */ }
        }
    }
}
