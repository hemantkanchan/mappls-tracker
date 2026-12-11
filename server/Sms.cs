using System.Globalization;

namespace TrackerServer;

/// <summary>
/// Parses the compact payload the phone sends by SMS when it has signal but no data:
///   V1|deviceId|unixSeconds|lat|lon|speed|bearing
/// Kept under 160 characters so it fits in a single GSM message.
/// </summary>
public static class Sms
{
    public static (string DeviceId, FixIn Fix)? Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        var parts = body.Trim().Split('|');
        if (parts.Length < 5) return null;
        if (!parts[0].Equals("V1", StringComparison.OrdinalIgnoreCase)) return null;

        var deviceId = parts[1];
        if (string.IsNullOrWhiteSpace(deviceId)) return null;

        if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            return null;
        if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat))
            return null;
        if (!double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            return null;

        double? speed = null;
        if (parts.Length > 5 && double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            speed = s;

        double? bearing = null;
        if (parts.Length > 6 && double.TryParse(parts[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
            bearing = b;

        if (lat < -90 || lat > 90 || lon < -180 || lon > 180) return null;

        return (deviceId, new FixIn(seconds * 1000, lat, lon, speed, bearing, null));
    }
}
