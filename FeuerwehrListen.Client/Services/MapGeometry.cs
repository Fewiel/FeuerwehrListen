using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Lage in Metern vom Nullpunkt der Karte; X nach Osten, Y nach Sueden.</summary>
public readonly record struct MapPoint(double X, double Y)
{
    public double DistanceTo(MapPoint other) => Math.Sqrt((other.X - X) * (other.X - X) + (other.Y - Y) * (other.Y - Y));

    public string DirectionTo(MapPoint other) => MapGeometry.DirectionText((int)Math.Round(Math.Atan2(other.X - X, Y - other.Y) * 180 / Math.PI) + 360);
}

/// <summary>Moeglicher Raum in der Naehe eines Ortes, mit Nummer fuer Karte und Liste.</summary>
public sealed record NearbyArea(CommandAidPlace Area, MapPoint At, int Meters, string Direction, int Number);

public static class MapGeometry
{
    private static readonly string[] Directions = { "N", "NO", "O", "SO", "S", "SW", "W", "NW" };

    public static string DirectionText(int degrees) => Directions[(int)Math.Round(degrees % 360 / 45.0) % 8];

    /// <summary>Umrechnung wie in tools/karte/karte_bauen.py.</summary>
    public static MapPoint At(CommandAidMap map, double lat, double lon) => new((lon - map.Lon) * MetersPerLon(map), (map.Lat - lat) * MetersPerLat);

    public static MapPoint At(CommandAidMap map, CommandAidPlace place) => At(map, place.Lat, place.Lon);

    /// <summary>Umkehrung von <see cref="At(CommandAidMap, double, double)"/>, auf etwa 10 cm gerundet.</summary>
    public static (double Lat, double Lon) Position(CommandAidMap map, MapPoint point) =>
        (Math.Round(map.Lat - point.Y / MetersPerLat, 6), Math.Round(map.Lon + point.X / MetersPerLon(map), 6));

    private const double MetersPerLat = 111250;
    private static double MetersPerLon(CommandAidMap map) => 111320 * Math.Cos(map.Lat * Math.PI / 180);

    /// <summary>Liegt der Punkt im Vieleck? Die letzte Ecke wird mit der ersten verbunden.</summary>
    public static bool Inside(IReadOnlyList<MapPoint> corners, MapPoint point)
    {
        var inside = false;
        for (int i = 0, j = corners.Count - 1; i < corners.Count; j = i++)
        {
            var (from, to) = (corners[j], corners[i]);
            if (from.Y > point.Y != to.Y > point.Y && point.X < (to.X - from.X) * (point.Y - from.Y) / (to.Y - from.Y) + from.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Raeume im Umkreis um den Ort, der naechste zuerst. Der Ort selbst zaehlt nicht.</summary>
    public static List<NearbyArea> Nearby(CommandAidMap map, CommandAidPlace place, IEnumerable<CommandAidPlace> areas, int radius)
    {
        var center = At(map, place);
        return areas.Select(a => (Area: a, At: At(map, a)))
            .Select(a => (a.Area, a.At, Meters: center.DistanceTo(a.At)))
            .Where(a => a.Meters <= radius && a.Meters > 1 && a.Area.Name != place.Name)
            .OrderBy(a => a.Meters)
            .Select((a, i) => new NearbyArea(a.Area, a.At, (int)(a.Meters / 10) * 10, center.DirectionTo(a.At), i + 1))
            .ToList();
    }
}
