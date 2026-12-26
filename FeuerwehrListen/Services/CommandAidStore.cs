using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Client.Services;

namespace FeuerwehrListen.Services;

/// <summary>
/// Inhaltspaket der Fuehrungshilfen im Datenverzeichnis (&lt;data&gt;/fuehrungshilfen): inhalt.json und
/// die Dateien dazu. Ein Paket ersetzt immer das ganze vorige; ohne Paket ist der Bereich aus.
/// </summary>
public sealed class CommandAidStore
{
    public const string ContentFile = "inhalt.json";
    /// <summary>Groesse der hochgeladenen Datei.</summary>
    public const long MaxUpload = 60 * 1024 * 1024;
    /// <summary>Groesse nach dem Entpacken - schuetzt vor Zip-Bomben.</summary>
    private const long MaxUnpacked = 120 * 1024 * 1024;
    private static readonly byte[] MapHeader = "KARTE1\0"u8.ToArray();
    private const int MaxFiles = 500;

    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        [".pdf"] = "application/pdf", [".webp"] = "image/webp", [".png"] = "image/png",
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".bin"] = "application/octet-stream"
    };
    private static readonly Regex FileName = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,79}\\.[a-z]{3,4}$");

    private readonly string _dir;
    private readonly string _examplePath;
    private readonly string _signsPath;
    private readonly ILogger<CommandAidStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile string? _json;

    public CommandAidStore(DataPathService data, IWebHostEnvironment env, ILogger<CommandAidStore> logger)
    {
        _dir = Path.Combine(data.Root, "fuehrungshilfen");
        _examplePath = Path.Combine(env.ContentRootPath, "Resources", "fuehrungshilfen-beispiel.json");
        _signsPath = Path.Combine(env.WebRootPath, "taktische-zeichen.json");
        _logger = logger;
        var file = Path.Combine(_dir, ContentFile);
        if (File.Exists(file)) _json = File.ReadAllText(file);
    }

    public bool HasContent => _json != null;

    /// <summary>inhalt.json im Wortlaut, null ohne Paket.</summary>
    public string? Json => _json;

    public string ExampleJson() => File.ReadAllText(_examplePath);

    private async Task<HashSet<string>> SignNamesAsync()
    {
        await using var file = File.OpenRead(_signsPath);
        var groups = await JsonSerializer.DeserializeAsync<List<TacticalSignGroup>>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return groups!.SelectMany(g => g.Signs).Select(s => s.Name).ToHashSet();
    }

    /// <summary>Pfad und Inhaltstyp einer Datei des Pakets; null, wenn es sie nicht gibt.</summary>
    public (string Path, string Type)? Find(string name)
    {
        if (!HasContent || !IsAllowed(name)) return null;
        var path = Path.Combine(_dir, name);
        return File.Exists(path) ? (path, Types[Path.GetExtension(name)]) : null;
    }

    /// <summary>
    /// Uebernimmt ein Paket (ZIP) oder eine einzelne inhalt.json. Erst wenn alles geprueft ist, wird
    /// das vorige Paket ersetzt - ein fehlerhafter Import aendert nichts.
    /// </summary>
    public async Task<(bool Ok, string Message)> ImportAsync(Stream upload, string name)
    {
        await _lock.WaitAsync();
        var temp = _dir + ".neu";
        try
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                await using var target = File.Create(Path.Combine(temp, ContentFile));
                await upload.CopyToAsync(target);
            }
            else await UnpackAsync(upload, temp);

            var json = await File.ReadAllTextAsync(Path.Combine(temp, ContentFile), Encoding.UTF8);
            var content = CommandAidValidator.Parse(json);
            var files = Directory.GetFiles(temp).Select(f => Path.GetFileName(f)!).Where(f => f != ContentFile).ToHashSet();
            var errors = CommandAidValidator.Check(content, files, content.Map is { Vehicles.Count: > 0 } ? await SignNamesAsync() : new HashSet<string>());
            if (errors.Count > 0)
                return (false, string.Join(" ", errors.Take(5)) + (errors.Count > 5 ? $" … und {errors.Count - 5} weitere Fehler." : ""));
            if (content.Map != null && !IsMap(Path.Combine(temp, content.Map.File)))
                return (false, $"„{content.Map.File}“ ist keine Kartendatei (siehe tools/karte).");
            if (content.Terrain is { } terrain)
            {
                if (!IsReadable(Path.Combine(temp, terrain.Roads), file => TruckNetwork.From(RoadNetwork.Parse(file))))
                    return (false, $"„{terrain.Roads}“ ist kein lesbares Wegenetz (siehe FUEHRUNGSHILFEN.md).");
                if (!IsReadable(Path.Combine(temp, terrain.Heights), file => new Elevation(file)))
                    return (false, $"„{terrain.Heights}“ ist keine lesbare Höhendatei (siehe FUEHRUNGSHILFEN.md).");
            }

            Swap(temp);
            _json = json;
            return (true, $"„{content.Title}“ übernommen: {content.Pages.Count} Seiten, {files.Count} Dateien.");
        }
        catch (FormatException ex) { return (false, ex.Message); }
        catch (InvalidDataException) { return (false, "Die Datei ist kein lesbares ZIP-Paket."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Fuehrungshilfen: Import fehlgeschlagen");
            return (false, "Das Paket konnte nicht gespeichert werden (Dateisystem schreibgeschützt oder voll?).");
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { /* naechster Import raeumt auf */ }
            _lock.Release();
        }
    }

    /// <summary>Das aktuelle Paket als ZIP - zum Bearbeiten und wieder Einspielen.</summary>
    public async Task<byte[]?> ExportAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (!HasContent) return null;
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (var file in Directory.GetFiles(_dir)) zip.CreateEntryFromFile(file, Path.GetFileName(file));
            return ms.ToArray();
        }
        finally { _lock.Release(); }
    }

    public async Task RemoveAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
            _json = null;
        }
        finally { _lock.Release(); }
    }

    private static async Task UnpackAsync(Stream upload, string dir)
    {
        // ZipArchive braucht einen Stream mit Suche; der Upload liegt ohnehin schon gepuffert vor.
        using var zip = new ZipArchive(upload, ZipArchiveMode.Read);
        var entries = zip.Entries.Where(e => e.Name.Length > 0 && !e.FullName.StartsWith("__MACOSX")).ToList();
        if (entries.Count > MaxFiles) throw new FormatException($"Das Paket enthält mehr als {MaxFiles} Dateien.");
        if (entries.All(e => e.Name != ContentFile)) throw new FormatException($"Im Paket fehlt {ContentFile}.");
        long total = 0;
        foreach (var entry in entries)
        {
            // Nur der Dateiname zaehlt, Ordner im Paket sind egal - damit kann kein Eintrag aus dem Zielordner ausbrechen.
            if (entry.Name != ContentFile && !IsAllowed(entry.Name))
                throw new FormatException($"Die Datei „{entry.Name}“ ist nicht erlaubt (nur {string.Join(", ", Types.Keys)}; Name aus Buchstaben ohne Umlaute, Ziffern, - und _).");
            var path = Path.Combine(dir, entry.Name);
            if (File.Exists(path)) throw new FormatException($"Die Datei „{entry.Name}“ ist doppelt im Paket.");
            await using var source = entry.Open();
            await using var target = File.Create(path);
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                // Selbst zaehlen: Die Groessenangabe im ZIP kann falsch sein.
                if ((total += read) > MaxUnpacked) throw new FormatException("Das Paket ist entpackt zu groß.");
                await target.WriteAsync(buffer.AsMemory(0, read));
            }
        }
    }

    private static bool IsReadable(string path, Func<byte[], object> parse)
    {
        var file = File.ReadAllBytes(path);
        try { TerrainReader.Read(() => parse(file)); return true; }
        catch (FormatException) { return false; }
    }

    private static bool IsMap(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[MapHeader.Length];
        return file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.AsSpan().SequenceEqual(MapHeader);
    }

    private void Swap(string temp)
    {
        var old = _dir + ".alt";
        if (Directory.Exists(old)) Directory.Delete(old, true);
        if (Directory.Exists(_dir)) Directory.Move(_dir, old);
        try { Directory.Move(temp, _dir); }
        catch when (Directory.Exists(old)) { Directory.Move(old, _dir); throw; }
        if (Directory.Exists(old)) Directory.Delete(old, true);
    }

    private static bool IsAllowed(string name) => FileName.IsMatch(name) && Types.ContainsKey(Path.GetExtension(name));
}
