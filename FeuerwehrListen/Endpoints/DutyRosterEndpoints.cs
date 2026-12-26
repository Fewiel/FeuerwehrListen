using FeuerwehrListen.Services;

namespace FeuerwehrListen.Endpoints;

/// <summary>
/// Einsatzfuehrungsdienst: wer hat gerade Dienst, wer uebernimmt danach. Grundschranke ist das
/// Modul "dutyroster" (Middleware) - deshalb kein RequireAuthorization: auch ein Geraetekonto
/// (z. B. Tablet im ELW) mit freigegebenem Bereich darf den Plan zeigen.
/// </summary>
public static class DutyRosterEndpoints
{
    private const int DaysAhead = 7;

    public static void MapDutyRoster(this WebApplication app)
    {
        app.MapGet("/client-api/duty-roster", async (DutyRosterService service, bool? fresh) =>
        {
            var state = await service.GetAsync(fresh == true);
            var now = DateTime.Now;
            var current = state.Roster?.ShiftAt(now);
            return Results.Json(new
            {
                available = state.Roster != null,
                hasMonth = state.Roster?.HasMonth(now) ?? false,
                failed = state.Failed,
                loadedAt = state.LoadedAt,
                current = Dto(current),
                upcoming = (state.Roster?.Upcoming(now, DaysAhead) ?? new()).Select(Dto)
            });
        });
    }

    private static object? Dto(DutyShift? s) => s == null ? null : new { start = s.Start, end = s.End, person = s.Person };
}
