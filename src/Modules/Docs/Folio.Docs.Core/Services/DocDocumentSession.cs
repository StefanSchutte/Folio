using System.Text;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Docs.Core.IO;

namespace Folio.Docs.Core.Services;

public static class SampleDocFactory
{
    public const string SampleMarkdown = """
        # Folio Architecture Brief

        **Folio** is a modular, cross-platform document suite built in **C# (.NET 10)** and *Avalonia UI*. Every capability is packaged as an independent plugin with a UI-agnostic `*.Core` engine and a thin `*.UI` layer.

        > Sibling modules never reference each other directly. Cross-suite workflows flow through shared contracts in `Folio.Core`.

        ## Active Suite Modules

        - **PDF Studio** — priority-queued `PDFium` render scheduler, bounded LRU cache, `Ctrl+F` search, annotations, and verified 240-DPI true redaction.
        - **Folio Sheets** — hand-written formula lexer/parser, immutable AST, Kahn's-algorithm DAG recalculation, `#CYCLE!` detection, and CSV/`.fsheet` storage.
        - **Folio Docs** — zero-dependency Markdown AST parser, live split-pane preview, formatting toolbar, and clean A4 PDF export.

        ## Shared Module Contract

        ```csharp
        public interface IDocumentModule
        {
            string ModuleId { get; }
            IReadOnlyList<string> SupportedExtensions { get; }
            Task<IDocumentSession> OpenAsync(string filePath, CancellationToken ct = default);
        }
        ```

        ---

        ## Next Steps

        1. Edit any line in the left pane to watch the live preview update.
        2. Click **Export PDF** in the toolbar to compile this spec and open it directly in **PDF Studio**.
        3. Press `Ctrl+K` from anywhere to jump between suite commands.
        """;
}

public sealed class DocDocumentSession : IDocumentSession
{
    private string? _filePath;
    private string _content;
    private string _savedContent;

    public DocDocumentSession(string content, string? filePath = null, string defaultTitle = "Untitled.md")
    {
        _content = content;
        _savedContent = content;
        _filePath = filePath;
        DefaultTitle = defaultTitle;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    public string DefaultTitle { get; }
    public string SessionId { get; }
    public string ModuleId => DocDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : DefaultTitle;
    public string Content => _content;
    public bool IsDirty => !string.Equals(_content, _savedContent, StringComparison.Ordinal);
    public bool CanSave => true;
    public ICommandHistory CommandHistory { get; }

    public event EventHandler? StateChanged;
    public event EventHandler? ContentChanged;

    public void UpdateContent(string nextContent)
    {
        if (string.Equals(_content, nextContent, StringComparison.Ordinal))
            return;

        _content = nextContent;
        ContentChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path set. Use Save As first.");
        return SaveAsAsync(_filePath, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            var dir = Path.GetDirectoryName(fullDest) ?? ".";
            Directory.CreateDirectory(dir);
            var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

            try
            {
                File.WriteAllText(tempPath, _content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, fullDest, overwrite: true);
                _filePath = fullDest;
                _savedContent = _content;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* best-effort */ }
                }
                throw;
            }
        }, cancellationToken);
    }

    public Task ExportPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
        => Task.Run(() => DocToPdfConverter.ExportMarkdownToPdf(_content, Path.GetFileNameWithoutExtension(Title), destinationPath, cancellationToken), cancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class DocDocumentModule : IDocumentModule
{
    public const string Id = "folio.docs";
    private static readonly string[] Extensions = [".md", ".txt"];

    public string ModuleId => Id;
    public string DisplayName => "Folio Docs";
    public string Description => "Markdown editor with live split-pane preview and A4 PDF export.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var fullPath = Path.GetFullPath(filePath);
            var text = File.ReadAllText(fullPath, Encoding.UTF8);
            return new DocDocumentSession(text, fullPath);
        }, cancellationToken);
    }

    public static DocDocumentSession CreateNew(bool withSample = false)
        => withSample
            ? new DocDocumentSession(SampleDocFactory.SampleMarkdown, defaultTitle: "Architecture Brief.md")
            : new DocDocumentSession("# Untitled Document\n\nStart writing here...\n");
}
