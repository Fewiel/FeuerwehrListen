using System.Globalization;

namespace FeuerwehrListen.Client.Services;

/// <summary>Zahlen in deutscher Schreibweise, gleich welche Sprache Browser oder Server eingestellt haben.</summary>
public static class German
{
    private static readonly CultureInfo De = new("de-DE");

    /// <summary>Ganze Zahl mit Tausenderpunkt, kaufmaennisch gerundet.</summary>
    public static string Whole(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("#,0", De);

    /// <summary>Mit genau einer Nachkommastelle.</summary>
    public static string Tenth(double value) => value.ToString("0.0", De);

    /// <summary>Nachkommastellen nur, wenn es welche gibt.</summary>
    public static string Short(double value) => value.ToString("0.##", De);

    /// <summary>Strecke, auf 10 m abgerundet bzw. in Kilometern.</summary>
    public static string Distance(double meters) => meters < 1000 ? $"{(int)(meters / 10) * 10} m" : $"{Tenth(meters / 1000)} km";
}
