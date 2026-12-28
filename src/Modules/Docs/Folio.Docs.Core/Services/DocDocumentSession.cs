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

        | Module | Formats | Highlights |
        | --- | --- | --- |
        | **PDF Studio** | `.pdf` | `PDFium` scheduler, annotations, stamps, split, 240-DPI redaction |
        | **Folio Sheets** | `.xlsx`, `.csv`, `.fsheet` | ~40 formulas, DAG recalculation, multi-sheet, styles, auto-sum |
        | **Folio Writer** | `.docx` | Word-style A4 canvas, typography ribbon, tables, PDF export |
        | **Folio Markdown** | `.md`, `.txt` | GFM parser, live outline, HTML5 & A4 PDF export |

        ## Release Checklist

        - [x] Multi-tab workspace with dedicated **Home** tab (`Ctrl+T`)
        - [x] Universal printing (`Ctrl+P`) across all modules
        - [x] Real `.xlsx` and `.docx` OpenXML interoperability
        - [ ] **Folio Photos** image viewer & editor *(next release)*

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
    private UpdateDocContentCommand? _lastTypingCommand;
    private DateTime _lastTypingUtc;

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
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }

    public event EventHandler? StateChanged;
    public event EventHandler? ContentChanged;

    public void UpdateContent(string nextContent, bool recordUndo = true)
    {
        if (string.Equals(_content, nextContent, StringComparison.Ordinal))
            return;

        var prev = _content;
        if (recordUndo)
        {
            var now = DateTime.UtcNow;
            var isSmallEdit = Math.Abs(nextContent.Length - prev.Length) <= 16 &&
                              !ContainsNewlineDelta(prev, nextContent);
            if (isSmallEdit &&
                _lastTypingCommand is not null &&
                (now - _lastTypingUtc).TotalMilliseconds <= 900 &&
                CommandHistory.CanUndo &&
                !CommandHistory.CanRedo &&
                string.Equals(_lastTypingCommand.After, prev, StringComparison.Ordinal))
            {
                _lastTypingCommand.After = nextContent;
                _lastTypingUtc = now;
                ApplyContentInternal(nextContent);
            }
            else
            {
                var cmd = new UpdateDocContentCommand(this, prev, nextContent);
                _lastTypingCommand = isSmallEdit ? cmd : null;
                _lastTypingUtc = now;
                CommandHistory.Execute(cmd);
            }
        }
        else
        {
            _lastTypingCommand = null;
            ApplyContentInternal(nextContent);
        }
    }

    private static bool ContainsNewlineDelta(string prev, string next)
        => prev.Count(c => c == '\n') != next.Count(c => c == '\n');

    public bool Undo()
    {
        _lastTypingCommand = null;
        return CommandHistory.Undo();
    }

    public bool Redo()
    {
        _lastTypingCommand = null;
        return CommandHistory.Redo();
    }

    private void ApplyContentInternal(string nextContent)
    {
        _content = nextContent;
        ContentChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class UpdateDocContentCommand(DocDocumentSession session, string before, string after) : IUndoableCommand
    {
        public string After { get; set; } = after;
        public string Description => "Edit Markdown";
        public void Execute() => session.ApplyContentInternal(After);
        public void Undo() => session.ApplyContentInternal(before);
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path set. Use Save As first.");
        return SaveAsAsync(_filePath, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var snapshot = _content;
        return Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            var dir = Path.GetDirectoryName(fullDest) ?? ".";
            Directory.CreateDirectory(dir);
            var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

            try
            {
                File.WriteAllText(tempPath, snapshot, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, fullDest, overwrite: true);
                _filePath = fullDest;
                _savedContent = snapshot;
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
        => Task.Run(() => DocToPdfConverter.ExportMarkdownToPdf(
            _content,
            Path.GetFileNameWithoutExtension(Title),
            destinationPath,
            string.IsNullOrWhiteSpace(_filePath) ? null : Path.GetDirectoryName(_filePath),
            cancellationToken), cancellationToken);

    public Task ExportHtmlAsync(string destinationPath, CancellationToken cancellationToken = default)
        => Task.Run(() => DocToHtmlExporter.Export(_content, Path.GetFileNameWithoutExtension(Title), destinationPath), cancellationToken);

    public Task ExportDocxAsync(string destinationPath, CancellationToken cancellationToken = default)
        => Task.Run(() => DocToDocxConverter.ExportMarkdownToDocx(_content, Path.GetFileNameWithoutExtension(Title), destinationPath, cancellationToken), cancellationToken);

    public async Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        var snapshot = _content;
        var dir = Path.GetDirectoryName(snapshotPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(snapshotPath, snapshot, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        return true;
    }

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_print_{Guid.NewGuid():N}.pdf");
        await ExportPdfAsync(tempPdf, cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class DocDocumentModule : IDocumentModule
{
    public const string Id = "folio.docs";
    private static readonly string[] Extensions = [".md", ".txt"];

    public string ModuleId => Id;
    public string DisplayName => "Markdown";
    public string Description => "Markdown editor with live split-pane preview, GFM tables, TOC, and A4 PDF/HTML export.";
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
