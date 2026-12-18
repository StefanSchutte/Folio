namespace Folio.Core.Abstractions;

/// <summary>
/// Represents a pluggable document module within the Folio suite (e.g., PDF, Sheets, Docs).
/// Modules register supported extensions, palette commands, and session factories without
/// referencing sibling modules directly.
/// </summary>
public interface IDocumentModule
{
    string ModuleId { get; }
    string DisplayName { get; }
    string Description { get; }
    IReadOnlyList<string> SupportedExtensions { get; }

    bool CanOpen(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        var ext = Path.GetExtension(filePath);
        return SupportedExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default);

    IReadOnlyList<SuiteCommand> GetCommands() => Array.Empty<SuiteCommand>();
}
