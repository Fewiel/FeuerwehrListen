using System.IO.Compression;
using System.Text;

namespace FeuerwehrListen.Client.Services;

/// <summary>Liest gepackte Zahlen und Texte (Zickzack-Varint wie in der Kartendatei) aus Wegenetz und Hoehen. Die Datei darf mit gzip gepackt sein.</summary>
public sealed class TerrainReader
{
    private readonly byte[] _bytes;
    private int _at;

    /// <param name="magic">Kennung am Anfang der Datei, dahinter steht ein Nullbyte.</param>
    public TerrainReader(byte[] bytes, string magic)
    {
        _bytes = bytes is [0x1f, 0x8b, ..] ? Unzip(bytes) : bytes;
        _at = magic.Length + 1;
        if (_bytes.Length < _at || Encoding.ASCII.GetString(_bytes, 0, magic.Length) != magic) throw new FormatException($"Unbekannte Datei, erwartet {magic}");
    }

    /// <summary>Liest eine Datei; ist sie abgeschnitten oder beschaedigt, kommt immer eine <see cref="FormatException"/>.</summary>
    public static T Read<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidDataException or InvalidOperationException
            or KeyNotFoundException or System.Text.Json.JsonException)
        {
            throw new FormatException("Die Datei ist beschädigt.", ex);
        }
    }

    private static byte[] Unzip(byte[] bytes)
    {
        using var packed = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        packed.CopyTo(plain);
        return plain.ToArray();
    }

    public int Number()
    {
        var result = 0;
        var shift = 0;
        byte b;
        do
        {
            b = _bytes[_at++];
            result |= (b & 127) << shift;
            shift += 7;
        } while (b > 127);
        return (int)((uint)result >> 1) ^ -(result & 1);
    }

    public string Text()
    {
        var length = Number();
        var text = Encoding.UTF8.GetString(_bytes, _at, length);
        _at += length;
        return text;
    }
}

/// <summary>Gelaendehoehen als Raster in Metern vom Nullpunkt der Karte. Aufbau der Datei: FUEHRUNGSHILFEN.md.</summary>
public sealed class Elevation
{
    private readonly int _step, _left, _top, _columns, _rows;
    /// <summary>Dezimeter, 0 ausserhalb der Daten.</summary>
    private readonly short[] _heights;

    public Elevation(byte[] file)
    {
        var data = new TerrainReader(file, "HOEHE1");
        (_step, _left, _top, _columns, _rows) = (data.Number(), data.Number(), data.Number(), data.Number(), data.Number());
        _heights = new short[_columns * _rows];
        var value = 0;
        for (var i = 0; i < _heights.Length; i++) _heights[i] = (short)(value += data.Number());
    }

    /// <summary>Hoehe in Metern, zwischen den Rasterpunkten gemittelt; null ausserhalb der Daten.</summary>
    public double? At(MapPoint point)
    {
        var (column, row) = ((point.X - _left) / _step, (point.Y - _top) / _step);
        var (i, j) = ((int)Math.Floor(column), (int)Math.Floor(row));
        if (i < 0 || j < 0 || i + 1 >= _columns || j + 1 >= _rows) return null;
        var at = j * _columns + i;
        var (a, b, c, d) = (_heights[at], _heights[at + 1], _heights[at + _columns], _heights[at + _columns + 1]);
        if (a == 0 || b == 0 || c == 0 || d == 0) return null;
        var (right, down) = (column - i, row - j);
        return ((a * (1 - right) + b * right) * (1 - down) + (c * (1 - right) + d * right) * down) / 10;
    }
}

/// <summary>Wegenetz und Hoehen zur Karte, Grundlage fuer Werkzeuge, die Strecken planen.</summary>
public sealed class Terrain
{
    // Entlang von Autobahn und Kraftfahrstrasse liegt keine Leitung; queren lassen sie sich auf den Bruecken anderer Wege.
    private readonly FootRouter _router;
    private readonly Elevation _elevation;

    public Terrain(RoadNetwork network, Elevation elevation)
    {
        _router = new FootRouter(network, kind => kind is not ("motorway" or "trunk"));
        _elevation = elevation;
    }

    /// <summary>Name der naechsten Strasse; leer, wenn der Weg keinen Namen hat.</summary>
    public string StreetAt(MapPoint point) => _router.Nearest(point)?.Edge.Road.Name ?? "";

    public double? HeightAt(MapPoint point) => _elevation.At(point);

    /// <summary>Kuerzeste Leitung ueber die Punkte; null, wenn die Wege keine Verbindung haben.</summary>
    /// <param name="straight">Gerade Linien ueber freies Gelaende statt ueber Strassen und Wege.</param>
    public List<MapPoint>? Course(IReadOnlyList<MapPoint> stops, bool straight)
    {
        if (straight) return stops.WithoutRepeats();
        var holds = stops.Select(_router.Nearest).ToList();
        if (holds.Contains(null)) return null;
        var course = new List<MapPoint> { stops[0] };
        for (var i = 1; i < holds.Count; i++)
        {
            if (_router.Route(holds[i - 1]!, holds[i]!) is not { } leg) return null;
            course.AddRange(leg);
        }
        course.Add(stops[^1]);
        return course.WithoutRepeats();
    }
}
