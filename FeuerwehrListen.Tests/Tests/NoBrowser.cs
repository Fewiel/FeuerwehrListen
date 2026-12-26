using Microsoft.JSInterop;

namespace FeuerwehrListen.UnitTests;

/// <summary>Ersatz fuer den Browser: nichts gespeichert, alles laeuft ins Leere.</summary>
internal sealed class NoBrowser : IJSRuntime
{
    public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
    public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier, args);
}
