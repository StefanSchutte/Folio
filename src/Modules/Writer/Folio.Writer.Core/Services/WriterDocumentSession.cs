using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Writer.Core.AuthorStudio;
using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;

namespace Folio.Writer.Core.Services;

public static class SampleWriterFactory
{
    public static WriterDocumentModel CreateSampleProposal()
    {
        var model = new WriterDocumentModel
        {
            Title = "Project Proposal",
            HeaderText = "Folio Suite · Q3 Modernization Proposal",
            FooterText = "Confidential · Internal Architecture Review",
            ShowPageNumbers = true
        };
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Title, "Q3 Platform Modernization Proposal"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Subtitle, "Prepared in Folio Writer  ·  Standard OpenXML (.docx)  ·  v7.0"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Divider));

        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading1, "Executive Summary"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph,
            "This proposal outlines the phased migration of our internal document workflows into a unified, cross-platform desktop suite built on .NET 10 and Avalonia UI. Consolidating PDF review, spreadsheet analysis, technical notes, and Word-compatible authoring reduces licensing overhead while keeping sensitive files strictly local."));

        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Quote,
            "Every document opens in the same tabbed workspace, exports cleanly to A4 PDF, and prints with a single Ctrl+P shortcut — with zero cloud lock-in."));

        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading2, "Key Deliverables"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.BulletItem, "Native PDF editor with E-Signatures, visual crop, whiteout, Bates numbering, PDF → Word, and verified 240-DPI redaction."));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.BulletItem, "Multi-sheet Sheets engine with 40+ formulas, AutoFilter, Pivot summaries, validation pickers, and real .xlsx round-trips."));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.BulletItem, "Writer, Slides, Markdown, Photos, Archive & Diff — all inside one zero-telemetry desktop shell."));

        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading2, "Delivery Schedule"));
        var table = WriterBlock.Create(WriterBlockKind.Table);
        table.TableRows =
        [
            ["Phase", "Scope", "Owner", "Status"],
            ["Phase 1", "Native Menu Home & Clean Naming", "Platform", "Complete"],
            ["Phase 2", "PDF E-Sign, Crop, Whiteout & Batch", "Core Team", "Complete"],
            ["Phase 3", "Writer Rich Runs, Comments & Mail Merge", "Desktop", "Complete"]
        ];
        model.Blocks.Add(table);

        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading2, "Next Steps"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.NumberedItem, "Review typography and adjust any block using the formatting ribbon above."));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.NumberedItem, "Save directly as a standard .docx file compatible with Microsoft Word and LibreOffice."));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.NumberedItem, "Click Export PDF to render and inspect this proposal inside PDF."));

        return model;
    }
}

public sealed class WriterDocumentSession : IDocumentSession
{
    private string? _filePath;
    private int _mutationVersion;
    private int _cleanMutationVersion;

    public WriterDocumentSession(
        WriterDocumentModel model,
        string? filePath = null,
        string defaultTitle = "Untitled.docx",
        BookProject? bookProject = null,
        bool startInAuthorStudio = false)
    {
        Model = model;
        Book = bookProject;
        StartInAuthorStudio = startInAuthorStudio || bookProject is not null;
        _filePath = filePath;
        DefaultTitle = defaultTitle;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    public WriterDocumentModel Model { get; }
    public BookProject? Book { get; set; }
    public bool StartInAuthorStudio { get; }
    public string DefaultTitle { get; }
    public string SessionId { get; }
    public string ModuleId => WriterDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : DefaultTitle;
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }

    public event EventHandler? StateChanged;
    public event EventHandler? BlocksReplaced;

