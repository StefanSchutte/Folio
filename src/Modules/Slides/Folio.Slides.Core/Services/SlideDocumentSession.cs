using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Slides.Core.IO;
using Folio.Slides.Core.Models;

namespace Folio.Slides.Core.Services;

public static class SampleDeckFactory
{
    public static SlideDeckModel CreateSamplePitchDeck()
    {
        var theme = SlideThemePalette.Get("Midnight");
        var deck = new SlideDeckModel { Title = "Folio Suite Pitch", ThemeName = theme.Name };

        // Slide 1: Hero Title
        var s1 = new SlidePage
        {
            BackgroundHex = theme.BackgroundHex,
            Notes = "Welcome everyone. Folio unites 8 desktop productivity apps inside one cross-platform .NET 10 + Avalonia workspace."
        };
        s1.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.08, Y = 0.25, Width = 0.24, Height = 0.06, FillColorHex = "#134E4A", CornerRadius = 14, Text = "FOLIO v10.0  ·  .NET 10", FontSize = 11, Bold = true, TextColorHex = theme.AccentHex, Alignment = SlideAlignment.Center });
        s1.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.34, Width = 0.84, Height = 0.16, Text = "Folio Document Suite", FontSize = 48, Bold = true, TextColorHex = theme.TitleHex });
        s1.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.50, Width = 0.78, Height = 0.12, Text = "One modular, local-first workspace for PDFs, spreadsheets, Word/Author docs, slides, vector design, Markdown, photos, archives, and diffs.", FontSize = 19, TextColorHex = theme.BodyHex });
        s1.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.08, Y = 0.68, Width = 0.12, Height = 0.012, FillColorHex = theme.AccentHex, CornerRadius = 4 });
        s1.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.72, Width = 0.86, Height = 0.06, Text = "PDF  ·  Sheets  ·  Writer  ·  Slides  ·  Design  ·  Markdown  ·  Photos  ·  Archive  ·  Diff", FontSize = 13.5, Bold = true, TextColorHex = "#94A3B8" });
        deck.Slides.Add(s1);

        // Slide 2: Architecture
        var s2 = new SlidePage
        {
            BackgroundHex = theme.BackgroundHex,
            Notes = "Sibling modules never reference each other directly. Every cross-suite workflow goes through Folio.Core abstractions."
        };
        s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.07, Y = 0.10, Width = 0.80, Height = 0.10, Text = "Modular Plugin Architecture", FontSize = 32, Bold = true, TextColorHex = theme.TitleHex });
        s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.07, Y = 0.20, Width = 0.80, Height = 0.07, Text = "Zero coupling between sibling modules — composed via DI in Folio.Desktop.", FontSize = 16, TextColorHex = theme.BodyHex });
        string[][] cards =
        [
            ["Folio.Core", "Shared contracts: IDocumentModule, IDocumentSession, ICommandHistory, IDocumentConverter, IPrintService.", "#4F8CFF"],
            ["*.Core Engines", "UI-agnostic C# libraries with PDFium scheduler, DAG formula AST, OpenXML .docx/.pptx, ClosedXML, and SkiaSharp.", "#2DD4BF"],
            ["*.UI Modules", "Thin Avalonia 11 views with compiled bindings, live dark/light theming, custom DrawingContext canvases, and Ctrl+K.", "#A78BFA"]
        ];
        for (var i = 0; i < 3; i++)
        {
            var cx = 0.07 + i * 0.295;
            s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = cx, Y = 0.34, Width = 0.27, Height = 0.48, FillColorHex = theme.SurfaceHex, StrokeColorHex = "#334155", CornerRadius = 12 });
            s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = cx, Y = 0.34, Width = 0.27, Height = 0.014, FillColorHex = cards[i][2], CornerRadius = 2 });
            s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = cx + 0.02, Y = 0.40, Width = 0.23, Height = 0.08, Text = cards[i][0], FontSize = 19, Bold = true, TextColorHex = theme.TitleHex });
            s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = cx + 0.02, Y = 0.50, Width = 0.23, Height = 0.26, Text = cards[i][1], FontSize = 13.5, TextColorHex = theme.BodyHex });
        }
        deck.Slides.Add(s2);

        // Slide 3: KPI Highlights
        var s3 = new SlidePage
        {
            BackgroundHex = theme.BackgroundHex,
            Notes = "Every dependency is strictly MIT, Apache 2.0, or BSD licensed — verified on both Windows and Ubuntu CI."
        };
        s3.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.07, Y = 0.12, Width = 0.86, Height = 0.10, Text = "Engineering by the Numbers", FontSize = 32, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
        string[][] kpis =
        [
            ["9", "Integrated Apps", "PDF, Sheets, Writer, Slides, Design, Markdown, Photos, Archive & Diff"],
            ["20+", "File Formats", ".pdf, .xlsx, .docx, .pptx, .md, .zip, .patch & more"],
            ["100%", "Permissive Licenses", "MIT / Apache 2.0 / BSD · 0 build warnings"]
        ];
        for (var i = 0; i < 3; i++)
        {
            var cx = 0.07 + i * 0.295;
            s3.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = cx, Y = 0.32, Width = 0.27, Height = 0.46, FillColorHex = theme.SurfaceHex, StrokeColorHex = "#334155", CornerRadius = 14 });
            s3.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = cx + 0.02, Y = 0.40, Width = 0.23, Height = 0.14, Text = kpis[i][0], FontSize = 44, Bold = true, TextColorHex = theme.AccentHex, Alignment = SlideAlignment.Center });
            s3.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = cx + 0.02, Y = 0.56, Width = 0.23, Height = 0.07, Text = kpis[i][1], FontSize = 15, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
            s3.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = cx + 0.02, Y = 0.64, Width = 0.23, Height = 0.10, Text = kpis[i][2], FontSize = 11.5, TextColorHex = "#94A3B8", Alignment = SlideAlignment.Center });
        }
        deck.Slides.Add(s3);

        // Slide 4: Closing
        var s4 = new SlidePage
        {
            BackgroundHex = theme.BackgroundHex,
            Notes = "Press F5 anytime to enter fullscreen Presenter Mode, or export this deck straight to 16:9 PDF."
        };
        s4.Elements.Add(new SlideElement { Kind = SlideElementKind.Ellipse, X = 0.44, Y = 0.22, Width = 0.12, Height = 0.21, FillColorHex = "#134E4A", StrokeColorHex = theme.AccentHex, Text = "F", FontSize = 42, Bold = true, TextColorHex = theme.AccentHex, Alignment = SlideAlignment.Center });
        s4.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.10, Y = 0.49, Width = 0.80, Height = 0.12, Text = "Press F5 to Present", FontSize = 38, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
        s4.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.18, Y = 0.63, Width = 0.64, Height = 0.10, Text = "Save as standard .pptx, switch themes in one click, or export crisp 16:9 PDF handouts.", FontSize = 16.5, TextColorHex = theme.BodyHex, Alignment = SlideAlignment.Center });
        deck.Slides.Add(s4);

        return deck;
    }
}

