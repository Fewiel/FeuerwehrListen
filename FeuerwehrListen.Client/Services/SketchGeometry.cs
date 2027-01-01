using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Rechnet fuer die Lagedarstellung: Treffer beim Antippen, Laenge und Flaeche.</summary>
public static class SketchGeometry
{
    /// <summary>So nah (in Pixeln) muss man Linie oder Rand treffen.</summary>
    private const int Reach = 18;
    /// <summary>Halbe Breite eines Zeichens in Metern, passend zu command-map.js.</summary>
    private const double HalfSign = 4;
    /// <summary>So nah (in Pixeln) muss man ein Zeichen treffen, auch wenn es kleiner gezeichnet ist.</summary>
    private const int SignReach = 22;

    public static MapPoint At(CommandAidMap map, SketchSymbol symbol) => MapGeometry.At(map, symbol.Lat, symbol.Lon);

    public static List<MapPoint> Points(CommandAidMap map, SketchShape shape) => shape.Points.Select(p => MapGeometry.At(map, p[0], p[1])).ToList();

    /// <summary>Zeichen oder Zeichnung unter dem Finger; was obenauf liegt, zuerst.</summary>
    public static object? Hit(CommandAidMap map, SituationSketch sketch, MapPoint tap, double metersPerPixel)
    {
        // Zeichen stehen Haus an Haus: Das naechste gilt, bei gleichem Abstand das obere.
        var symbol = sketch.Symbols.AsEnumerable().Reverse().MinBy(s => At(map, s).DistanceTo(tap));
        if (symbol != null && At(map, symbol).DistanceTo(tap) <= Math.Max(HalfSign, SignReach * metersPerPixel)) return symbol;
        var reach = Reach * metersPerPixel;
        // Erst Linien und Raender, Abschnitte zuletzt: sonst verdeckt eine grosse Flaeche alles, was in ihr liegt.
        return sketch.Shapes.LastOrDefault(s => EdgeDistance(Points(map, s), s, tap) <= reach)
            ?? sketch.Shapes.LastOrDefault(s => s.Kind != SketchShape.Section && Inside(Points(map, s), s, tap))
            ?? sketch.Shapes.LastOrDefault(s => Inside(Points(map, s), s, tap));
    }

    private static double EdgeDistance(List<MapPoint> points, SketchShape shape, MapPoint tap)
    {
        if (shape.Kind == SketchShape.Circle) return Math.Abs(points[0].DistanceTo(tap) - shape.Radius);
        return Segments(points, shape.IsPolygon).Min(s => Distance(s.From, s.To, tap));
    }

    private static bool Inside(List<MapPoint> points, SketchShape shape, MapPoint tap)
    {
        if (shape.Kind == SketchShape.Circle) return points[0].DistanceTo(tap) <= shape.Radius;
        if (!shape.IsPolygon) return false;
        return MapGeometry.Inside(points, tap);
    }

    private static IEnumerable<(MapPoint From, MapPoint To)> Segments(List<MapPoint> points, bool closed) =>
        points.Take(closed ? points.Count : points.Count - 1).Select((p, i) => (p, points[(i + 1) % points.Count]));

    private static double Distance(MapPoint from, MapPoint to, MapPoint p)
    {
        var length = from.DistanceTo(to);
        if (length == 0) return from.DistanceTo(p);
        var part = Math.Clamp(((p.X - from.X) * (to.X - from.X) + (p.Y - from.Y) * (to.Y - from.Y)) / (length * length), 0, 1);
        return p.DistanceTo(new MapPoint(from.X + part * (to.X - from.X), from.Y + part * (to.Y - from.Y)));
    }

    /// <summary>Laenge einer Linie, Umfang und Inhalt einer Flaeche, Radius und Inhalt eines Kreises.</summary>
    public static string Measure(CommandAidMap map, SketchShape shape)
    {
        var points = Points(map, shape);
        if (shape.Kind == SketchShape.Circle) return $"Radius {Length(shape.Radius)}, Fläche {Area(Math.PI * shape.Radius * shape.Radius)}";
        var length = Segments(points, shape.IsPolygon).Sum(s => s.From.DistanceTo(s.To));
        if (shape.Kind == SketchShape.Line) return $"Länge {Length(length)}";
        var area = Math.Abs(Segments(points, true).Sum(s => s.From.X * s.To.Y - s.To.X * s.From.Y)) / 2;
        return $"Umfang {Length(length)}, Fläche {Area(area)}";
    }

    private static string Length(double meters) => meters < 1000 ? $"{meters:0} m" : $"{Comma(meters / 1000)} km";

    private static string Area(double squareMeters) => squareMeters < 10000 ? $"{squareMeters:0} m²" : $"{Comma(squareMeters / 10000)} ha";

    private static string Comma(double value) => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Mitte und Radius, in die alles hineinpasst; null bei leerer Lage.</summary>
    public static (MapPoint Center, int Radius)? Extent(CommandAidMap map, SituationSketch sketch)
    {
        var all = sketch.Symbols.Select(s => (At: At(map, s), R: 0))
            .Concat(sketch.Shapes.SelectMany(s => Points(map, s).Select(p => (At: p, R: s.Kind == SketchShape.Circle ? s.Radius : 0)))).ToList();
        if (all.Count == 0) return null;
        double left = all.Min(p => p.At.X - p.R), right = all.Max(p => p.At.X + p.R), top = all.Min(p => p.At.Y - p.R), bottom = all.Max(p => p.At.Y + p.R);
        return (new MapPoint((left + right) / 2, (top + bottom) / 2), (int)Math.Max(100, Math.Max(right - left, bottom - top) * 0.6));
    }
}
