using FeuerwehrListen.Client.Models;
using FeuerwehrListen.Services;
using Microsoft.AspNetCore.Mvc;

namespace FeuerwehrListen.Endpoints;

/// <summary>
/// Fuehrungshilfen: Inhalte lesen (Grundschranke ist das Modul "commandaid" in der Middleware, damit
/// auch ein Geraetekonto auf dem ELW sie oeffnen kann) und das Inhaltspaket verwalten (nur Admin).
/// </summary>
public static class CommandAidEndpoints
{
    public static void MapCommandAid(this WebApplication app)
    {
        app.MapGet("/client-api/command-aid", (CommandAidStore store) =>
            store.Json is { } json ? Results.Text(json, "application/json") : Results.NotFound());

        app.MapGet("/client-api/command-aid/files/{name}", (string name, HttpContext http, CommandAidStore store) =>
        {
            if (store.Find(name) is not { } file) return Results.NotFound();
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            // Telefonnummern und interne Unterlagen gehoeren in keinen gemeinsamen Zwischenspeicher.
            http.Response.Headers.CacheControl = "private, no-cache";
            return Results.File(file.Path, file.Type, lastModified: File.GetLastWriteTimeUtc(file.Path));
        });

        // Stundenwerte des Windes zur Karte; leer, wenn keine Station hinterlegt oder der DWD nicht erreichbar ist.
        app.MapGet("/client-api/command-aid/wind", async (CommandAidStore store, WindForecastService wind) =>
        {
            var station = store.Json is { } json ? CommandAidValidator.Parse(json).Map?.WeatherStation : null;
            return Results.Json(station == null ? new List<WindHour>() : await wind.GetAsync(station));
        });

        app.MapGet("/client-api/command-aid/gauges", async (CommandAidStore store, GaugeService gauges) =>
        {
            var stations = store.Json is not { } json ? new() : CommandAidValidator.Parse(json).Pages.SelectMany(p => p.Blocks)
                .Where(b => b.Type == CommandAidBlock.Gauges).SelectMany(b => b.Rows).Select(r => r.Text!).ToHashSet();
            return Results.Json(stations.Count == 0 ? null : await gauges.GetAsync(stations));
        });

        app.MapGet("/client-api/command-aid/fire-index", async (FireIndexService fire) => Results.Json(await fire.GetAsync()));

        app.MapGet("/client-api/command-aid/fire-index/{day:int}", async (int day, HttpContext http, FireIndexService fire) =>
        {
            if (await fire.MapAsync(day) is not { } png) return Results.NotFound();
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.File(png, "image/png");
        });

        var admin = app.MapGroup("/client-api/admin/command-aid").RequireAuthorization("Admin").DisableAntiforgery();

        admin.MapGet("/status", (CommandAidStore store) => Results.Json(new
        {
            title = store.Json is { } json ? CommandAidValidator.Parse(json).Title : null
        }));

        admin.MapPost("/import", async (HttpRequest http, CommandAidStore store) =>
        {
            var file = (await http.ReadFormAsync()).Files.FirstOrDefault();
            if (file == null || file.Length == 0) return Results.Json(new { ok = false, message = "Keine Datei." });
            await using var stream = file.OpenReadStream();
            var (ok, message) = await store.ImportAsync(stream, file.FileName);
            return Results.Json(new { ok, message });
        }).WithMetadata(new RequestSizeLimitAttribute(CommandAidStore.MaxUpload));

        admin.MapPost("/example", async (CommandAidStore store) =>
        {
            // Nie ueber eigene Inhalte schreiben.
            if (store.HasContent) return Results.Json(new { ok = false, message = "Es sind schon Inhalte hinterlegt." });
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(store.ExampleJson()));
            var (ok, message) = await store.ImportAsync(stream, CommandAidStore.ContentFile);
            return Results.Json(new { ok, message });
        });

        admin.MapGet("/export", async (CommandAidStore store) =>
            await store.ExportAsync() is { } zip ? Results.File(zip, "application/zip", "fuehrungshilfen.zip") : Results.NotFound());

        admin.MapPost("/remove", async (CommandAidStore store) =>
        {
            await store.RemoveAsync();
            return Results.Ok();
        });
    }
}