public sealed class SlideDocumentSession : IDocumentSession
{
    private string? _filePath;
    private int _mutationVersion;
    private int _cleanMutationVersion;

    public SlideDocumentSession(SlideDeckModel model, string? filePath = null, string defaultTitle = "Untitled.pptx")
    {
        Model = model;
        if (Model.Slides.Count == 0) Model.Slides.Add(new SlidePage());
        _filePath = filePath;
        DefaultTitle = defaultTitle;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    public SlideDeckModel Model { get; }
    public string DefaultTitle { get; }
    public string SessionId { get; }
    public string ModuleId => SlideDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : DefaultTitle;
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }

    public event EventHandler? StateChanged;
    public event EventHandler? DeckChanged;

    public void ExecuteEdit(string description, Action mutate)
    {
        var before = Model.Slides.Select(s => s.Clone()).ToList();
        var beforeTheme = Model.ThemeName;
        var beforeTransition = Model.Transition;
        var beforeNums = Model.ShowSlideNumbers;
        var beforeFooter = Model.FooterText;
        var beforeMaster = Model.Master with { };
        mutate();
        var after = Model.Slides.Select(s => s.Clone()).ToList();
        var afterTheme = Model.ThemeName;
        var afterTransition = Model.Transition;
        var afterNums = Model.ShowSlideNumbers;
        var afterFooter = Model.FooterText;
        var afterMaster = Model.Master with { };

        if (_mutationVersion < _cleanMutationVersion)
            _cleanMutationVersion = int.MinValue;

        CommandHistory.Execute(new DelegateSlideCommand(
            description,
            () =>
            {
                Model.Slides.Clear();
                Model.Slides.AddRange(after.Select(s => s.Clone()));
                Model.ThemeName = afterTheme;
                Model.Transition = afterTransition;
                Model.ShowSlideNumbers = afterNums;
                Model.FooterText = afterFooter;
                Model.Master = afterMaster with { };
            },
            () =>
            {
                Model.Slides.Clear();
                Model.Slides.AddRange(before.Select(s => s.Clone()));
                Model.ThemeName = beforeTheme;
                Model.Transition = beforeTransition;
                Model.ShowSlideNumbers = beforeNums;
                Model.FooterText = beforeFooter;
                Model.Master = beforeMaster with { };
            }));
        _mutationVersion++;
        DeckChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public int ImportFromMarkdown(string markdown, bool replaceExisting = true)
    {
        var imported = MarkdownToSlidesImporter.BuildDeck(markdown, Model.ThemeName, Model.Title);
        if (imported.Slides.Count == 0) return 0;
        ExecuteEdit("Import Slides from Markdown", () =>
        {
            if (replaceExisting)
                Model.Slides.Clear();
            Model.Slides.AddRange(imported.Slides);
            Model.ShowSlideNumbers = imported.ShowSlideNumbers;
        });
        return imported.Slides.Count;
    }

    public int ReplaceAllText(string find, string replace, bool matchCase = false)
    {
        if (string.IsNullOrEmpty(find)) return 0;
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var count = 0;

        // Pre-count so we don't push a no-op undo command
        foreach (var s in Model.Slides)
        {
            foreach (var el in s.Elements)
            {
                if (!string.IsNullOrEmpty(el.Text) && el.Text.Contains(find, cmp)) count++;
                foreach (var row in el.TableRows)
                    foreach (var cell in row)
                        if (!string.IsNullOrEmpty(cell) && cell.Contains(find, cmp)) count++;
            }
        }
        if (count == 0) return 0;

        var totalReplacements = 0;
        ExecuteEdit($"Replace \"{find}\"", () =>
        {
            foreach (var s in Model.Slides)
            {
                foreach (var el in s.Elements)
                {
                    if (!string.IsNullOrEmpty(el.Text) && el.Text.Contains(find, cmp))
                    {
                        el.Text = el.Text.Replace(find, replace ?? string.Empty, cmp);
                        if (el.RichRuns.Count > 0)
                        {
                            for (var ri = 0; ri < el.RichRuns.Count; ri++)
                            {
                                var run = el.RichRuns[ri];
                                if (!string.IsNullOrEmpty(run.Text) && run.Text.Contains(find, cmp))
                                    el.RichRuns[ri] = run with { Text = run.Text.Replace(find, replace ?? string.Empty, cmp) };
                            }
                        }
                        totalReplacements++;
                    }
                    foreach (var row in el.TableRows)
                    {
                        for (var c = 0; c < row.Count; c++)
                        {
                            if (!string.IsNullOrEmpty(row[c]) && row[c].Contains(find, cmp))
                            {
                                row[c] = row[c].Replace(find, replace ?? string.Empty, cmp);
                                totalReplacements++;
                            }
                        }
                    }
                }
            }
        });
        return totalReplacements;
    }

    public void MarkDirtyOnly()
    {
        if (_mutationVersion == _cleanMutationVersion) _mutationVersion++;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyMutatedWithoutUndo()
    {
        _mutationVersion++;
        DeckChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (!CommandHistory.Undo()) return false;
        _mutationVersion--;
        DeckChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CommandHistory.Redo()) return false;
        _mutationVersion++;
        DeckChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path set. Use Save As first.");
        return SaveAsAsync(_filePath, cancellationToken);
    }

    public Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateDeckSnapshot();
        var fullDest = Path.GetFullPath(snapshotPath);
        return Task.Run(() =>
        {
            PptxSerializer.Save(snapshot, fullDest);
            return true;
        }, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var savedVersion = _mutationVersion;
        var snapshot = new SlideDeckModel
        {
            Title = Path.GetFileNameWithoutExtension(fullDest),
            ThemeName = Model.ThemeName,
            Transition = Model.Transition,
            ShowSlideNumbers = Model.ShowSlideNumbers,
            FooterText = Model.FooterText,
            Master = Model.Master with { }
        };
        snapshot.Slides.AddRange(Model.Slides.Select(s => s.Clone()));

        return Task.Run(() =>
        {
            PptxSerializer.Save(snapshot, fullDest);
            Model.Title = snapshot.Title;
            _filePath = fullDest;
            _cleanMutationVersion = savedVersion;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    public Task ExportPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateDeckSnapshot();
        var docTitle = Path.GetFileNameWithoutExtension(Title);
        return Task.Run(() => SlidesToPdfConverter.ExportToPdf(snapshot, docTitle, destinationPath, cancellationToken), cancellationToken);
    }

    public Task ExportHandoutsPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateDeckSnapshot();
        var docTitle = Path.GetFileNameWithoutExtension(Title);
        return Task.Run(() => SlidesToPdfConverter.ExportHandoutsToPdf(snapshot, docTitle, destinationPath, cancellationToken), cancellationToken);
    }

    private SlideDeckModel CreateDeckSnapshot()
    {
        var snapshot = new SlideDeckModel
        {
            Title = Model.Title,
            ThemeName = Model.ThemeName,
            Transition = Model.Transition,
            ShowSlideNumbers = Model.ShowSlideNumbers,
            FooterText = Model.FooterText,
            Master = Model.Master with { }
        };
        snapshot.Slides.AddRange(Model.Slides.Select(s => s.Clone()));
        return snapshot;
    }

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_print_{Guid.NewGuid():N}.pdf");
        await ExportPdfAsync(tempPdf, cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class DelegateSlideCommand(string description, Action exec, Action undo) : IUndoableCommand
    {
        private bool _first = true;
        public string Description { get; } = description;
        public void Execute() { if (_first) { _first = false; return; } exec(); }
        public void Undo() => undo();
    }
}

public sealed class SlideDocumentModule : IDocumentModule
{
    public const string Id = "folio.slides";
    private static readonly string[] Extensions = [".pptx"];

    public string ModuleId => Id;
    public string DisplayName => "Slides";
    public string Description => "Widescreen 16:9 presentation studio with themes, shapes, images, speaker notes, presenter mode, .pptx, and PDF export.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var fullPath = Path.GetFullPath(filePath);
            return new SlideDocumentSession(PptxSerializer.Load(fullPath), fullPath);
        }, cancellationToken);
    }

    public static SlideDocumentSession CreateNew(bool withSample = false)
    {
        if (withSample)
            return new SlideDocumentSession(SampleDeckFactory.CreateSamplePitchDeck(), defaultTitle: "Folio Suite Pitch.pptx");

        var theme = SlideThemePalette.Get("Midnight");
        var deck = new SlideDeckModel { ThemeName = theme.Name };
        var slide = new SlidePage { BackgroundHex = theme.BackgroundHex };
        slide.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.1, Y = 0.34, Width = 0.8, Height = 0.16, Text = "Click to add title", FontSize = 42, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
        slide.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.16, Y = 0.54, Width = 0.68, Height = 0.10, Text = "Click to add subtitle", FontSize = 19, TextColorHex = theme.BodyHex, Alignment = SlideAlignment.Center });
        deck.Slides.Add(slide);
        return new SlideDocumentSession(deck);
    }
}
