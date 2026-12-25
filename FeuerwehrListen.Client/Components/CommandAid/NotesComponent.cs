using FeuerwehrListen.Client.Services;
using Microsoft.AspNetCore.Components;

namespace FeuerwehrListen.Client.Components.CommandAid;

/// <summary>
/// Basis fuer alles, was Einsatznotizen zeigt: zeichnet sich bei jeder Aenderung neu. Blazor liesse
/// Komponenten ohne geaenderte Parameter sonst mit altem Stand stehen.
/// </summary>
public abstract class NotesComponent : ComponentBase, IDisposable
{
    [Inject] protected OperationNotes Notes { get; set; } = default!;

    protected override void OnInitialized() => Notes.Changed += Refresh;

    private void Refresh() => InvokeAsync(StateHasChanged);

    public virtual void Dispose() => Notes.Changed -= Refresh;
}
