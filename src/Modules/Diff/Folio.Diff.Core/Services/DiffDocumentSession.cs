using System.Text;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Models;

namespace Folio.Diff.Core.Services;

public sealed class DiffDocumentSession : IDocumentSession
{
    private string? _filePath;
    private string _title;
    private bool _isDirty;

    public DiffDocumentSession(
        string leftTitle,
        string rightTitle,
        string leftText,
        string rightText,
        string? filePath = null,
        string? displayTitle = null)
    {
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
        _filePath = filePath is null ? null : Path.GetFullPath(filePath);
        LeftTitle = string.IsNullOrWhiteSpace(leftTitle) ? "Original" : leftTitle;
        RightTitle = string.IsNullOrWhiteSpace(rightTitle) ? "Modified" : rightTitle;
        LeftText = leftText ?? string.Empty;
        RightText = rightText ?? string.Empty;
        _title = displayTitle ?? (filePath is not null ? Path.GetFileName(filePath) : $"{LeftTitle} ↔ {RightTitle}");
        Options = new DiffOptions();
        Result = MyersDiff.Compute(LeftText, RightText, Options);
    }

    public string SessionId { get; }
    public string ModuleId => DiffDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _title;
    public bool IsDirty => _isDirty;
    public bool CanSave => true;
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }

    public string LeftTitle { get; private set; }
    public string RightTitle { get; private set; }
    public string? LeftSourcePath { get; private set; }
    public string? RightSourcePath { get; private set; }
    public string LeftText { get; private set; }
    public string RightText { get; private set; }
    public DiffOptions Options { get; private set; }
    public DiffResult Result { get; private set; }

    public event EventHandler? StateChanged;
    public event EventHandler? DiffChanged;

    public void SetLeft(string title, string text, bool markDirty = true, string? sourcePath = null)
    {
        LeftTitle = string.IsNullOrWhiteSpace(title) ? "Original" : title;
        LeftText = text ?? string.Empty;
        if (sourcePath is not null) LeftSourcePath = Path.GetFullPath(sourcePath);
        if (_filePath is null)
            _title = $"{LeftTitle} ↔ {RightTitle}";
        Recompute(markDirty);
    }

    public void SetRight(string title, string text, bool markDirty = true, string? sourcePath = null)
    {
        RightTitle = string.IsNullOrWhiteSpace(title) ? "Modified" : title;
        RightText = text ?? string.Empty;
        if (sourcePath is not null) RightSourcePath = Path.GetFullPath(sourcePath);
        if (_filePath is null)
            _title = $"{LeftTitle} ↔ {RightTitle}";
        Recompute(markDirty);
    }

    public Task SaveLeftFileAsync(string destinationPath, CancellationToken ct = default)
        => WriteTextAtomicallyAsync(destinationPath, LeftText, p => LeftSourcePath = p, ct);

    public Task SaveRightFileAsync(string destinationPath, CancellationToken ct = default)
        => WriteTextAtomicallyAsync(destinationPath, RightText, p => RightSourcePath = p, ct);

    private static async Task WriteTextAtomicallyAsync(string destinationPath, string content, Action<string> onSaved, CancellationToken ct)
    {
        var full = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(full) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.folio.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(false), ct);
            File.Move(tempPath, full, overwrite: true);
            onSaved(full);
        }
        catch
        {
            if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { /* ignore */ } }
            throw;
        }
    }

    public Task ExportPdfRedlineAsync(string destinationPath, CancellationToken ct = default)
        => Task.Run(() => DiffToPdfRedlineExporter.Export(LeftTitle, RightTitle, Result, destinationPath, ct), ct);

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_diff_print_{Guid.NewGuid():N}.pdf");
        await ExportPdfRedlineAsync(tempPdf, cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    public void SetOptions(DiffOptions options)
    {
        if (Options == options) return;
        Options = options;
        Recompute(markDirty: false);
    }

    public void Swap()
    {
        (LeftTitle, RightTitle) = (RightTitle, LeftTitle);
        (LeftSourcePath, RightSourcePath) = (RightSourcePath, LeftSourcePath);
        (LeftText, RightText) = (RightText, LeftText);
        if (_filePath is null)
            _title = $"{LeftTitle} ↔ {RightTitle}";
        Recompute(markDirty: true);
    }

    public void Recompute(bool markDirty = false)
    {
        Result = MyersDiff.Compute(LeftText, RightText, Options);
        if (markDirty)
            _isDirty = true;
        DiffChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 2-way merges a single change hunk from Left->Right or Right->Left with full Undo/Redo support.
    /// </summary>
    public bool MergeHunk(int hunkIndex, bool leftToRight)
    {
        var hunks = Result.HunkRowIndices;
        if (hunkIndex < 0 || hunkIndex >= hunks.Count)
            return false;

        var startRow = hunks[hunkIndex];
        var rows = Result.SideBySide;
        var endRow = startRow;
        while (endRow < rows.Count && rows[endRow].IsChange)
            endRow++;

        var beforeLeft = LeftText;
        var beforeRight = RightText;

        var targetOriginal = leftToRight ? beforeRight : beforeLeft;
        var eol = targetOriginal.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var targetHasTrailingNewline = targetOriginal.EndsWith('\n');
        var targetLines = new List<string>(MyersDiff.SplitLines(targetOriginal));

        var replacementLines = new List<string>();
        int? minTargetLine = null;
        int? maxTargetLine = null;

        for (var i = startRow; i < endRow; i++)
        {
            var r = rows[i];
            if (leftToRight)
            {
                if (r.LeftKind != DiffLineKind.Empty)
                    replacementLines.Add(r.LeftText);
                if (r.RightLine.HasValue)
                {
                    minTargetLine = minTargetLine.HasValue ? Math.Min(minTargetLine.Value, r.RightLine.Value) : r.RightLine.Value;
                    maxTargetLine = maxTargetLine.HasValue ? Math.Max(maxTargetLine.Value, r.RightLine.Value) : r.RightLine.Value;
                }
            }
            else
            {
                if (r.RightKind != DiffLineKind.Empty)
                    replacementLines.Add(r.RightText);
                if (r.LeftLine.HasValue)
                {
                    minTargetLine = minTargetLine.HasValue ? Math.Min(minTargetLine.Value, r.LeftLine.Value) : r.LeftLine.Value;
                    maxTargetLine = maxTargetLine.HasValue ? Math.Max(maxTargetLine.Value, r.LeftLine.Value) : r.LeftLine.Value;
                }
            }
        }

        if (minTargetLine.HasValue && maxTargetLine.HasValue)
        {
            var removeStart = Math.Clamp(minTargetLine.Value - 1, 0, targetLines.Count);
            var removeEnd = Math.Clamp(maxTargetLine.Value, removeStart, targetLines.Count);
            targetLines.RemoveRange(removeStart, removeEnd - removeStart);
            targetLines.InsertRange(removeStart, replacementLines);
        }
        else
        {
            // Pure insertion into target: insert right after the nearest preceding target line
            var insertAt = 0;
            for (var p = startRow - 1; p >= 0; p--)
            {
                var lineNo = leftToRight ? rows[p].RightLine : rows[p].LeftLine;
                if (lineNo.HasValue)
                {
                    insertAt = Math.Clamp(lineNo.Value, 0, targetLines.Count);
                    break;
                }
            }
            targetLines.InsertRange(insertAt, replacementLines);
        }

        var merged = string.Join(eol, targetLines);
        if (targetHasTrailingNewline && targetLines.Count > 0)
            merged += eol;
        var afterLeft = leftToRight ? beforeLeft : merged;
        var afterRight = leftToRight ? merged : beforeRight;

        CommandHistory.Execute(new DiffMergeCommand(
            leftToRight ? "Merge hunk Left → Right" : "Merge hunk Right → Left",
            () => { LeftText = afterLeft; RightText = afterRight; Recompute(markDirty: true); },
            () => { LeftText = beforeLeft; RightText = beforeRight; Recompute(markDirty: true); }));
        return true;
    }

    public bool MergeAll(bool leftToRight)
    {
        if (string.Equals(LeftText, RightText, StringComparison.Ordinal)) return false;
        var beforeLeft = LeftText;
        var beforeRight = RightText;
        var afterLeft = leftToRight ? beforeLeft : beforeRight;
        var afterRight = leftToRight ? beforeLeft : beforeRight;
        CommandHistory.Execute(new DiffMergeCommand(
            leftToRight ? "Merge all Left → Right" : "Merge all Right → Left",
            () => { LeftText = afterLeft; RightText = afterRight; Recompute(markDirty: true); },
            () => { LeftText = beforeLeft; RightText = beforeRight; Recompute(markDirty: true); }));
        return true;
    }

    /// <summary>
    /// Edits a single 1-based line in the Left or Right document with full Undo/Redo and live re-diff.
    /// </summary>
    public bool EditSideLine(bool isLeft, int lineNumber1Based, string newText)
    {
        if (lineNumber1Based < 1) return false;
        var current = isLeft ? LeftText : RightText;
        var eol = current.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = current.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var idx = lineNumber1Based - 1;
        if (idx < 0 || idx >= lines.Length) return false;

        var sanitized = (newText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (string.Equals(lines[idx], sanitized, StringComparison.Ordinal)) return false;

        var beforeLeft = LeftText;
        var beforeRight = RightText;
        lines[idx] = sanitized;
        var updated = string.Join(eol, lines);
        var afterLeft = isLeft ? updated : beforeLeft;
        var afterRight = isLeft ? beforeRight : updated;

        CommandHistory.Execute(new DiffMergeCommand(
            isLeft ? $"Edit Left line {lineNumber1Based}" : $"Edit Right line {lineNumber1Based}",
            () => { LeftText = afterLeft; RightText = afterRight; Recompute(markDirty: true); },
            () => { LeftText = beforeLeft; RightText = beforeRight; Recompute(markDirty: true); }));
        return true;
    }

    public bool Undo() => CommandHistory.Undo();
    public bool Redo() => CommandHistory.Redo();

    private sealed class DiffMergeCommand(string description, Action exec, Action undo) : IUndoableCommand
    {
        public string Description { get; } = description;
        public void Execute() => exec();
        public void Undo() => undo();
    }

    public string ToUnifiedPatch() => MyersDiff.FormatUnifiedPatch(LeftTitle, RightTitle, Result);

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("Use SaveAsAsync when the diff has no target file path.");
        await SaveAsAsync(_filePath, cancellationToken);
    }

    public async Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(snapshotPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(snapshotPath, ToUnifiedPatch(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        return true;
    }

    public async Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(full) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.folio.tmp");
        var patch = ToUnifiedPatch();

        try
        {
            await File.WriteAllTextAsync(tempPath, patch, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
            File.Move(tempPath, full, overwrite: true);
            _filePath = full;
            _title = Path.GetFileName(full);
            _isDirty = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
            throw;
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class DiffDocumentModule : IDocumentModule
{
    public const string Id = "folio.diff";
    private static readonly string[] Extensions = [".diff", ".patch"];

    public string ModuleId => Id;
    public string DisplayName => "Diff";
    public string Description => "Compare text, code, and PDF documents side-by-side or unified using a native Myers diff engine, and export .patch files.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var raw = File.ReadAllText(filePath, Encoding.UTF8);
            var parsed = DiffTextLoader.ParseUnifiedPatch(raw, Path.GetFileName(filePath));
            return new DiffDocumentSession(
                parsed.LeftTitle,
                parsed.RightTitle,
                parsed.LeftText,
                parsed.RightText,
                filePath: filePath,
                displayTitle: Path.GetFileName(filePath));
        }, cancellationToken);
    }

    public static DiffDocumentSession CreateNew(bool sample = false)
    {
        if (!sample)
        {
            return new DiffDocumentSession(
                "Original.txt",
                "Modified.txt",
                string.Empty,
                string.Empty,
                displayTitle: "Untitled Diff");
        }

        const string before = """
            namespace Folio.Pdf.Services;

            public sealed class RenderCache
            {
                private readonly Dictionary<int, byte[]> _pages = new();

                public byte[]? TryGet(int pageIndex)
                {
                    if (_pages.ContainsKey(pageIndex))
                        return _pages[pageIndex];
                    return null;
                }

                public void Store(int pageIndex, byte[] pngBytes)
                {
                    _pages[pageIndex] = pngBytes;
                }

                public void Clear()
                {
                    _pages.Clear();
                }

                public int Count => _pages.Count;
            }
            """;

        const string after = """
            namespace Folio.Pdf.Services;

            public sealed class RenderCache(int maxEntries = 24)
            {
                private readonly Dictionary<int, LinkedListNode<(int Key, byte[] Data)>> _index = new();
                private readonly LinkedList<(int Key, byte[] Data)> _lru = new();
                private readonly Lock _gate = new();

                public byte[]? TryGet(int pageIndex)
                {
                    lock (_gate)
                    {
                        if (!_index.TryGetValue(pageIndex, out var node))
                            return null;

                        _lru.Remove(node);
                        _lru.AddFirst(node);
                        return node.Value.Data;
                    }
                }

                public void Store(int pageIndex, byte[] pngBytes)
                {
                    lock (_gate)
                    {
                        if (_index.TryGetValue(pageIndex, out var existing))
                            _lru.Remove(existing);

                        var node = _lru.AddFirst((pageIndex, pngBytes));
                        _index[pageIndex] = node;

                        while (_lru.Count > maxEntries && _lru.Last is { } oldest)
                        {
                            _index.Remove(oldest.Value.Key);
                            _lru.RemoveLast();
                        }
                    }
                }

                public void Clear()
                {
                    lock (_gate)
                    {
                        _index.Clear();
                        _lru.Clear();
                    }
                }

                public int Count => _index.Count;
            }
            """;

        return new DiffDocumentSession(
            "RenderCache.v1.cs",
            "RenderCache.v2.cs",
            before,
            after,
            displayTitle: "RenderCache.diff");
    }
}
