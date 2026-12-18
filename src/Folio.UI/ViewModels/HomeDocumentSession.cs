using Folio.Core.Abstractions;
using Folio.Core.Services;

namespace Folio.UI.ViewModels;

/// <summary>
/// Sentinel session representing a Home / Start tab inside the multi-tab strip.
/// </summary>
public sealed class HomeDocumentSession : IDocumentSession
{
    public const string Id = "folio.home";

    public string SessionId { get; } = Guid.NewGuid().ToString("N");
    public string ModuleId => Id;
    public string? FilePath => null;
    public string Title => "Home";
    public bool IsDirty => false;
    public bool CanSave => false;
    public ICommandHistory CommandHistory { get; } = new CommandHistory();

    public event EventHandler? StateChanged
    {
        add { }
        remove { }
    }

    public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
