using System.Text.Json;

namespace TrackerServer;

public static class Geo
{
    private const double EarthRadiusM = 6371000.0;

    /// <summary>Great-circle distance in metres.</summary>
    public static double Haversine(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = ToRad(lat2 - lat1);
        double dLon = ToRad(lon2 - lon1);
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusM * Math.Asin(Math.Min(1.0, Math.Sqrt(a)));
    }

    private static double ToRad(double deg) => deg * Math.PI / 180.0;

    /// <summary>
    /// Ray casting. Polygon is a list of (lat, lon) vertices; the ring is closed
    /// automatically. Returns true when the point is inside.
    /// </summary>
    public static bool PointInPolygon(double lat, double lon, IReadOnlyList<(double Lat, double Lon)> poly)
    {
        if (poly.Count < 3) return false;

        bool inside = false;
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double yi = poly[i].Lat, xi = poly[i].Lon;
            double yj = poly[j].Lat, xj = poly[j].Lon;

            bool crosses = (yi > lat) != (yj > lat) &&
                           lon < (xj - xi) * (lat - yi) / (yj - yi) + xi;
            if (crosses) inside = !inside;
        }
        return inside;
    }

    /// <summary>Parses [[lat,lon],[lat,lon],...] stored in the geofences table.</summary>
    public static List<(double Lat, double Lon)> ParsePolygon(string json)
    {
        var result = new List<(double, double)>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;

        foreach (var vertex in doc.RootElement.EnumerateArray())
        {
            if (vertex.ValueKind != JsonValueKind.Array) continue;
            if (vertex.GetArrayLength() < 2) continue;
            result.Add((vertex[0].GetDouble(), vertex[1].GetDouble()));
        }
        return result;
    }

    /// <summary>Serialises back to the same [[lat,lon],...] shape.</summary>
    public static string SerialisePolygon(IEnumerable<(double Lat, double Lon)> poly)
    {
        var rows = poly.Select(p => new[] { p.Lat, p.Lon });
        return JsonSerializer.Serialize(rows);
    }

    /// <summary>
    /// Splits a time-ordered trail into runs of points, marking a gap wherever the
    /// interval between two consecutive fixes exceeds the threshold.
    /// </summary>
    public static List<List<FixRow>> Segment(IReadOnlyList<FixRow> ordered, long gapThresholdMs)
    {
        var segments = new List<List<FixRow>>();
        if (ordered.Count == 0) return segments;

        var current = new List<FixRow> { ordered[0] };
        for (int i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Ts - ordered[i - 1].Ts > gapThresholdMs)
            {
                segments.Add(current);
                current = new List<FixRow>();
            }
            current.Add(ordered[i]);
        }
        segments.Add(current);
        return segments;
    }
}
