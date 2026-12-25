namespace FeuerwehrListen.Client.Models;

/// <param name="Available">false = der Dienstplan konnte noch nie geladen werden.</param>
/// <param name="HasMonth">false = fuer den laufenden Monat gibt es kein Blatt.</param>
/// <param name="Failed">Letzter Abruf fehlgeschlagen, angezeigt wird der Stand von LoadedAt.</param>
public record DutyRosterDto(bool Available, bool HasMonth, bool Failed, DateTime? LoadedAt, DutyShiftDto? Current, List<DutyShiftDto> Upcoming);

/// <param name="Person">null = im Plan ist niemand eingetragen.</param>
public record DutyShiftDto(DateTime Start, DateTime End, string? Person);
