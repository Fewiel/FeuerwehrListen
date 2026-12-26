using FeuerwehrListen.Client.Models;

namespace FeuerwehrListen.Client.Services;

/// <summary>Versorgungsbedarf aus Einsatzdauer und Kraeften nach den Richtwerten des Inhaltspakets.</summary>
public sealed record SupplyNeed(CommandAidSupply Guide, int Hours, int People, int Vehicles)
{
    /// <summary>Angefangene Zeitabschnitte: der Richtwert fuer Getraenke wird fuer laengere Einsaetze fortgeschrieben.</summary>
    public int Periods => (Hours + Guide.LitersHours - 1) / Guide.LitersHours;
    public double Liters => Guide.Liters * People * Periods;
    /// <summary>Flaschen zu 0,5 Liter.</summary>
    public int Bottles => (int)Math.Ceiling(Liters * 2);
    public int ColdMeals => Hours >= Guide.ColdAfter ? People : 0;
    public int WarmMeals => Hours >= Guide.WarmAfter ? People : 0;
    public int Reliefs => (Hours - 1) / Guide.ReliefAfter;
    public int ReliefPeople => Reliefs * People;
    /// <summary>Kleinste Einheit, die ausreicht; null, wenn keine der hinterlegten genuegt.</summary>
    public CommandAidSupplyUnit? Unit => Guide.Units.Where(u => u.People >= People).MinBy(u => u.People);
}