    public void MarkDirty()
    {
        _mutationVersion++;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ExecuteSnapshotCommand(string description, Action mutate)
    {
        var before = Model.Blocks.Select(b => b.Clone()).ToList();
        var beforeSpacing = Model.LineSpacing;
        var beforeSetup = Model.PageSetup with { };
        var beforeComments = Model.Comments.Select(c => c with { }).ToList();
        var beforeFootnotes = Model.Footnotes.Select(f => f with { }).ToList();
        mutate();
        var after = Model.Blocks.Select(b => b.Clone()).ToList();
        var afterSpacing = Model.LineSpacing;
        var afterSetup = Model.PageSetup with { };
        var afterComments = Model.Comments.Select(c => c with { }).ToList();
        var afterFootnotes = Model.Footnotes.Select(f => f with { }).ToList();

        CommandHistory.Execute(new DelegateWriterCommand(
            description,
            () =>
            {
                Model.Blocks.Clear();
                Model.Blocks.AddRange(after.Select(b => b.Clone()));
                Model.Comments.Clear();
                Model.Comments.AddRange(afterComments.Select(c => c with { }));
                Model.Footnotes.Clear();
                Model.Footnotes.AddRange(afterFootnotes.Select(f => f with { }));
                Model.LineSpacing = afterSpacing;
                Model.PageSetup = afterSetup with { };
                _mutationVersion++;
            },
            () =>
            {
                Model.Blocks.Clear();
                Model.Blocks.AddRange(before.Select(b => b.Clone()));
                Model.Comments.Clear();
                Model.Comments.AddRange(beforeComments.Select(c => c with { }));
                Model.Footnotes.Clear();
                Model.Footnotes.AddRange(beforeFootnotes.Select(f => f with { }));
                Model.LineSpacing = beforeSpacing;
                Model.PageSetup = beforeSetup with { };
                _mutationVersion--;
            },
            skipFirstExecute: true));
        _mutationVersion++;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (!CommandHistory.Undo()) return false;
        BlocksReplaced?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CommandHistory.Redo()) return false;
        BlocksReplaced?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private sealed class DelegateWriterCommand(string description, Action exec, Action undo, bool skipFirstExecute) : IUndoableCommand
    {
        private bool _skip = skipFirstExecute;
        public string Description { get; } = description;
        public void Execute() { if (_skip) { _skip = false; return; } exec(); }
        public void Undo() => undo();
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path set. Use Save As first.");
        return SaveAsAsync(_filePath, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var savedVersion = _mutationVersion;
        if (string.Equals(Path.GetExtension(fullDest), ".fbook", StringComparison.OrdinalIgnoreCase))
        {
            var bookSnap = Book ?? BookProject.CreateFromWriterDocument(Model);
            Book = bookSnap;
            return Task.Run(() =>
            {
                BookCompileEngine.SaveFbook(bookSnap, fullDest);
                Model.Title = bookSnap.Title;
                _filePath = fullDest;
                _cleanMutationVersion = savedVersion;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }, cancellationToken);
        }

        var snapshot = CreateSnapshot();
        snapshot.Title = Path.GetFileNameWithoutExtension(fullDest);

        return Task.Run(() =>
        {
            DocxSerializer.Save(snapshot, fullDest);
            Model.Title = snapshot.Title;
            _filePath = fullDest;
            _cleanMutationVersion = savedVersion;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    public Task ExportPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSnapshot();
        var docTitle = Path.GetFileNameWithoutExtension(Title);
        return Task.Run(() => WriterToPdfConverter.ExportToPdf(snapshot, docTitle, destinationPath, cancellationToken), cancellationToken);
    }

    public Task ExportMarkdownAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSnapshot();
        return Task.Run(() => WriterToMarkdownConverter.ExportToMarkdown(snapshot, destinationPath), cancellationToken);
    }

    private WriterDocumentModel CreateSnapshot()
    {
        var snapshot = new WriterDocumentModel
        {
            Title = Model.Title,
            HeaderText = Model.HeaderText,
            FooterText = Model.FooterText,
            ShowPageNumbers = Model.ShowPageNumbers,
            LineSpacing = Model.LineSpacing,
            TrackChangesEnabled = Model.TrackChangesEnabled,
            IsReadOnlyProtected = Model.IsReadOnlyProtected,
            WatermarkText = Model.WatermarkText,
            DifferentFirstPageHeader = Model.DifferentFirstPageHeader,
            ShowLineNumbers = Model.ShowLineNumbers,
            ShowPageBorder = Model.ShowPageBorder,
            SmartTypographyEnabled = Model.SmartTypographyEnabled,
            PaperTint = Model.PaperTint,
            ThemeName = Model.ThemeName,
            PageSetup = Model.PageSetup with { }
        };
        snapshot.Blocks.AddRange(Model.Blocks.Select(b => b.Clone()));
        snapshot.Comments.AddRange(Model.Comments.Select(c => c with { }));
        snapshot.Footnotes.AddRange(Model.Footnotes.Select(f => f with { }));
        snapshot.Endnotes.AddRange(Model.Endnotes.Select(e => e with { }));
        snapshot.Citations.AddRange(Model.Citations.Select(c => c with { }));
        snapshot.IndexEntries.AddRange(Model.IndexEntries.Select(x => x with { }));
        foreach (var w in Model.CustomDictionary) snapshot.CustomDictionary.Add(w);
        return snapshot;
    }

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_print_{Guid.NewGuid():N}.pdf");
        await ExportPdfAsync(tempPdf, cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class WriterDocumentModule : IDocumentModule
{
    public const string Id = "folio.writer";
    private static readonly string[] Extensions = [".docx", ".fbook"];

    public string ModuleId => Id;
    public string DisplayName => "Writer";
    public string Description => "Word-style rich document editor & Pro Author Studio (.docx, .fbook) with EPUB 3.0 & print book compile.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var fullPath = Path.GetFullPath(filePath);
            if (string.Equals(Path.GetExtension(fullPath), ".fbook", StringComparison.OrdinalIgnoreCase))
            {
                var book = BookCompileEngine.LoadFbook(fullPath);
                var docModel = new WriterDocumentModel { Title = book.Title };
                book.SyncToWriterDocument(docModel);
                return new WriterDocumentSession(docModel, fullPath, Path.GetFileName(fullPath), book, startInAuthorStudio: true);
            }
            var model = DocxSerializer.Load(fullPath);
            return new WriterDocumentSession(model, fullPath);
        }, cancellationToken);
    }

    public static WriterDocumentSession CreateSampleBook()
    {
        var book = BookProject.CreateSampleNovel();
        var docModel = new WriterDocumentModel { Title = book.Title };
        book.SyncToWriterDocument(docModel);
        return new WriterDocumentSession(docModel, defaultTitle: "The Glass Meridian.fbook", bookProject: book, startInAuthorStudio: true);
    }

    public static WriterDocumentSession CreateNew(bool withSample = false)
    {
        if (withSample)
            return new WriterDocumentSession(SampleWriterFactory.CreateSampleProposal(), defaultTitle: "Project Proposal.docx");

        var model = new WriterDocumentModel();
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Title, "Untitled Document"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, ""));
        return new WriterDocumentSession(model);
    }
}
