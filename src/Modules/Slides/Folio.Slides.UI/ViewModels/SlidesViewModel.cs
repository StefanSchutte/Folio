using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Slides.Core.Models;
using Folio.Slides.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Slides.UI.ViewModels;

public sealed record SlideThumbnailItem(int Index, string NumberLabel, SlidePage Slide, bool IsActive, int Version, string RehearsedLabel = "", int CommentCount = 0)
{
    public bool HasRehearsedLabel => !string.IsNullOrEmpty(RehearsedLabel);
    public bool HasComments => CommentCount > 0;
}

public sealed partial class SlidesViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly SlideDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private readonly HashSet<string> _multiSelectedIds = new(StringComparer.Ordinal);
    private List<SlideElement> _clipboardElements = [];
    private string? _inspectorTextBeforeEdit;
    private List<SlideTextRun>? _inspectorRichRunsBeforeEdit;
    private (double Radius, double Opacity, double Rotation)? _slidersBeforeDrag;
    private bool _syncing;

    public static IReadOnlyList<string> ThemeNames { get; } = SlideThemePalette.All.Select(t => t.Name).ToList();
    public static IReadOnlyList<double> FontSizeOptions { get; } = [11, 13.5, 16, 19, 22, 26, 32, 38, 44, 48, 60];
    public static IReadOnlyList<string> FontFamilyOptions { get; } = ["Segoe UI", "Georgia", "Consolas", "Arial", "Calibri"];
    public static IReadOnlyList<string> TransitionOptions { get; } = ["Fade", "Slide", "Zoom", "Morph", "None"];
    public static IReadOnlyList<string> ChartKindOptions { get; } = ["Bar", "StackedBar", "Line", "Pie", "Donut"];

    [ObservableProperty]
    private string _selectedChartKind = "Bar";

    [ObservableProperty]
    private bool _isSlideSorterOpen;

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
    private IReadOnlyCollection<string>? _multiSelectedSnapshot;

    [ObservableProperty]
    private bool _hasSelectedElement;

    [ObservableProperty]
    private bool _hasMultiSelection;

    [ObservableProperty]
    private bool _isSelectedTextCapable;

    [ObservableProperty]
    private bool _isSelectedTable;

    [ObservableProperty]
    private bool _isSelectedChart;

    [ObservableProperty]
    private string _selectedElementText = string.Empty;

    [ObservableProperty]
    private string _selectedChartDataText = string.Empty;

    [ObservableProperty]
    private string _selectedFontFamily = "Segoe UI";

    [ObservableProperty]
    private double _selectedFontSize = 22;

    [ObservableProperty]
    private bool _isSelectedBold;

    [ObservableProperty]
    private bool _isSelectedItalic;

    [ObservableProperty]
    private bool _isSelectedUnderline;

    [ObservableProperty]
    private double _selectedCornerRadius = 10;

    [ObservableProperty]
    private double _selectedOpacity = 1.0;

    [ObservableProperty]
    private double _selectedRotation;

    [ObservableProperty]
    private int _selectedAnimationOrder;

    [ObservableProperty]
    private string _selectedTheme = "Midnight";

    [ObservableProperty]
    private string _activeSlideBackgroundHex = "#0F172A";

    [ObservableProperty]
    private bool _showSlideNumbers;

    [ObservableProperty]
    private string _footerText = string.Empty;

    [ObservableProperty]
    private string? _activeSlideNumberLabel;

    [ObservableProperty]
    private string _speakerNotes = string.Empty;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private bool _isFindOpen;

    [ObservableProperty]
    private string _findQuery = string.Empty;

    [ObservableProperty]
    private string _replaceQuery = string.Empty;

    [ObservableProperty]
    private string _findStatus = string.Empty;

    [ObservableProperty]
    private string _newCommentText = string.Empty;

    [ObservableProperty]
    private string _activeSlideRehearsedLabel = string.Empty;

    [ObservableProperty]
    private string _commentsHeaderLabel = "COMMENTS (0)";

    public ObservableCollection<SlideComment> ActiveSlideComments { get; } = [];

    public event EventHandler<string>? ExportSlidesPngRequested;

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
        _showSlideNumbers = session.Model.ShowSlideNumbers;
        _footerText = session.Model.FooterText;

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

    public event EventHandler<bool>? PresentRequested;

    private SlideElement? FindSelectedElement()
        => ActiveSlide?.Elements.FirstOrDefault(e => e.Id == SelectedElementId);

    private List<SlideElement> GetSelectedElements()
    {
        if (ActiveSlide is null) return [];
        if (_multiSelectedIds.Count > 0)
            return ActiveSlide.Elements.Where(e => _multiSelectedIds.Contains(e.Id)).ToList();
        var single = FindSelectedElement();
        return single is not null ? [single] : [];
    }

    private void RefreshFromSession()
    {
        _syncing = true;
        try
        {
            if (_session.Model.Slides.Count == 0)
                _session.Model.Slides.Add(new SlidePage());

            ActiveSlideIndex = Math.Clamp(ActiveSlideIndex, 0, _session.Model.Slides.Count - 1);
            ActiveSlide = _session.Model.Slides[ActiveSlideIndex];
            ActiveSlideBackgroundHex = ActiveSlide.BackgroundHex;
            SpeakerNotes = ActiveSlide.Notes;
            SelectedTheme = ThemeNames.Contains(_session.Model.ThemeName) ? _session.Model.ThemeName : "Midnight";
            SelectedTransition = _session.Model.Transition.ToString();
            ShowSlideNumbers = _session.Model.ShowSlideNumbers;
            FooterText = _session.Model.FooterText;
            ActiveSlideNumberLabel = ShowSlideNumbers
                ? string.Create(CultureInfo.InvariantCulture, $"{ActiveSlideIndex + 1} / {_session.Model.Slides.Count}")
                : null;

            // Prune stale multi-selection IDs
            var validIds = ActiveSlide.Elements.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            _multiSelectedIds.RemoveWhere(id => !validIds.Contains(id));
            if (SelectedElementId is not null && !validIds.Contains(SelectedElementId))
                SelectedElementId = null;

            RenderVersion++;
            Thumbnails.Clear();
            for (var i = 0; i < _session.Model.Slides.Count; i++)
            {
                var s = _session.Model.Slides[i];
                var rLabel = s.RehearsedSeconds >= 0.5
                    ? string.Create(CultureInfo.InvariantCulture, $"{TimeSpan.FromSeconds(s.RehearsedSeconds):m\\:ss}")
                    : string.Empty;
                Thumbnails.Add(new SlideThumbnailItem(
                    i,
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    s,
                    i == ActiveSlideIndex,
                    RenderVersion,
                    rLabel,
                    s.Comments.Count(c => !c.Resolved)));
            }

            ActiveSlideComments.Clear();
            foreach (var c in ActiveSlide.Comments) ActiveSlideComments.Add(c);
            CommentsHeaderLabel = string.Create(CultureInfo.InvariantCulture, $"SLIDE COMMENTS ({ActiveSlide.Comments.Count})");
            ActiveSlideRehearsedLabel = ActiveSlide.RehearsedSeconds >= 0.5
                ? string.Create(CultureInfo.InvariantCulture, $"Rehearsed: {TimeSpan.FromSeconds(ActiveSlide.RehearsedSeconds):m\\:ss}")
                : "Not rehearsed yet (press F5)";

            SyncSelectedElementUi();
            var totalRehearsed = _session.Model.Slides.Sum(s => s.RehearsedSeconds);
            var timeSuffix = totalRehearsed >= 0.5
                ? string.Create(CultureInfo.InvariantCulture, $" · {TimeSpan.FromSeconds(totalRehearsed):m\\:ss}")
                : string.Empty;
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Slide {ActiveSlideIndex + 1} / {_session.Model.Slides.Count}{timeSuffix}");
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
        HasMultiSelection = _multiSelectedIds.Count > 1;
        MultiSelectedSnapshot = _multiSelectedIds.ToArray();
        IsSelectedTable = el is { Kind: SlideElementKind.Table };
        IsSelectedChart = el is { Kind: SlideElementKind.Chart };
        IsSelectedTextCapable = el is not null && el.Kind is not (SlideElementKind.Image or SlideElementKind.Table or SlideElementKind.Chart);
        SelectedElementText = el?.Text ?? string.Empty;
        _inspectorTextBeforeEdit = SelectedElementText;
        _inspectorRichRunsBeforeEdit = el?.RichRuns is { Count: > 0 } ? el.RichRuns.Select(r => r with { }).ToList() : null;
        SelectedFontFamily = el?.FontFamily is { Length: > 0 } ff && FontFamilyOptions.Contains(ff) ? ff : "Segoe UI";
        SelectedFontSize = el?.FontSize ?? 22;
        IsSelectedBold = el?.Bold == true;
        IsSelectedItalic = el?.Italic == true;
        IsSelectedUnderline = el?.Underline == true;
        SelectedCornerRadius = el?.CornerRadius ?? 10;
        SelectedOpacity = el?.Opacity ?? 1.0;
        SelectedRotation = el?.RotationDegrees ?? 0;
        _slidersBeforeDrag = el is not null ? (el.CornerRadius, el.Opacity, el.RotationDegrees) : null;
        SelectedAnimationOrder = el?.AnimationOrder ?? 0;
        SelectedChartKind = el is { Kind: SlideElementKind.Chart } ? el.ChartKind.ToString() : "Bar";
        if (el is { Kind: SlideElementKind.Chart })
        {
            if (el.ChartSeries.Count > 1)
            {
                var header = "Category, " + string.Join(", ", el.ChartSeries.Select(s => s.Name));
                var rows = new List<string> { header };
                var count = Math.Max(el.ChartData.Count, el.ChartSeries[0].Values.Count);
                for (var i = 0; i < count; i++)
                {
                    var cat = i < el.ChartData.Count ? el.ChartData[i].Label : $"Item {i + 1}";
                    var vals = el.ChartSeries.Select(s => i < s.Values.Count ? s.Values[i].ToString("0.##", CultureInfo.InvariantCulture) : "0");
                    rows.Add($"{cat}, {string.Join(", ", vals)}");
                }
                SelectedChartDataText = string.Join("\n", rows);
            }
            else
            {
                SelectedChartDataText = string.Join("\n", el.ChartData.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Label}, {d.Value}")));
            }
        }
        else
        {
            SelectedChartDataText = string.Empty;
        }
    }

    public void SelectSlide(int index)
    {
        if (index < 0 || index >= _session.Model.Slides.Count || index == ActiveSlideIndex) return;
        ActiveSlideIndex = index;
        SelectedElementId = null;
        _multiSelectedIds.Clear();
        RefreshFromSession();
    }

    public void SelectElement(SlideElement? element, bool additive = false)
    {
        _syncing = true;
        if (element is null)
        {
            SelectedElementId = null;
            _multiSelectedIds.Clear();
        }
        else if (additive)
        {
            if (!_multiSelectedIds.Add(element.Id))
                _multiSelectedIds.Remove(element.Id);
            if (!string.IsNullOrEmpty(SelectedElementId))
                _multiSelectedIds.Add(SelectedElementId);
            SelectedElementId = element.Id;
        }
        else
        {
            _multiSelectedIds.Clear();
            _multiSelectedIds.Add(element.Id);
            SelectedElementId = element.Id;
        }
        SyncSelectedElementUi();
        _syncing = false;
    }

    public void CommitElementTransform(SlideElement element, double x, double y, double w, double h, double rotation)
    {
        var id = element.Id;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Transform Element", () =>
        {
            var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
            if (target is null) return;
            target.X = x; target.Y = y; target.Width = w; target.Height = h; target.RotationDegrees = rotation;
        });
    }

    public void CommitMultiElementMove(IReadOnlyList<(SlideElement Element, double X, double Y)> moves)
    {
        if (moves.Count == 0) return;
        var idx = ActiveSlideIndex;
        var lookup = moves.ToDictionary(m => m.Element.Id, m => (m.X, m.Y), StringComparer.Ordinal);
        _session.ExecuteEdit("Move Elements", () =>
        {
            foreach (var target in _session.Model.Slides[idx].Elements)
            {
                if (lookup.TryGetValue(target.Id, out var pos))
                {
                    target.X = pos.X;
                    target.Y = pos.Y;
                }
            }
        });
    }

    public void ApplyRehearsalTimings(double[] timings)
    {
        if (timings.Length == 0) return;
        var changed = false;
        for (var i = 0; i < Math.Min(timings.Length, _session.Model.Slides.Count); i++)
        {
            if (Math.Abs(_session.Model.Slides[i].RehearsedSeconds - timings[i]) > 0.1)
            {
                _session.Model.Slides[i].RehearsedSeconds = timings[i];
                changed = true;
            }
        }
        if (changed)
        {
            _session.MarkDirtyOnly();
            RefreshFromSession();
        }
    }

    public void CommitElementText(SlideElement element, string nextText)
    {
        if (string.Equals(element.Text, nextText, StringComparison.Ordinal)) return;
        var id = element.Id;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Edit Text", () =>
        {
            var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
            if (target is not null)
            {
                target.Text = nextText;
                target.RichRuns.Clear();
            }
        });
    }

    public void CommitTableCell(SlideElement element, int row, int col, string nextText)
    {
        if (row < 0 || col < 0 || row >= element.TableRows.Count) return;
        var prev = col < element.TableRows[row].Count ? element.TableRows[row][col] : string.Empty;
        if (string.Equals(prev, nextText, StringComparison.Ordinal)) return;
        var id = element.Id;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Edit Table Cell", () =>
        {
            var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
            if (target is null || row >= target.TableRows.Count) return;
            while (target.TableRows[row].Count <= col) target.TableRows[row].Add(string.Empty);
            target.TableRows[row][col] = nextText;
        });
    }

    partial void OnSelectedElementTextChanged(string value)
    {
        if (_syncing) return;
        var el = FindSelectedElement();
        if (el is null) return;
        // Live canvas preview without rebuilding thumbnails on every keystroke; undo is committed on LostFocus.
        el.Text = value ?? string.Empty;
        el.RichRuns.Clear();
        RenderVersion++;
    }

    public void CommitInspectorText()
    {
        var el = FindSelectedElement();
        if (el is null) return;
        var next = SelectedElementText ?? string.Empty;
        if (string.Equals(_inspectorTextBeforeEdit, next, StringComparison.Ordinal)) return;
        var prev = _inspectorTextBeforeEdit ?? string.Empty;
        el.Text = prev; // restore briefly so ExecuteEdit captures clean before->after undo snapshot
        el.RichRuns.Clear();
        if (_inspectorRichRunsBeforeEdit is { Count: > 0 })
            el.RichRuns.AddRange(_inspectorRichRunsBeforeEdit.Select(r => r with { }));
        CommitElementText(el, next);
        _inspectorTextBeforeEdit = next;
        _inspectorRichRunsBeforeEdit = null;
    }

    partial void OnSelectedChartKindChanged(string value)
    {
        if (_syncing || !Enum.TryParse<SlideChartKind>(value, true, out var parsed)) return;
        MutateSelected("Chart Type", e => { if (e.Kind == SlideElementKind.Chart) e.ChartKind = parsed; });
    }

    [RelayCommand]
    public void ToggleSlideSorter() => IsSlideSorterOpen = !IsSlideSorterOpen;

    public void SelectSlideFromSorter(int index)
    {
        SelectSlide(index);
        IsSlideSorterOpen = false;
    }

    [RelayCommand]
    public void MoveSlideAtLeft(int index)
    {
        if (index <= 0 || index >= _session.Model.Slides.Count) return;
        _session.ExecuteEdit("Move Slide Left", () =>
        {
            var s = _session.Model.Slides[index];
            _session.Model.Slides.RemoveAt(index);
            _session.Model.Slides.Insert(index - 1, s);
        });
        ActiveSlideIndex = index - 1;
        RefreshFromSession();
    }

    [RelayCommand]
    public void MoveSlideAtRight(int index)
    {
        if (index < 0 || index >= _session.Model.Slides.Count - 1) return;
        _session.ExecuteEdit("Move Slide Right", () =>
        {
            var s = _session.Model.Slides[index];
            _session.Model.Slides.RemoveAt(index);
            _session.Model.Slides.Insert(index + 1, s);
        });
        ActiveSlideIndex = index + 1;
        RefreshFromSession();
    }

    [RelayCommand]
    public void DuplicateSlideAt(int index)
    {
        if (index < 0 || index >= _session.Model.Slides.Count) return;
        var copy = _session.Model.Slides[index].Clone(newIds: true);
        _session.ExecuteEdit("Duplicate Slide", () => _session.Model.Slides.Insert(index + 1, copy));
        ActiveSlideIndex = index + 1;
        RefreshFromSession();
    }

    [RelayCommand]
    public void DeleteSlideAt(int index)
    {
        if (_session.Model.Slides.Count <= 1 || index < 0 || index >= _session.Model.Slides.Count) return;
        _session.ExecuteEdit("Delete Slide", () => _session.Model.Slides.RemoveAt(index));
        ActiveSlideIndex = Math.Clamp(index - 1, 0, _session.Model.Slides.Count - 1);
        RefreshFromSession();
    }

    [RelayCommand]
    public void InsertInlineSpan(string? kind)
    {
        var el = FindSelectedElement();
        if (el is null || !IsSelectedTextCapable) return;
        var snippet = kind switch
        {
            "Bold" => " **bold**",
            "Italic" => " *italic*",
            "Accent" => " [#2DD4BF]highlight[/]",
            "Link" => " [Folio](https://github.com/StefanSchutte/Folio)",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(snippet)) return;
        MutateSelected($"Insert Inline {kind}", e =>
        {
            e.RichRuns.Clear();
            e.Text = (e.Text ?? string.Empty) + snippet;
        });
    }

    [RelayCommand]
    public void ApplyChartData()
    {
        var el = FindSelectedElement();
        if (el is not { Kind: SlideElementKind.Chart }) return;
        string[] palette = ["#2DD4BF", "#4F8CFF", "#A78BFA", "#F59E0B", "#34D399", "#F87171"];
        var lines = (SelectedChartDataText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return;

        var firstParts = lines[0].Split(',', StringSplitOptions.TrimEntries);
        var hasHeader = firstParts.Length >= 3 && !double.TryParse(firstParts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        var seriesNames = hasHeader ? firstParts[1..].ToList() : [];
        var startLine = hasHeader ? 1 : 0;

        var parsed = new List<SlideChartItem>();
        var multiValues = new List<List<double>>();
        for (var i = startLine; i < lines.Length; i++)
        {
            var parts = lines[i].Split(',', StringSplitOptions.TrimEntries);
            var label = parts.Length > 0 && !string.IsNullOrEmpty(parts[0]) ? parts[0] : $"S{i + 1}";
            var rowVals = new List<double>();
            for (var c = 1; c < parts.Length; c++)
                rowVals.Add(double.TryParse(parts[c], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0);
            if (rowVals.Count == 0) rowVals.Add(0);
            parsed.Add(new SlideChartItem(label, rowVals[0], palette[(i - startLine) % palette.Length]));
            multiValues.Add(rowVals);
        }
        if (parsed.Count == 0) return;

        var maxSeries = multiValues.Max(r => r.Count);
        var series = new List<SlideChartSeries>();
        if (maxSeries > 1)
        {
            for (var s = 0; s < maxSeries; s++)
            {
                var name = s < seriesNames.Count && !string.IsNullOrWhiteSpace(seriesNames[s]) ? seriesNames[s] : $"Series {s + 1}";
                var vals = multiValues.Select(r => s < r.Count ? r[s] : 0.0).ToList();
                series.Add(new SlideChartSeries(name, palette[s % palette.Length], vals));
            }
        }

        MutateSelected("Update Chart Data", e =>
        {
            e.ChartData = parsed;
            e.ChartSeries = series;
            e.Text = SelectedElementText;
        });
    }

    partial void OnSelectedFontFamilyChanged(string value)
    {
        if (_syncing || string.IsNullOrWhiteSpace(value)) return;
        MutateSelected("Font Family", e => e.FontFamily = value);
    }

    partial void OnSelectedFontSizeChanged(double value)
    {
        if (_syncing || value < 6) return;
        MutateSelected("Font Size", e => e.FontSize = value);
    }

    partial void OnSelectedCornerRadiusChanged(double value)
    {
        if (_syncing) return;
        var clamped = Math.Clamp(value, 0, 40);
        foreach (var el in GetSelectedElements()) el.CornerRadius = clamped;
        RenderVersion++;
    }

    partial void OnSelectedOpacityChanged(double value)
    {
        if (_syncing) return;
        var clamped = Math.Clamp(value, 0.1, 1.0);
        foreach (var el in GetSelectedElements()) el.Opacity = clamped;
        RenderVersion++;
    }

    partial void OnSelectedRotationChanged(double value)
    {
        if (_syncing) return;
        var clamped = Math.Clamp(value, -180, 180);
        foreach (var el in GetSelectedElements()) el.RotationDegrees = clamped;
        RenderVersion++;
    }

    public void CommitSliderEdits()
    {
        var el = FindSelectedElement();
        if (el is null || _slidersBeforeDrag is not { } before) return;
        var (nr, no, nrot) = (Math.Clamp(SelectedCornerRadius, 0, 40), Math.Clamp(SelectedOpacity, 0.1, 1.0), Math.Clamp(SelectedRotation, -180, 180));
        if (Math.Abs(nr - before.Radius) < 0.05 && Math.Abs(no - before.Opacity) < 0.005 && Math.Abs(nrot - before.Rotation) < 0.1)
            return;

        // Restore pre-drag state momentarily so ExecuteEdit records a clean single before->after undo step
        foreach (var item in GetSelectedElements())
        {
            item.CornerRadius = before.Radius;
            item.Opacity = before.Opacity;
            item.RotationDegrees = before.Rotation;
        }
        MutateSelected("Adjust Style", target =>
        {
            target.CornerRadius = nr;
            target.Opacity = no;
            target.RotationDegrees = nrot;
        });
        _slidersBeforeDrag = (nr, no, nrot);
    }

    partial void OnSelectedAnimationOrderChanged(int value)
    {
        if (_syncing) return;
        MutateSelected("Reveal Step", e => e.AnimationOrder = Math.Clamp(value, 0, 20));
    }

    partial void OnShowSlideNumbersChanged(bool value)
    {
        if (_syncing) return;
        _session.ExecuteEdit("Toggle Slide Numbers", () => _session.Model.ShowSlideNumbers = value);
    }

    partial void OnFooterTextChanged(string value)
    {
        if (_syncing) return;
        _session.Model.FooterText = value ?? string.Empty;
        _session.MarkDirtyOnly();
        RenderVersion++;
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
        var ids = _multiSelectedIds.Count > 0
            ? _multiSelectedIds.ToList()
            : (!string.IsNullOrEmpty(SelectedElementId) ? [SelectedElementId] : []);
        if (ids.Count == 0) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit(desc, () =>
        {
            foreach (var id in ids)
            {
                var target = _session.Model.Slides[idx].Elements.FirstOrDefault(e => e.Id == id);
                if (target is not null) fn(target);
            }
        });
    }

    partial void OnSelectedTransitionChanged(string value)
    {
        if (_syncing || !Enum.TryParse<SlideTransitionKind>(value, true, out var parsed)) return;
        _session.ExecuteEdit($"Transition: {parsed}", () => _session.Model.Transition = parsed);
    }

    [RelayCommand]
    public void SetSlideBackground(string hex)
    {
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Slide Background", () => _session.Model.Slides[idx].BackgroundHex = hex);
    }

    [RelayCommand]
    public void AlignElement(string edge)
    {
        var selected = GetSelectedElements();
        if (selected.Count == 0) return;
        var ids = selected.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var idx = ActiveSlideIndex;

        _session.ExecuteEdit($"Align {edge}", () =>
        {
            var targets = _session.Model.Slides[idx].Elements.Where(e => ids.Contains(e.Id)).ToList();
            if (targets.Count == 1)
            {
                var e = targets[0];
                switch (edge)
                {
                    case "Left": e.X = 0.06; break;
                    case "CenterH": e.X = Math.Clamp((1.0 - e.Width) / 2.0, 0, 1.0 - e.Width); break;
                    case "Right": e.X = Math.Max(0, 0.94 - e.Width); break;
                    case "Top": e.Y = 0.08; break;
                    case "CenterV": e.Y = Math.Clamp((1.0 - e.Height) / 2.0, 0, 1.0 - e.Height); break;
                    case "Bottom": e.Y = Math.Max(0, 0.92 - e.Height); break;
                }
            }
            else if (targets.Count > 1)
            {
                switch (edge)
                {
                    case "Left":
                        var minX = targets.Min(e => e.X);
                        foreach (var e in targets) e.X = minX;
                        break;
                    case "CenterH":
                        var avgCx = targets.Average(e => e.X + e.Width / 2);
                        foreach (var e in targets) e.X = Math.Clamp(avgCx - e.Width / 2, 0, 1 - e.Width);
                        break;
                    case "Right":
                        var maxR = targets.Max(e => e.X + e.Width);
                        foreach (var e in targets) e.X = Math.Max(0, maxR - e.Width);
                        break;
                    case "Top":
                        var minY = targets.Min(e => e.Y);
                        foreach (var e in targets) e.Y = minY;
                        break;
                    case "CenterV":
                        var avgCy = targets.Average(e => e.Y + e.Height / 2);
                        foreach (var e in targets) e.Y = Math.Clamp(avgCy - e.Height / 2, 0, 1 - e.Height);
                        break;
                    case "Bottom":
                        var maxB = targets.Max(e => e.Y + e.Height);
                        foreach (var e in targets) e.Y = Math.Max(0, maxB - e.Height);
                        break;
                }
            }
        });
    }

    [RelayCommand]
    public void DistributeElements(string axis)
    {
        var selected = GetSelectedElements();
        if (selected.Count < 3) return;
        var ids = selected.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit($"Distribute {axis}", () =>
        {
            var targets = _session.Model.Slides[idx].Elements.Where(e => ids.Contains(e.Id)).ToList();
            if (axis == "H")
            {
                targets.Sort((a, b) => a.X.CompareTo(b.X));
                var first = targets[0].X;
                var last = targets[^1].X + targets[^1].Width;
                var totalW = targets.Sum(e => e.Width);
                var gap = (last - first - totalW) / (targets.Count - 1);
                var cursor = first;
                foreach (var e in targets) { e.X = Math.Clamp(cursor, 0, 1 - e.Width); cursor += e.Width + gap; }
            }
            else
            {
                targets.Sort((a, b) => a.Y.CompareTo(b.Y));
                var first = targets[0].Y;
                var last = targets[^1].Y + targets[^1].Height;
                var totalH = targets.Sum(e => e.Height);
                var gap = (last - first - totalH) / (targets.Count - 1);
                var cursor = first;
                foreach (var e in targets) { e.Y = Math.Clamp(cursor, 0, 1 - e.Height); cursor += e.Height + gap; }
            }
        });
    }

    public void CopySelectedElements()
    {
        var sel = GetSelectedElements();
        if (sel.Count > 0)
            _clipboardElements = sel.Select(e => e.Clone(newId: true)).ToList();
    }

    public void PasteElements()
    {
        if (_clipboardElements.Count == 0) return;
        var idx = ActiveSlideIndex;
        var clones = _clipboardElements.Select(e =>
        {
            var c = e.Clone(newId: true);
            c.X = Math.Min(0.92, c.X + 0.03);
            c.Y = Math.Min(0.90, c.Y + 0.03);
            return c;
        }).ToList();
        _session.ExecuteEdit("Paste Elements", () => _session.Model.Slides[idx].Elements.AddRange(clones));
        _multiSelectedIds.Clear();
        foreach (var c in clones) _multiSelectedIds.Add(c.Id);
        SelectedElementId = clones[^1].Id;
        RefreshFromSession();
    }

    [RelayCommand]
    public void DuplicateSelectedElements()
    {
        CopySelectedElements();
        PasteElements();
    }

    public void NudgeSelected(double dx, double dy)
    {
        if (GetSelectedElements().Count == 0) return;
        MutateSelected("Nudge", e =>
        {
            e.X = Math.Clamp(e.X + dx, 0, Math.Max(0, 1.0 - e.Width));
            e.Y = Math.Clamp(e.Y + dy, 0, Math.Max(0, 1.0 - e.Height));
        });
    }

    [RelayCommand]
    public void AddTableRow() => MutateSelected("Add Table Row", e =>
    {
        if (e.Kind != SlideElementKind.Table) return;
        var cols = Math.Max(1, e.TableRows.Count > 0 ? e.TableRows[0].Count : 3);
        e.TableRows.Add(Enumerable.Repeat("—", cols).ToList());
    });

    [RelayCommand]
    public void RemoveTableRow() => MutateSelected("Remove Table Row", e =>
    {
        if (e.Kind == SlideElementKind.Table && e.TableRows.Count > 1)
            e.TableRows.RemoveAt(e.TableRows.Count - 1);
    });

    [RelayCommand]
    public void AddTableColumn() => MutateSelected("Add Table Column", e =>
    {
        if (e.Kind != SlideElementKind.Table) return;
        for (var r = 0; r < e.TableRows.Count; r++)
            e.TableRows[r].Add(r == 0 ? $"Col {e.TableRows[r].Count + 1}" : "—");
    });

    [RelayCommand]
    public void RemoveTableColumn() => MutateSelected("Remove Table Column", e =>
    {
        if (e.Kind != SlideElementKind.Table) return;
        if (e.TableRows.All(r => r.Count > 1))
            foreach (var r in e.TableRows) r.RemoveAt(r.Count - 1);
    });

    [RelayCommand]
    public void AddTable()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = new SlideElement
        {
            Kind = SlideElementKind.Table,
            X = 0.10, Y = 0.30, Width = 0.80, Height = 0.42,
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
        InsertAndSelect(idx, el, "Insert Table");
    }

    [RelayCommand]
    public void AddChart()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = new SlideElement
        {
            Kind = SlideElementKind.Chart,
            X = 0.12, Y = 0.24, Width = 0.76, Height = 0.56,
            Text = "Quarterly Growth",
            FontSize = 13,
            TextColorHex = theme.TitleHex,
            FillColorHex = theme.SurfaceHex,
            StrokeColorHex = "#334155",
            ChartData =
            [
                new("Q1", 42, "#2DD4BF"),
                new("Q2", 68, "#4F8CFF"),
                new("Q3", 84, "#A78BFA"),
                new("Q4", 112, "#F59E0B")
            ]
        };
        InsertAndSelect(idx, el, "Insert Chart");
    }

    [RelayCommand]
    public void InsertSmartArt(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind)) return;
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var shapes = SlideSmartArtFactory.Create(kind, theme);
        _session.ExecuteEdit($"Insert {kind} SmartArt", () =>
        {
            foreach (var s in shapes)
                _session.Model.Slides[idx].Elements.Add(s);
        });
        RefreshFromSession();
    }

    [RelayCommand]
    public void ApplySlideMaster(string? brandHeader)
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        _session.ExecuteEdit("Apply Slide Master", () =>
        {
            _session.Model.Master = new SlideMasterSettings(
                BrandFontFamily: SelectedFontFamily,
                HeaderBrandText: brandHeader ?? _session.Model.Title,
                FooterText: FooterText,
                AccentHex: theme.AccentHex);
            _session.Model.ApplyMasterToAllSlides();
        });
        RefreshFromSession();
    }

    [RelayCommand]
    public void AddShape(string kindName)
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var idx = ActiveSlideIndex;
        var el = kindName switch
        {
            "Line" => new SlideElement { Kind = SlideElementKind.Line, X = 0.25, Y = 0.48, Width = 0.50, Height = 0.04, StrokeColorHex = theme.AccentHex },
            "Arrow" => new SlideElement { Kind = SlideElementKind.Arrow, X = 0.25, Y = 0.46, Width = 0.36, Height = 0.08, StrokeColorHex = theme.AccentHex, FillColorHex = theme.AccentHex },
            "Triangle" => new SlideElement { Kind = SlideElementKind.Triangle, X = 0.38, Y = 0.30, Width = 0.24, Height = 0.34, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, TextColorHex = theme.TitleHex },
            "Callout" => new SlideElement { Kind = SlideElementKind.Callout, X = 0.30, Y = 0.30, Width = 0.36, Height = 0.24, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, CornerRadius = 10, Text = "Key insight", FontSize = 16, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center },
            _ => new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.30, Y = 0.35, Width = 0.32, Height = 0.24, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, CornerRadius = 10, Text = "Card", FontSize = 18, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center }
        };
        InsertAndSelect(idx, el, $"Insert {kindName}");
    }

    private void InsertAndSelect(int slideIdx, SlideElement el, string desc)
    {
        _session.ExecuteEdit(desc, () => _session.Model.Slides[slideIdx].Elements.Add(el));
        _multiSelectedIds.Clear();
        _multiSelectedIds.Add(el.Id);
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
        _multiSelectedIds.Clear();
        RefreshFromSession();
    }

    [RelayCommand] public void ToggleBold() => MutateSelected("Toggle Bold", e => e.Bold = !e.Bold);
    [RelayCommand] public void ToggleItalic() => MutateSelected("Toggle Italic", e => e.Italic = !e.Italic);
    [RelayCommand] public void ToggleUnderline() => MutateSelected("Toggle Underline", e => e.Underline = !e.Underline);

    [RelayCommand]
    public void ToggleBullets() => MutateSelected("Toggle Bullets", e =>
    {
        var lines = (e.Text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var allBulleted = lines.Where(l => !string.IsNullOrWhiteSpace(l)).All(l => l.TrimStart().StartsWith("• ", StringComparison.Ordinal));
        for (var i = 0; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            lines[i] = allBulleted
                ? lines[i].TrimStart()[2..]
                : "• " + lines[i].TrimStart();
        }
        e.Text = string.Join("\n", lines);
    });

    [RelayCommand] public void SetAlignment(string align) => MutateSelected("Align", e => e.Alignment = align switch { "Center" => SlideAlignment.Center, "Right" => SlideAlignment.Right, _ => SlideAlignment.Left });
    [RelayCommand] public void SetTextColor(string hex) => MutateSelected("Text Color", e => e.TextColorHex = hex);
    [RelayCommand] public void SetFillColor(string hex) => MutateSelected("Fill Color", e => e.FillColorHex = hex == "none" ? null : hex);
    [RelayCommand] public void SetStrokeColor(string hex) => MutateSelected("Stroke Color", e => e.StrokeColorHex = hex == "none" ? null : hex);

    [RelayCommand]
    public void AddText()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var el = new SlideElement { Kind = SlideElementKind.Text, X = 0.2, Y = 0.4, Width = 0.6, Height = 0.14, Text = "New text block", FontSize = 24, TextColorHex = theme.TitleHex };
        InsertAndSelect(ActiveSlideIndex, el, "Add Text");
    }

    [RelayCommand] public void AddRectangle() => AddShape("Rectangle");

    [RelayCommand]
    public void AddEllipse()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var el = new SlideElement { Kind = SlideElementKind.Ellipse, X = 0.42, Y = 0.36, Width = 0.16, Height = 0.28, FillColorHex = theme.AccentHex, TextColorHex = "#0F172A", Text = "", Alignment = SlideAlignment.Center };
        InsertAndSelect(ActiveSlideIndex, el, "Add Circle");
    }

    [RelayCommand]
    public async Task AddImageAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var bytes = await File.ReadAllBytesAsync(path);

        // Preserve original image aspect ratio on the 16:9 (960x540) canvas
        double nw = 0.48, nh = 0.48;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var bmp = new Bitmap(ms);
            if (bmp.PixelSize.Width > 0 && bmp.PixelSize.Height > 0)
            {
                var imgAspect = bmp.PixelSize.Width / (double)bmp.PixelSize.Height;
                const double slideAspect = 16.0 / 9.0;
                nh = Math.Clamp(nw * slideAspect / imgAspect, 0.12, 0.72);
                nw = Math.Clamp(nh * imgAspect / slideAspect, 0.12, 0.80);
            }
        }
        catch { /* fallback */ }

        var el = new SlideElement
        {
            Kind = SlideElementKind.Image,
            X = (1.0 - nw) / 2.0,
            Y = (1.0 - nh) / 2.0,
            Width = nw,
            Height = nh,
            ImageBytes = bytes
        };
        InsertAndSelect(ActiveSlideIndex, el, "Add Image");
    }

    [RelayCommand]
    public async Task ImportMarkdownDeckAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".md", ".markdown", ".txt"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var md = await File.ReadAllTextAsync(path);
        var count = _session.ImportFromMarkdown(md, replaceExisting: true);
        ActiveSlideIndex = 0;
        SelectedElementId = null;
        _multiSelectedIds.Clear();
        RefreshFromSession();
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Generated {count} slide(s) from {Path.GetFileName(path)}");
    }

    [RelayCommand]
    public void OpenFind() => IsFindOpen = true;

    [RelayCommand]
    public void CloseFind() { IsFindOpen = false; FindStatus = string.Empty; }

    [RelayCommand]
    public void FindNext()
    {
        if (string.IsNullOrWhiteSpace(FindQuery) || _session.Model.Slides.Count == 0) return;

        var matches = new List<(int SlideIdx, SlideElement Element)>();
        for (var s = 0; s < _session.Model.Slides.Count; s++)
        {
            foreach (var e in _session.Model.Slides[s].Elements)
            {
                if ((!string.IsNullOrEmpty(e.Text) && e.Text.Contains(FindQuery, StringComparison.OrdinalIgnoreCase)) ||
                    e.TableRows.Any(r => r.Any(c => c.Contains(FindQuery, StringComparison.OrdinalIgnoreCase))))
                {
                    matches.Add((s, e));
                }
            }
        }

        if (matches.Count == 0)
        {
            FindStatus = "No match";
            return;
        }

        var currentIdx = matches.FindIndex(m => m.SlideIdx == ActiveSlideIndex && string.Equals(m.Element.Id, SelectedElementId, StringComparison.Ordinal));
        int nextIdx;
        if (currentIdx >= 0)
        {
            nextIdx = (currentIdx + 1) % matches.Count;
        }
        else
        {
            nextIdx = matches.FindIndex(m => m.SlideIdx >= ActiveSlideIndex);
            if (nextIdx < 0) nextIdx = 0;
        }

        var (slideIdx, hit) = matches[nextIdx];
        ActiveSlideIndex = slideIdx;
        SelectedElementId = hit.Id;
        _multiSelectedIds.Clear();
        _multiSelectedIds.Add(hit.Id);
        RefreshFromSession();
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"Match {nextIdx + 1}/{matches.Count} · Slide {slideIdx + 1}");
    }

    [RelayCommand]
    public void AddSlideComment()
    {
        var text = NewCommentText?.Trim();
        if (string.IsNullOrWhiteSpace(text) || ActiveSlide is null) return;
        var idx = ActiveSlideIndex;
        var comment = new SlideComment(Guid.NewGuid().ToString("N")[..8], Environment.UserName, text, DateTimeOffset.UtcNow, Resolved: false);
        _session.ExecuteEdit("Add Slide Comment", () => _session.Model.Slides[idx].Comments.Add(comment));
        NewCommentText = string.Empty;
    }

    [RelayCommand]
    public void ToggleResolveComment(string? commentId)
    {
        if (string.IsNullOrWhiteSpace(commentId) || ActiveSlide is null) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Toggle Comment Resolved", () =>
        {
            var list = _session.Model.Slides[idx].Comments;
            var ci = list.FindIndex(c => string.Equals(c.Id, commentId, StringComparison.Ordinal));
            if (ci >= 0) list[ci] = list[ci] with { Resolved = !list[ci].Resolved };
        });
    }

    [RelayCommand]
    public void DeleteSlideComment(string? commentId)
    {
        if (string.IsNullOrWhiteSpace(commentId) || ActiveSlide is null) return;
        var idx = ActiveSlideIndex;
        _session.ExecuteEdit("Delete Slide Comment", () =>
            _session.Model.Slides[idx].Comments.RemoveAll(c => string.Equals(c.Id, commentId, StringComparison.Ordinal)));
    }

    [RelayCommand]
    public void ReplaceAll()
    {
        if (string.IsNullOrWhiteSpace(FindQuery)) return;
        var n = _session.ReplaceAllText(FindQuery, ReplaceQuery);
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"Replaced {n} item(s)");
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
        var ids = GetSelectedElements().Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) return;
        var idx = ActiveSlideIndex;
        SelectedElementId = null;
        _multiSelectedIds.Clear();
        _session.ExecuteEdit("Delete Element", () => _session.Model.Slides[idx].Elements.RemoveAll(e => ids.Contains(e.Id)));
    }

    [RelayCommand]
    public void AddSlide()
    {
        var theme = SlideThemePalette.Get(_session.Model.ThemeName);
        var insertAt = ActiveSlideIndex + 1;
        var page = SlideLayoutFactory.Create("titlebody", theme);
        _session.ExecuteEdit("Add Slide", () => _session.Model.Slides.Insert(insertAt, page));
        ActiveSlideIndex = insertAt;
        SelectedElementId = null;
        _multiSelectedIds.Clear();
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
        _multiSelectedIds.Clear();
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
        _multiSelectedIds.Clear();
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
    [RelayCommand] public void Present() => PresentRequested?.Invoke(this, false);
    [RelayCommand] public void PresentWithConsole() => PresentRequested?.Invoke(this, true);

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

    [RelayCommand]
    public async Task ExportHandoutsPdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_Handouts.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportHandoutsPdfAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task ExportSlidesPngAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_slide.png", ".png");
        if (string.IsNullOrWhiteSpace(dest)) return;
        ExportSlidesPngRequested?.Invoke(this, dest);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Exported {_session.Model.Slides.Count} PNG(s) (1920×1080)");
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
        new("slides.chart", "Slides: Insert Bar Chart", "Slides", null, _ => { AddChart(); return Task.CompletedTask; }),
        new("slides.importMd", "Slides: Generate Deck from Markdown...", "Slides", null, _ => ImportMarkdownDeckAsync()),
        new("slides.find", "Slides: Find & Replace", "Slides", "Ctrl+F", _ => { OpenFind(); return Task.CompletedTask; }),
        new("slides.duplicate", "Slides: Duplicate Selected Element", "Slides", "Ctrl+D", _ => { DuplicateSelectedElements(); return Task.CompletedTask; }),
        new("slides.bringForward", "Slides: Bring Element Forward", "Slides", null, _ => { BringForward(); return Task.CompletedTask; }),
        new("slides.sendBackward", "Slides: Send Element Backward", "Slides", null, _ => { SendBackward(); return Task.CompletedTask; }),
        new("slides.exportPdf", "Export Presentation to PDF...", "Slides", null, _ => ExportPdfAsync()),
        new("slides.exportHandouts", "Slides: Export PDF Handouts (4 per Page)...", "Slides", null, _ => ExportHandoutsPdfAsync()),
        new("slides.exportPng", "Slides: Export All Slides as 1920×1080 PNGs...", "Slides", null, _ => ExportSlidesPngAsync())
    ];

    public void Dispose()
    {
        _session.DeckChanged -= OnSessionDeckChanged;
        _session.StateChanged -= OnSessionStateChanged;
    }
}
