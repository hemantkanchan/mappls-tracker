namespace TrackerServer;

/// <summary>One position report coming up from the phone.</summary>
public record FixIn(long Ts, double Lat, double Lon, double? Speed, double? Bearing, double? Acc);

/// <summary>Body of POST /api/fixes — a batch, so one HTTP call carries many points.</summary>
public record FixBatch(List<FixIn>? Fixes);

public record EnrollRequest(string? DeviceId, string? Name);

public record GeofenceRequest(string? Name, List<List<double>>? Polygon);

public record FixRow(long Ts, double Lat, double Lon, double? Speed);

public record DeviceRow(
    string DeviceId,
    string Name,
    long LastTs,
    double? Lat,
    double? Lon,
    double? Speed,
    string? Src);
