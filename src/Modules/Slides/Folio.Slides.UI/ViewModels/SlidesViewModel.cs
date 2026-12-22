using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Slides.Core.Models;
using Folio.Slides.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Slides.UI.ViewModels;

public sealed record SlideThumbnailItem(int Index, string NumberLabel, SlidePage Slide, bool IsActive, int Version);

public sealed partial class SlidesViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly SlideDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private bool _syncing;

    public static IReadOnlyList<string> ThemeNames { get; } = SlideThemePalette.All.Select(t => t.Name).ToList();
    public static IReadOnlyList<double> FontSizeOptions { get; } = [11, 13.5, 16, 19, 22, 26, 32, 38, 44, 48, 60];
    public static IReadOnlyList<string> TransitionOptions { get; } = ["Fade", "Slide", "None"];

    [ObservableProperty]
    private string _selectedTransition = "Fade";

    [ObservableProperty]
    private SlidePage? _activeSlide;

    [ObservableProperty]
    private int _activeSlideIndex;

    [ObservableProperty]
    private int _renderVersion;

    [ObservableProperty]
    private string? _selectedElementId;

    [ObservableProperty]
    private bool _hasSelectedElement;

    [ObservableProperty]
    private bool _isSelectedTextCapable;

    [ObservableProperty]
    private string _selectedElementText = string.Empty;

    [ObservableProperty]
    private double _selectedFontSize = 22;

    [ObservableProperty]
    private bool _isSelectedBold;

    [ObservableProperty]
    private bool _isSelectedItalic;

    [ObservableProperty]
    private string _selectedTheme = "Midnight";

    [ObservableProperty]
    private string _speakerNotes = string.Empty;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    public SlidesViewModel(
        SlideDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _selectedTheme = session.Model.ThemeName;
        _selectedTransition = session.Model.Transition.ToString();

        _session.DeckChanged += OnSessionDeckChanged;
        _session.StateChanged += OnSessionStateChanged;

        RefreshFromSession();
    }

    public SlideDeckModel Deck => _session.Model;
    public ObservableCollection<SlideThumbnailItem> Thumbnails { get; } = [];
    public bool IsDirty => _session.IsDirty;
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public bool CanDeleteSlide => _session.Model.Slides.Count > 1;

    public event EventHandler? PresentRequested;

    private SlideElement? FindSelectedElement()
        => ActiveSlide?.Elements.FirstOrDefault(e => e.Id == SelectedElementId);

    private void RefreshFromSession()
    {
        _syncing = true;
        try
        {
            if (_session.Model.Slides.Count == 0)
                _session.Model.Slides.Add(new SlidePage());

            ActiveSlideIndex = Math.Clamp(ActiveSlideIndex, 0, _session.Model.Slides.Count - 1);
            ActiveSlide = _session.Model.Slides[ActiveSlideIndex];
            SpeakerNotes = ActiveSlide.Notes;
            SelectedTheme = ThemeNames.Contains(_session.Model.ThemeName) ? _session.Model.ThemeName : "Midnight";

            RenderVersion++;
            Thumbnails.Clear();
            for (var i = 0; i < _session.Model.Slides.Count; i++)
            {
                Thumbnails.Add(new SlideThumbnailItem(
                    i,
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    _session.Model.Slides[i],
                    i == ActiveSlideIndex,
                    RenderVersion));
            }

            SyncSelectedElementUi();
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Slide {ActiveSlideIndex + 1} / {_session.Model.Slides.Count}");
            OnPropertyChanged(nameof(CanDeleteSlide));
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncSelectedElementUi()
    {
        var el = FindSelectedElement();
        HasSelectedElement = el is not null;
        IsSelectedTextCapable = el is not null && el.Kind != SlideElementKind.Image;
        SelectedElementText = el?.Text ?? string.Empty;
        SelectedFontSize = el?.FontSize ?? 22;
        IsSelectedBold = el?.Bold == true;
        IsSelectedItalic = el?.Italic == true;
    }

    public void SelectSlide(int index)
    {
        if (index < 0 || index >= _session.Model.Slides.Count || index == ActiveSlideIndex) return;
        ActiveSlideIndex = index;
        SelectedElementId = null;
        RefreshFromSession();
    }

    public void SelectElement(SlideElement? element)
    {
        _syncing = true;
        SelectedElementId = element?.Id;
        SyncSelectedElementUi();
        _syncing = false;
    }

    public void CommitElementTransform(SlideElement element, double x, double y, double w, double h)
    {
        var id = element.Id;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Move/Resize Element", () =>
        {
            var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
            if (target is null) return;
            target.X = x; target.Y = y; target.Width = w; target.Height = h;
        });
    }

    public void CommitElementText(SlideElement element, string nextText)
    {
        if (string.Equals(element.Text, nextText, StringComparison.Ordinal)) return;
        var id = element.Id;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Edit Text", () =>
        {
            var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
            if (target is not null) target.Text = nextText;
        });
    }

    partial void OnSelectedElementTextChanged(string value)
    {
        if (_syncing) return;
        var el = FindSelectedElement();
        if (el is null) return;
        el.Text = value ?? string.Empty;
        _session.NotifyMutatedWithoutUndo();
    }

    partial void OnSelectedFontSizeChanged(double value)
    {
        if (_syncing || value < 6) return;
        MutateSelected("Font Size", e => e.FontSize = value);
    }

    partial void OnSpeakerNotesChanged(string value)
    {
        if (_syncing || ActiveSlide is null) return;
        ActiveSlide.Notes = value ?? string.Empty;
        _session.MarkDirtyOnly();
    }

    partial void OnSelectedThemeChanged(string value)
    {
        if (_syncing || string.IsNullOrWhiteSpace(value)) return;
        var palette = SlideThemePalette.Get(value);
        _session.ExecuteEdit($"Apply {palette.Name} Theme", () =>
        {
            _session.Model.ThemeName = palette.Name;
            foreach (var slide in _session.Model.Slides)
            {
                slide.BackgroundHex = palette.BackgroundHex;
                foreach (var el in slide.Elements)
                {
                    if (el.Kind == SlideElementKind.Text)
                        el.TextColorHex = el.Bold && el.FontSize >= 24 ? palette.TitleHex : palette.BodyHex;
                    else if (el.Kind == SlideElementKind.Rectangle && el.Height > 0.05)
                        el.FillColorHex = palette.SurfaceHex;
                }
            }
        });
    }

    private void MutateSelected(string desc, Action<SlideElement> fn)
    {
        var id = SelectedElementId;
        if (string.IsNullOrEmpty(id)) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit(desc, () =>
        {
            var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
            if (target is not null) fn(target);
        });
    }

    partial void OnSelectedTransitionChanged(string value)
    {
        if (_syncing || !Enum.TryParse<SlideTransitionKind>(value, true, out var parsed)) return;
        _session.Model.Transition = parsed;
        _session.MarkDirtyOnly();
    }

    [RelayCommand]
    public void AlignElement(string edge) => MutateSelected($"Align {edge}", e =>
    {
        switch (edge)
        {
            case "Left": e.X = 0.06; break;
            case "CenterH": e.X = Math.Clamp((1.0 - e.Width) / 2.0, 0, 1.0 - e.Width); break;
            case "Right": e.X = Math.Max(0, 0.94 - e.Width); break;
            case "Top": e.Y = 0.08; break;
            case "CenterV": e.Y = Math.Clamp((1.0 - e.Height) / 2.0, 0, 1.0 - e.Height); break;
            case "Bottom": e.Y = Math.Max(0, 0.92 - e.Height); break;
        }
    });

    [RelayCommand]
    public void AddTable()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = new SlideElement
        {
            Kind = SlideElementKind.Table,
            X = 0.10,
            Y = 0.30,
            Width = 0.80,
            Height = 0.42,
            FontSize = 14,
            TextColorHex = theme.TitleHex,
            FillColorHex = theme.SurfaceHex,
            StrokeColorHex = theme.AccentHex,
            TableRows =
            [
                ["Metric", "Q1", "Q2", "Target"],
                ["Performance", "92%", "96%", "99%"],
                ["Coverage", "84%", "91%", "95%"],
                ["Cost Saved", "$12K", "$28K", "$45K"]
            ]
        };
        _session.ExecuteEdit("Insert Table", () => _session.Model.Slides[idx].Elements.Add(el));
        SelectedElementId = el.Id;
        RefreshFromSession();
    }

    [RelayCommand]
    public void AddSlideWithLayout(string layout)
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var insertAt = ActiveSlideIndex + 1;
        var page = SlideLayoutFactory.Create(layout, theme);
        _session.ExecuteEdit($"Add {layout} Slide", () => _session.Model.Slides.Insert(insertAt, page));
        ActiveSlideIndex = insertAt;
        SelectedElementId = null;
        RefreshFromSession();
    }

    [RelayCommand] public void ToggleBold() => MutateSelected("Toggle Bold", e => e.Bold = !e.Bold);
    [RelayCommand] public void ToggleItalic() => MutateSelected("Toggle Italic", e => e.Italic = !e.Italic);
    [RelayCommand] public void SetAlignment(string align) => MutateSelected("Align", e => e.Alignment = align switch { "Center" => SlideAlignment.Center, "Right" => SlideAlignment.Right, _ => SlideAlignment.Left });
    [RelayCommand] public void SetTextColor(string hex) => MutateSelected("Text Color", e => e.TextColorHex = hex);
    [RelayCommand] public void SetFillColor(string hex) => MutateSelected("Fill Color", e => e.FillColorHex = hex == "none" ? null : hex);

    [RelayCommand]
    public void AddText()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = new SlideElement { Kind = SlideElementKind.Text, X = 0.2, Y = 0.4, Width = 0.6, Height = 0.14, Text = "New text block", FontSize = 24, TextColorHex = theme.TitleHex };
        _session.ExecuteEdit("Add Text", () => _session.Model.Slides[idx].Elements.Add(el));
        SelectedElementId = el.Id;
        RefreshFromSession();
    }

    [RelayCommand]
    public void AddRectangle()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.3, Y = 0.35, Width = 0.32, Height = 0.24, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, CornerRadius = 10, Text = "Card", FontSize = 18, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center };
        _session.ExecuteEdit("Add Box", () => _session.Model.Slides[idx].Elements.Add(el));
        SelectedElementId = el.Id;
        RefreshFromSession();
    }

    [RelayCommand]
    public void AddEllipse()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = new SlideElement { Kind = SlideElementKind.Ellipse, X = 0.42, Y = 0.36, Width = 0.16, Height = 0.28, FillColorHex = theme.AccentHex, TextColorHex = "#0F172A", Text = "", Alignment = SlideAlignment.Center };
        _session.ExecuteEdit("Add Circle", () => _session.Model.Slides[idx].Elements.Add(el));
        SelectedElementId = el.Id;
        RefreshFromSession();
    }

    [RelayCommand]
    public async Task AddImageAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var bytes = await File.ReadAllBytesAsync(path);
        var idx = ActiveSlideIndex;
        var el = new SlideElement { Kind = SlideElementKind.Image, X = 0.25, Y = 0.22, Width = 0.50, Height = 0.52, ImageBytes = bytes };
        _session.ExecuteEdit("Add Image", () => _session.Model.Slides[idx].Elements.Add(el));
        SelectedElementId = el.Id;
        RefreshFromSession();
    }

    [RelayCommand]
    public void BringForward()
    {
        var id = SelectedElementId;
        if (string.IsNullOrEmpty(id)) return;
        var slideIdx = ActiveSlideIndex;
        var list = _session.Model.Slides[slideIdx].Elements;
        var i = list.FindIndex(e => e.Id == id);
        if (i < 0 || i >= list.Count - 1) return;
        _session.ExecuteEdit("Bring Forward", () =>
        {
            var els = _session.Model.Slides[slideIdx].Elements;
            var cur = els.FindIndex(e => e.Id == id);
            if (cur >= 0 && cur < els.Count - 1)
                (els[cur], els[cur + 1]) = (els[cur + 1], els[cur]);
        });
    }

    [RelayCommand]
    public void SendBackward()
    {
        var id = SelectedElementId;
        if (string.IsNullOrEmpty(id)) return;
        var slideIdx = ActiveSlideIndex;
        var list = _session.Model.Slides[slideIdx].Elements;
        var i = list.FindIndex(e => e.Id == id);
        if (i <= 0) return;
        _session.ExecuteEdit("Send Backward", () =>
        {
            var els = _session.Model.Slides[slideIdx].Elements;
            var cur = els.FindIndex(e => e.Id == id);
            if (cur > 0)
                (els[cur], els[cur - 1]) = (els[cur - 1], els[cur]);
        });
    }

    [RelayCommand]
    public void DeleteSelectedElement()
    {
        var id = SelectedElementId;
        if (string.IsNullOrEmpty(id)) return;
        var idx = ActiveSlideIndex;
        SelectedElementId = null;
        _session.ExecuteEdit("Delete Element", () => _session.Model.Slides[idx].Elements.RemoveAll(e => e.Id == id));
    }

    [RelayCommand]
    public void AddSlide()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var insertAt = ActiveSlideIndex + 1;
        var page = new SlidePage { BackgroundHex = theme.BackgroundHex };
        page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.12, Width = 0.84, Height = 0.12, Text = "Slide Title", FontSize = 34, Bold = true, TextColorHex = theme.TitleHex });
        page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.28, Width = 0.84, Height = 0.52, Text = "Double-click any text to edit, or drag to reposition.", FontSize = 18, TextColorHex = theme.BodyHex });
        _session.ExecuteEdit("Add Slide", () => _session.Model.Slides.Insert(insertAt, page));
        ActiveSlideIndex = insertAt;
        SelectedElementId = null;
        RefreshFromSession();
    }

    [RelayCommand]
    public void DuplicateSlide()
    {
        if (ActiveSlide is null) return;
        var insertAt = ActiveSlideIndex + 1;
        var copy = ActiveSlide.Clone(newIds: true);
        _session.ExecuteEdit("Duplicate Slide", () => _session.Model.Slides.Insert(insertAt, copy));
        ActiveSlideIndex = insertAt;
        SelectedElementId = null;
        RefreshFromSession();
    }

    [RelayCommand]
    public void DeleteSlide()
    {
        if (_session.Model.Slides.Count <= 1) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Delete Slide", () => _session.Model.Slides.RemoveAt(idx));
        ActiveSlideIndex = Math.Max(0, idx - 1);
        SelectedElementId = null;
        RefreshFromSession();
    }

    [RelayCommand]
    public void MoveSlideUp()
    {
        if (ActiveSlideIndex <= 0) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Move Slide Up", () =>
        {
            var s = _session.Model.Slides[idx];
            _session.Model.Slides.RemoveAt(idx);
            _session.Model.Slides.Insert(idx - 1, s);
        });
        ActiveSlideIndex = idx - 1;
        RefreshFromSession();
    }

    [RelayCommand]
    public void MoveSlideDown()
    {
        if (ActiveSlideIndex >= _session.Model.Slides.Count - 1) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Move Slide Down", () =>
        {
            var s = _session.Model.Slides[idx];
            _session.Model.Slides.RemoveAt(idx);
            _session.Model.Slides.Insert(idx + 1, s);
        });
        ActiveSlideIndex = idx + 1;
        RefreshFromSession();
    }

    [RelayCommand] public void Undo() => _session.Undo();
    [RelayCommand] public void Redo() => _session.Redo();
    [RelayCommand] public void Present() => PresentRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.FilePath)) { await SaveAsAsync(); return; }
        await _session.SaveAsync();
    }

    [RelayCommand]
    public async Task SaveAsAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".pptx");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
    }

    [RelayCommand]
    public async Task ExportPdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportPdfAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    private void OnSessionDeckChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshFromSession);
    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        });
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("slides.present", "Slides: Start Presentation", "Slides", "F5", _ => { Present(); return Task.CompletedTask; }),
        new("slides.add", "Slides: New Slide", "Slides", null, _ => { AddSlide(); return Task.CompletedTask; }),
        new("slides.text", "Slides: Insert Text Box", "Slides", null, _ => { AddText(); return Task.CompletedTask; }),
        new("slides.box", "Slides: Insert Card / Shape", "Slides", null, _ => { AddRectangle(); return Task.CompletedTask; }),
        new("slides.table", "Slides: Insert Table", "Slides", null, _ => { AddTable(); return Task.CompletedTask; }),
        new("slides.bringForward", "Slides: Bring Element Forward", "Slides", null, _ => { BringForward(); return Task.CompletedTask; }),
        new("slides.sendBackward", "Slides: Send Element Backward", "Slides", null, _ => { SendBackward(); return Task.CompletedTask; }),
        new("slides.exportPdf", "Export Presentation to PDF...", "Slides", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.DeckChanged -= OnSessionDeckChanged;
        _session.StateChanged -= OnSessionStateChanged;
    }
}
