using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.UI.Abstractions;
using Folio.Writer.Core.AuthorStudio;
using Folio.Writer.Core.Services;

namespace Folio.Writer.UI.ViewModels;

public enum AuthorWorkspaceTab
{
    Draft,
    Corkboard,
    PlotGrid,
    StoryBible,
    ProseEdit,
    Compile
}

public sealed record BinderNodeRow(
    BookSceneNode Node,
    int DisplayWords,
    Thickness RowPadding,
    FontWeight TitleWeight,
    IBrush BarBrush,
    IBrush StatusBrush,
    string KindTag);

public sealed record StoryRelationRow(
    string RelationId,
    string DirectionText,
    string TargetName,
    string Label);

public sealed record PlotBeatRow(
    PlotBeat Beat,
    IBrush AccentBrush,
    string LinkedSceneTitle);

public sealed record PlotSwimlaneRow(
    string Plotline,
    IBrush AccentBrush,
    IReadOnlyList<PlotBeatRow> Beats);

public sealed partial class AuthorStudioViewModel : ObservableObject, IDisposable
{
    private readonly WriterDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private readonly Action _onProjectMutated;
    private readonly DispatcherTimer _sprintTimer;
    private int _sprintRemainingSeconds;
    private int _sprintStartWords;
    private int _lastTrackedWords;
    private bool _syncing;
    private List<BookSceneNode> _activeScriveningsScenes = [];

    public static IReadOnlyList<string> StatusOptions { get; } = ["Outline", "FirstDraft", "Revised", "Final"];
    public static IReadOnlyList<string> CorkboardFilterStatusOptions { get; } = ["All", "Outline", "FirstDraft", "Revised", "Final"];
    public static IReadOnlyList<string> EntityKindOptions { get; } = ["Character", "Location", "Faction", "Item", "ResearchSource"];
    public static IReadOnlyList<string> BeatTemplateOptions { get; } = ["Save the Cat (15 Beats)", "Three-Act Structure", "Hero's Journey (12 Stages)", "Non-Fiction Book Blueprint"];
    public static IReadOnlyList<string> CompileThemeOptions { get; } = ["Classic Literary", "Modern Thriller", "Non-Fiction Trade", "Academic Monograph"];
    public static IReadOnlyList<string> CompileBodyFontOptions { get; } = ["Georgia", "Palatino", "Garamond", "Times New Roman", "Inter"];
    public static IReadOnlyList<string> TrimSizeOptions { get; } = ["6x9", "5.5x8.5", "5x8", "A5", "A4"];
    public static IReadOnlyList<string> FocusThemeOptions { get; } = ["Midnight Ink", "Ivory Paper", "Sepia Manuscript", "Forest Slate"];
    public static IReadOnlyList<string> SceneBreakOptions { get; } = ["✦  ✦  ✦", "*  *  *", "~  ~  ~", "#", "§"];
    public static IReadOnlyList<string> ProseScopeOptions { get; } = ["Full Manuscript", "Current Scene"];
    public static IReadOnlyList<string> ProseCategoryOptions { get; } = ["All", "Sticky", "Passive", "Adverb", "Filter", "Echo", "Long", "Dialogue"];
    public static IReadOnlyList<string> LabelColorOptions { get; } = ["#6366F1", "#2DD4BF", "#10B981", "#F59E0B", "#EF4444", "#A855F7", "#3B82F6", "#EC4899"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftTab))]
    [NotifyPropertyChangedFor(nameof(IsCorkboardTab))]
    [NotifyPropertyChangedFor(nameof(IsPlotGridTab))]
    [NotifyPropertyChangedFor(nameof(IsStoryBibleTab))]
    [NotifyPropertyChangedFor(nameof(IsProseEditTab))]
    [NotifyPropertyChangedFor(nameof(IsCompileTab))]
    private AuthorWorkspaceTab _activeTab = AuthorWorkspaceTab.Draft;

    [ObservableProperty] private BookProject _book;
    [ObservableProperty] private BinderNodeRow? _selectedBinderRow;
    [ObservableProperty] private BookSceneNode? _selectedNode;
    [ObservableProperty] private string _editorTitle = string.Empty;
    [ObservableProperty] private string _editorContent = string.Empty;
    [ObservableProperty] private string _editorSynopsis = string.Empty;
    [ObservableProperty] private string _editorPov = string.Empty;
    [ObservableProperty] private string _editorLocation = string.Empty;
    [ObservableProperty] private string _editorStoryDate = string.Empty;
    [ObservableProperty] private string _editorNotes = string.Empty;
    [ObservableProperty] private string _editorStatus = "FirstDraft";
    [ObservableProperty] private string _editorLabelColorHex = "#6366F1";
    [ObservableProperty] private string _editorTargetWordsText = "1500";
    [ObservableProperty] private double _sceneTargetProgress;
    [ObservableProperty] private string _sceneTargetSummary = string.Empty;
    [ObservableProperty] private bool _isScriveningsMode;
    [ObservableProperty] private string _scriveningsBannerText = string.Empty;
    [ObservableProperty] private bool _isZenFocusMode;
    [ObservableProperty] private string _selectedFocusTheme = "Midnight Ink";

    // Global Manuscript Find & Replace
    [ObservableProperty] private bool _isManuscriptFindOpen;
    [ObservableProperty] private string _manuscriptFindQuery = string.Empty;
    [ObservableProperty] private string _manuscriptReplaceQuery = string.Empty;
    [ObservableProperty] private bool _manuscriptFindMatchCase;
    [ObservableProperty] private string _manuscriptFindStatus = string.Empty;

    // Corkboard Filters
    [ObservableProperty] private string _corkboardSearchText = string.Empty;
    [ObservableProperty] private string _corkboardFilterStatus = "All";

    // Story Bible
    [ObservableProperty] private StoryEntity? _selectedEntity;
    [ObservableProperty] private string _entityName = string.Empty;
    [ObservableProperty] private string _entityKind = "Character";
    [ObservableProperty] private string _entityColorHex = "#2DD4BF";
    [ObservableProperty] private string _entityRole = string.Empty;
    [ObservableProperty] private string _entityAliases = string.Empty;
    [ObservableProperty] private string _entitySummary = string.Empty;
    [ObservableProperty] private string _entityTraits = string.Empty;
    [ObservableProperty] private string _entityArc = string.Empty;
    [ObservableProperty] private string _newRelationLabel = "Ally";
    [ObservableProperty] private StoryEntity? _relationTargetEntity;
    [ObservableProperty] private int _webRenderVersion;

    // Plot Grid
    [ObservableProperty] private string _selectedBeatTemplate = "Save the Cat (15 Beats)";
    [ObservableProperty] private string _newBeatPlotline = "Main Plot";
    [ObservableProperty] private string _newBeatTitle = string.Empty;
    [ObservableProperty] private string _newBeatDesc = string.Empty;
    [ObservableProperty] private string _newBeatChapterText = "1";
    [ObservableProperty] private BookSceneNode? _newBeatLinkedScene;

    // Prose Diagnostics
    [ObservableProperty] private ProseDiagnosticsReport? _diagnostics;
    [ObservableProperty] private string _selectedProseScope = "Full Manuscript";
    [ObservableProperty] private string _selectedProseCategory = "All";
    [ObservableProperty] private string _diagnosticsHeadline = "Click Re-Run Diagnostics to scan prose for sticky sentences, passive voice, adverbs, echoes & pacing.";
    [ObservableProperty] private string _kpiGrade = "—";
    [ObservableProperty] private string _kpiGlue = "—";
    [ObservableProperty] private string _kpiDialogue = "—";
    [ObservableProperty] private string _kpiPassive = "0";
    [ObservableProperty] private string _kpiAdverbs = "0";
    [ObservableProperty] private string _kpiFilter = "0";
    [ObservableProperty] private string _kpiEchoes = "0";
    [ObservableProperty] private string _kpiHard = "0";

    // Goals & Sprint Timer
    [ObservableProperty] private string _goalProgressText = string.Empty;
    [ObservableProperty] private string _streakText = string.Empty;
    [ObservableProperty] private double _manuscriptGoalPercent;
    [ObservableProperty] private string _goalManuscriptTargetText = "80000";
    [ObservableProperty] private string _goalDailyTargetText = "1500";
    [ObservableProperty] private string _goalDeadlineIso = string.Empty;
    [ObservableProperty] private string _goalPaceHintText = string.Empty;
    [ObservableProperty] private string _sprintTimerText = "25:00";
    [ObservableProperty] private bool _isSprintRunning;
    [ObservableProperty] private string _sprintStatusText = "Start a 15m or 25m sprint";

    // Compile Metadata
    [ObservableProperty] private string _compileTitle = string.Empty;
    [ObservableProperty] private string _compileSubtitle = string.Empty;
    [ObservableProperty] private string _compileAuthor = string.Empty;
    [ObservableProperty] private string _compilePublisher = string.Empty;
    [ObservableProperty] private string _compileIsbn = string.Empty;
    [ObservableProperty] private string _compileLanguage = "en";
    [ObservableProperty] private string _compileCopyrightYear = DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string _compileDedication = string.Empty;
    [ObservableProperty] private string _compileEpigraph = string.Empty;
    [ObservableProperty] private string _compileAcknowledgements = string.Empty;
    [ObservableProperty] private string _compileAboutAuthor = string.Empty;
    [ObservableProperty] private string _compileTheme = "Classic Literary";
    [ObservableProperty] private string _compileTrimSize = "6x9";
    [ObservableProperty] private string _compileSceneBreak = "✦  ✦  ✦";
    [ObservableProperty] private bool _compileDropCaps = true;
    [ObservableProperty] private bool _compileIncludeToc = true;
    [ObservableProperty] private string _compileCoverImagePath = string.Empty;
    [ObservableProperty] private string _compileBodyFont = "Georgia";
    [ObservableProperty] private double _compileFontSizePt = 10.5;
    [ObservableProperty] private double _compileLineSpacing = 1.45;
    [ObservableProperty] private double _compileInsideGutterPt = 54.0;
    [ObservableProperty] private double _compileOutsideMarginPt = 42.0;
    [ObservableProperty] private double _compileFirstLineIndentPt = 18.0;
    [ObservableProperty] private string _compileStatusText = "Ready to compile validated EPUB 3.0, KDP Print Paperback PDF, Agent Shunn .docx, Markdown, or Plain Text.";
    [ObservableProperty] private string _statusMessage = "Author Studio active";

    // V10: Snapshot Diff Compare, Story Bible Matrix, Plot Swimlane Mode
    [ObservableProperty] private bool _isSnapshotDiffOpen;
    [ObservableProperty] private string _snapshotDiffTitle = string.Empty;
    [ObservableProperty] private string _snapshotDiffId = string.Empty;
    [ObservableProperty] private bool _isStoryWebView = true;
    [ObservableProperty] private bool _isCharacterMatrixView;
    [ObservableProperty] private bool _isPlotSwimlaneMode = true;

    public event Action<int, int>? SelectDraftSpanRequested;

    public AuthorStudioViewModel(
        WriterDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell,
        Action onProjectMutated)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _onProjectMutated = onProjectMutated;

        _book = session.Book ?? BookProject.CreateFromWriterDocument(session.Model);
        session.Book = _book;
        _lastTrackedWords = _book.TotalManuscriptWords;

        _sprintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sprintTimer.Tick += OnSprintTick;
        _session.BookReplaced += OnSessionBookReplaced;
        _session.StateChanged += OnSessionStateChanged;

        LoadFromBook();
    }

    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;

    private string? _pendingProseBeforeJson;
    private DispatcherTimer? _proseUndoTimer;

    private void BeginPendingProseEdit()
    {
        if (_pendingProseBeforeJson is null)
            _pendingProseBeforeJson = System.Text.Json.JsonSerializer.Serialize(Book);
        if (_proseUndoTimer is null)
        {
            _proseUndoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _proseUndoTimer.Tick += (_, _) => FlushPendingProseUndo();
        }
        _proseUndoTimer.Stop();
        _proseUndoTimer.Start();
    }

    private void FlushPendingProseUndo()
    {
        _proseUndoTimer?.Stop();
        if (_pendingProseBeforeJson is null) return;
        var before = _pendingProseBeforeJson;
        _pendingProseBeforeJson = null;
        _session.Book = Book;
        var after = System.Text.Json.JsonSerializer.Serialize(Book);
        _session.RecordBookSnapshotCommand("Edit Scene Prose", before, after);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    [RelayCommand]
    public void Undo()
    {
        FlushPendingProseUndo();
        if (_session.Undo())
            StatusMessage = "Undid last Author Studio change";
    }

    [RelayCommand]
    public void Redo()
    {
        FlushPendingProseUndo();
        if (_session.Redo())
            StatusMessage = "Redid Author Studio change";
    }

    private void ExecuteBookMutation(string description, Action mutate)
    {
        FlushPendingProseUndo();
        _session.Book = Book;
        _session.ExecuteBookSnapshotCommand(description, mutate);
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        _onProjectMutated();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void OnSessionBookReplaced(object? sender, EventArgs e)
    {
        if (_session.Book is null) return;
        Book = _session.Book;
        _lastTrackedWords = Book.TotalManuscriptWords;
        LoadFromBook();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    public ObservableCollection<BinderNodeRow> BinderRows { get; } = [];
    public ObservableCollection<BookSceneNode> AllActiveScenes { get; } = [];
    public ObservableCollection<BookSceneNode> CorkboardCards { get; } = [];
    public ObservableCollection<BookSceneNode> ResearchLinks { get; } = [];
    public ObservableCollection<BookSceneNode> TrashedNodes { get; } = [];
    public ObservableCollection<BookSnapshot> SelectedSnapshots { get; } = [];
    public ObservableCollection<StoryEntity> Entities { get; } = [];
    public ObservableCollection<StoryRelation> Relations { get; } = [];
    public ObservableCollection<StoryRelationRow> SelectedEntityRelations { get; } = [];
    public ObservableCollection<EntityMention> EntityMentions { get; } = [];
    public ObservableCollection<PlotBeatRow> PlotBeats { get; } = [];
    public ObservableCollection<PlotSwimlaneRow> PlotSwimlanes { get; } = [];
    public ObservableCollection<CharacterMatrixRow> CharacterMatrix { get; } = [];
    public ObservableCollection<SnapshotDiffLine> SnapshotDiffLines { get; } = [];
    public ObservableCollection<TimelineWarning> TimelineWarnings { get; } = [];
    public ObservableCollection<ProseIssue> ProseIssues { get; } = [];
    public ObservableCollection<WordFrequencyItem> TopOverusedWords { get; } = [];
    public ObservableCollection<ManuscriptSearchHit> ManuscriptSearchHits { get; } = [];

    public bool IsDraftTab => ActiveTab == AuthorWorkspaceTab.Draft;
    public bool IsCorkboardTab => ActiveTab == AuthorWorkspaceTab.Corkboard;
    public bool IsPlotGridTab => ActiveTab == AuthorWorkspaceTab.PlotGrid;
    public bool IsStoryBibleTab => ActiveTab == AuthorWorkspaceTab.StoryBible;
    public bool IsProseEditTab => ActiveTab == AuthorWorkspaceTab.ProseEdit;
    public bool IsCompileTab => ActiveTab == AuthorWorkspaceTab.Compile;
    public bool HasSelectedScene => SelectedNode is { Kind: not BookNodeKind.Chapter };
    public bool HasTrashedNodes => TrashedNodes.Count > 0;
    public bool HasTimelineWarnings => TimelineWarnings.Count > 0;
    public bool HasScriveningsBanner => !string.IsNullOrEmpty(ScriveningsBannerText);
    public bool HasCoverImage => !string.IsNullOrWhiteSpace(CompileCoverImagePath);
    public string CoverImageLabel => HasCoverImage ? Path.GetFileName(CompileCoverImagePath) : "No cover image selected";
    public string? SelectedEntityId => SelectedEntity?.Id;
    public IReadOnlyList<SentenceLengthPoint>? PacingPoints => Diagnostics?.PacingPoints;

    public string PreviewChapterHeading => Book.ActiveManuscriptNodes.FirstOrDefault(n => n.Kind == BookNodeKind.Chapter)?.Title ?? "Chapter 1";
    public string PreviewSampleParagraph
    {
        get
        {
            var raw = Book.ActiveScenes.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Content))?.Content ?? "Your typeset manuscript preview updates live as you tune font, trim size, margins, and ornaments.";
            var firstPara = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? raw;
            return firstPara.Length > 260 ? firstPara[..260] + "…" : firstPara;
        }
    }
    public string PreviewDropCapChar => CompileDropCaps && PreviewSampleParagraph.Length > 1 ? PreviewSampleParagraph[..1].ToUpperInvariant() : string.Empty;
    public string PreviewBodyAfterDropCap => CompileDropCaps && PreviewSampleParagraph.Length > 1 ? PreviewSampleParagraph[1..] : PreviewSampleParagraph;
    public string PreviewPageEstimate => string.Create(CultureInfo.InvariantCulture, $"~{Math.Max(1, (int)Math.Ceiling(Book.TotalManuscriptWords / 275.0))} pages · {CompileTrimSize}\" · {CompileBodyFont} {CompileFontSizePt:0.#}pt");
    public FontFamily PreviewFontFamily => CompileBodyFont switch
    {
        "Inter" => new FontFamily("Inter, Segoe UI, sans-serif"),
        "Times New Roman" => new FontFamily("Times New Roman, Georgia, serif"),
        "Palatino" => new FontFamily("Palatino Linotype, Georgia, serif"),
        "Garamond" => new FontFamily("Garamond, Georgia, serif"),
        _ => new FontFamily("Georgia, Times New Roman, serif")
    };
    public double PreviewDisplayFontSize => Math.Clamp(CompileFontSizePt * 1.05, 9, 16);
    public double PreviewLineHeight => Math.Round(PreviewDisplayFontSize * Math.Clamp(CompileLineSpacing, 1.1, 2.2), 1);

    public string FocusCanvasBgHex => SelectedFocusTheme switch
    {
        "Ivory Paper" => "#FBF7EE",
        "Sepia Manuscript" => "#F4ECD8",
        "Forest Slate" => "#101D1B",
        _ => "#12161F"
    };

    public string FocusCanvasFgHex => SelectedFocusTheme is "Ivory Paper" or "Sepia Manuscript" ? "#1C1917" : "#E2E8F0";

    public void RefreshAll() => LoadFromBook();

    public void FlushPendingEditsToBook() => SyncCompileFieldsToBook();

    partial void OnSelectedFocusThemeChanged(string value)
    {
        OnPropertyChanged(nameof(FocusCanvasBgHex));
        OnPropertyChanged(nameof(FocusCanvasFgHex));
    }

    private void LoadFromBook()
    {
        _syncing = true;
        try
        {
            CompileTitle = Book.Title;
            CompileSubtitle = Book.Compile.Subtitle;
            CompileAuthor = Book.Compile.AuthorName;
            CompilePublisher = Book.Compile.Publisher;
            CompileIsbn = Book.Compile.Isbn;
            CompileLanguage = Book.Compile.Language;
            CompileCopyrightYear = Book.Compile.CopyrightYear;
            CompileDedication = Book.Compile.Dedication;
            CompileEpigraph = Book.Compile.Epigraph;
            CompileAcknowledgements = Book.Compile.Acknowledgements;
            CompileAboutAuthor = Book.Compile.AboutAuthor;
            CompileTheme = Book.Compile.ThemeName;
            CompileTrimSize = Book.Compile.TrimSize;
            CompileSceneBreak = Book.Compile.SceneBreakOrnament;
            CompileDropCaps = Book.Compile.UseDropCaps;
            CompileIncludeToc = Book.Compile.IncludeToc;
            CompileCoverImagePath = Book.Compile.CoverImagePath ?? string.Empty;
            CompileBodyFont = Book.Compile.BodyFont;
            CompileFontSizePt = Book.Compile.BodyFontSizePt;
            CompileLineSpacing = Book.Compile.LineSpacing;
            CompileInsideGutterPt = Book.Compile.InsideGutterPt;
            CompileOutsideMarginPt = Book.Compile.OutsideMarginPt;
            CompileFirstLineIndentPt = Book.Compile.FirstLineIndentPt;

            GoalManuscriptTargetText = Book.Goals.ManuscriptTargetWords.ToString(CultureInfo.InvariantCulture);
            GoalDailyTargetText = Book.Goals.DailyTargetWords.ToString(CultureInfo.InvariantCulture);
            GoalDeadlineIso = Book.Goals.DeadlineIso;

            RefreshCollections();
            var initial = BinderRows.FirstOrDefault(r => r.Node.Kind == BookNodeKind.Scene) ?? BinderRows.FirstOrDefault();
            SelectedBinderRow = initial;
            SelectedNode = initial?.Node;
            SelectedEntity = Entities.FirstOrDefault();
        }
        finally { _syncing = false; }

        OnPropertyChanged(nameof(HasCoverImage));
        OnPropertyChanged(nameof(CoverImageLabel));
        SyncSelectedNodeToEditor();
        SyncSelectedEntityToFields();
        RefreshGoals();
        RunProseAnalysis();
    }

    private void RefreshCollections()
    {
        var prevNodeId = SelectedNode?.Id;
        var prevEntityId = SelectedEntity?.Id;

        BinderRows.Clear();
        AllActiveScenes.Clear();
        CorkboardCards.Clear();
        ResearchLinks.Clear();
        TrashedNodes.Clear();

        var search = CorkboardSearchText?.Trim() ?? string.Empty;
        foreach (var n in Book.Nodes)
        {
            if (n.IsTrashed) { TrashedNodes.Add(n); continue; }
            if (n.Kind == BookNodeKind.ResearchLink) { ResearchLinks.Add(n); continue; }

            var isChap = n.Kind == BookNodeKind.Chapter;
            var isSub = n.Kind == BookNodeKind.Scene && !string.IsNullOrEmpty(n.ParentId);
            var barColor = ParseBrush(n.LabelColorHex, "#6366F1");
            var statusColor = ParseBrush(n.StatusColorHex, "#2DD4BF");
            var row = new BinderNodeRow(
                n,
                Book.GetNodeDisplayWords(n),
                new Thickness(isSub ? 14 : 2, 1, 2, 1),
                isChap ? FontWeight.SemiBold : FontWeight.Normal,
                barColor,
                statusColor,
                n.KindBadge);
            BinderRows.Add(row);

            if (n.Kind is BookNodeKind.Scene or BookNodeKind.FrontMatter or BookNodeKind.BackMatter)
            {
                AllActiveScenes.Add(n);
                var statusMatch = string.Equals(CorkboardFilterStatus, "All", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(n.Status.ToString(), CorkboardFilterStatus, StringComparison.OrdinalIgnoreCase);
                var textMatch = string.IsNullOrEmpty(search) ||
                                n.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                n.Synopsis.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                n.PovCharacter.Contains(search, StringComparison.OrdinalIgnoreCase);
                if (statusMatch && textMatch)
                    CorkboardCards.Add(n);
            }
        }

        if (prevNodeId is not null)
            SelectedBinderRow = BinderRows.FirstOrDefault(r => string.Equals(r.Node.Id, prevNodeId, StringComparison.Ordinal));

        Entities.Clear();
        foreach (var e in Book.Entities) Entities.Add(e);
        if (prevEntityId is not null)
            SelectedEntity = Entities.FirstOrDefault(e => string.Equals(e.Id, prevEntityId, StringComparison.Ordinal));

        Relations.Clear();
        foreach (var r in Book.Relations) Relations.Add(r);

        var sceneTitleById = Book.Nodes.ToDictionary(n => n.Id, n => n.Title, StringComparer.Ordinal);
        PlotBeats.Clear();
        foreach (var b in Book.PlotBeats.OrderBy(x => x.ChapterIndex).ThenBy(x => x.Plotline))
        {
            var linkedTitle = !string.IsNullOrEmpty(b.LinkedSceneId) && sceneTitleById.TryGetValue(b.LinkedSceneId, out var t) ? t : string.Empty;
            PlotBeats.Add(new PlotBeatRow(b, ParseBrush(b.ColorHex, "#2DD4BF"), linkedTitle));
        }

        PlotSwimlanes.Clear();
        foreach (var g in PlotBeats.GroupBy(b => string.IsNullOrWhiteSpace(b.Beat.Plotline) ? "Main Plot" : b.Beat.Plotline))
        {
            var list = g.OrderBy(x => x.Beat.ChapterIndex).ToList();
            PlotSwimlanes.Add(new PlotSwimlaneRow(g.Key, list[0].AccentBrush, list));
        }

        CharacterMatrix.Clear();
        foreach (var row in Book.BuildCharacterAppearanceMatrix())
            CharacterMatrix.Add(row);

        TimelineWarnings.Clear();
        foreach (var w in Book.DetectTimelineConflicts()) TimelineWarnings.Add(w);

        OnPropertyChanged(nameof(HasTrashedNodes));
        OnPropertyChanged(nameof(HasTimelineWarnings));
        RefreshSelectedEntityRelations();
        WebRenderVersion++;
    }

    private static SolidColorBrush ParseBrush(string? hex, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c))
            return new SolidColorBrush(c);
        return new SolidColorBrush(Color.Parse(fallback));
    }

    partial void OnSelectedBinderRowChanged(BinderNodeRow? value)
    {
        if (value is not null && !ReferenceEquals(SelectedNode, value.Node))
            SelectedNode = value.Node;
    }

    partial void OnSelectedNodeChanged(BookSceneNode? value)
    {
        if (value is not null && (SelectedBinderRow is null || !ReferenceEquals(SelectedBinderRow.Node, value)))
            SelectedBinderRow = BinderRows.FirstOrDefault(r => ReferenceEquals(r.Node, value));
        OnPropertyChanged(nameof(HasSelectedScene));
        SyncSelectedNodeToEditor();
    }

    partial void OnCorkboardSearchTextChanged(string value) { if (!_syncing) RefreshCollections(); }
    partial void OnCorkboardFilterStatusChanged(string value) { if (!_syncing) RefreshCollections(); }

    private void SyncSelectedNodeToEditor()
    {
        _syncing = true;
        try
        {
            var n = SelectedNode;
            if (n is null)
            {
                EditorTitle = EditorContent = EditorSynopsis = EditorPov = EditorLocation = EditorStoryDate = EditorNotes = string.Empty;
                ScriveningsBannerText = string.Empty;
                _activeScriveningsScenes.Clear();
                SelectedSnapshots.Clear();
                UpdateSceneTargetProgress(null);
                return;
            }
            EditorTitle = n.Title;
            EditorSynopsis = n.Synopsis;
            EditorPov = n.PovCharacter;
            EditorLocation = n.Location;
            EditorStoryDate = n.StoryDate;
            EditorNotes = n.Notes;
            EditorStatus = n.Status.ToString();
            EditorLabelColorHex = n.LabelColorHex;
            EditorTargetWordsText = n.TargetWords.ToString(CultureInfo.InvariantCulture);

            if (IsScriveningsMode)
            {
                var chap = Book.FindContainingChapter(n);
                var scenes = chap is not null ? Book.GetChapterScenes(chap) : Book.ActiveScenes.ToList();
                _activeScriveningsScenes = scenes;
                ScriveningsBannerText = chap is not null
                    ? $"SCRIVENINGS · {chap.Title} ({scenes.Count} scenes — keep '### Scene Title' markers to edit continuously)"
                    : $"SCRIVENINGS · Full Manuscript ({scenes.Count} scenes)";
                EditorContent = string.Join("\n\n", scenes.Select(s => $"### {s.Title}\n\n{s.Content.Trim()}"));
            }
            else
            {
                _activeScriveningsScenes.Clear();
                ScriveningsBannerText = string.Empty;
                EditorContent = n.Content;
            }

            SelectedSnapshots.Clear();
            foreach (var sn in n.Snapshots) SelectedSnapshots.Add(sn);
            UpdateSceneTargetProgress(n);
        }
        finally { _syncing = false; }
        OnPropertyChanged(nameof(HasScriveningsBanner));
    }

    private void UpdateSceneTargetProgress(BookSceneNode? n)
    {
        if (n is null)
        {
            SceneTargetProgress = 0;
            SceneTargetSummary = string.Empty;
            return;
        }
        var words = Book.GetNodeDisplayWords(n);
        var target = Math.Max(100, n.TargetWords);
        SceneTargetProgress = Math.Min(100.0, Math.Round(words * 100.0 / target, 1));
        SceneTargetSummary = string.Create(CultureInfo.InvariantCulture, $"{words:N0} / {target:N0} words ({SceneTargetProgress:0}%)");
    }

    partial void OnIsScriveningsModeChanged(bool value) => SyncSelectedNodeToEditor();

    partial void OnEditorTitleChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        BeginPendingProseEdit();
        SelectedNode.Title = value ?? string.Empty;
        RefreshCollections();
        NotifyBookChanged();
    }

    partial void OnEditorContentChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        BeginPendingProseEdit();
        if (IsScriveningsMode && _activeScriveningsScenes.Count > 0)
        {
            ApplyScriveningsEditBack(value ?? string.Empty);
        }
        else
        {
            SelectedNode.Content = value ?? string.Empty;
        }
        var total = Book.TotalManuscriptWords;
        if (total > _lastTrackedWords) Book.Goals.RecordSessionWords(total - _lastTrackedWords);
        _lastTrackedWords = total;
        UpdateSceneTargetProgress(SelectedNode);
        RefreshBinderWordCounts();
        RefreshGoals();
        NotifyBookChanged();
    }

    private void ApplyScriveningsEditBack(string composite)
    {
        var normalized = composite.Replace("\r\n", "\n", StringComparison.Ordinal);
        var parts = System.Text.RegularExpressions.Regex.Split(normalized, @"(?m)^###\s+(.+?)\s*$");
        // parts[0] is preamble before first ###; then pairs (title, body)
        var sceneIndex = 0;
        for (var i = 1; i + 1 < parts.Length && sceneIndex < _activeScriveningsScenes.Count; i += 2)
        {
            var body = parts[i + 1].Trim();
            _activeScriveningsScenes[sceneIndex].Content = body;
            sceneIndex++;
        }
        if (sceneIndex == 0 && _activeScriveningsScenes.Count == 1)
            _activeScriveningsScenes[0].Content = normalized.Trim();
    }

    private void RefreshBinderWordCounts()
    {
        for (var i = 0; i < BinderRows.Count; i++)
        {
            var r = BinderRows[i];
            var w = Book.GetNodeDisplayWords(r.Node);
            if (w != r.DisplayWords)
                BinderRows[i] = r with { DisplayWords = w };
        }
    }

    partial void OnEditorSynopsisChanged(string value) { if (!_syncing && SelectedNode is not null) { BeginPendingProseEdit(); SelectedNode.Synopsis = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorPovChanged(string value) { if (!_syncing && SelectedNode is not null) { BeginPendingProseEdit(); SelectedNode.PovCharacter = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorLocationChanged(string value) { if (!_syncing && SelectedNode is not null) { BeginPendingProseEdit(); SelectedNode.Location = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorStoryDateChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        BeginPendingProseEdit();
        SelectedNode.StoryDate = value ?? string.Empty;
        TimelineWarnings.Clear();
        foreach (var w in Book.DetectTimelineConflicts()) TimelineWarnings.Add(w);
        OnPropertyChanged(nameof(HasTimelineWarnings));
        NotifyBookChanged();
    }
    partial void OnEditorNotesChanged(string value) { if (!_syncing && SelectedNode is not null) { BeginPendingProseEdit(); SelectedNode.Notes = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorStatusChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        if (Enum.TryParse<SceneStatus>(value, out var st))
        {
            SelectedNode.Status = st;
            RefreshCollections();
            NotifyBookChanged();
        }
    }
    partial void OnEditorLabelColorHexChanged(string value)
    {
        if (_syncing || SelectedNode is null || string.IsNullOrWhiteSpace(value)) return;
        SelectedNode.LabelColorHex = value;
        RefreshCollections();
        NotifyBookChanged();
    }
    partial void OnEditorTargetWordsTextChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var target) && target >= 50)
        {
            SelectedNode.TargetWords = target;
            UpdateSceneTargetProgress(SelectedNode);
            NotifyBookChanged();
        }
    }

    [RelayCommand]
    public void SetSceneLabelColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex)) EditorLabelColorHex = hex;
    }

    // --- Story Bible Binding & CRUD ---
    partial void OnSelectedEntityChanged(StoryEntity? value)
    {
        OnPropertyChanged(nameof(SelectedEntityId));
        SyncSelectedEntityToFields();
        WebRenderVersion++;
    }

    public void SelectEntityById(string entityId)
    {
        var ent = Entities.FirstOrDefault(e => string.Equals(e.Id, entityId, StringComparison.Ordinal));
        if (ent is not null) SelectedEntity = ent;
    }

    private void SyncSelectedEntityToFields()
    {
        _syncing = true;
        try
        {
            var e = SelectedEntity;
            EntityName = e?.Name ?? string.Empty;
            EntityKind = e?.Kind.ToString() ?? "Character";
            EntityColorHex = e?.ColorHex ?? "#2DD4BF";
            EntityRole = e?.Role ?? string.Empty;
            EntityAliases = e?.Aliases ?? string.Empty;
            EntitySummary = e?.Summary ?? string.Empty;
            EntityTraits = e?.Traits ?? string.Empty;
            EntityArc = e?.ArcNotes ?? string.Empty;
            RefreshEntityMentions();
            RefreshSelectedEntityRelations();
        }
        finally { _syncing = false; }
    }

    private void RefreshEntityMentions()
    {
        EntityMentions.Clear();
        if (SelectedEntity is not null)
            foreach (var m in Book.FindEntityMentions(SelectedEntity)) EntityMentions.Add(m);
    }

    private void RefreshSelectedEntityRelations()
    {
        SelectedEntityRelations.Clear();
        if (SelectedEntity is null) return;
        var byId = Book.Entities.ToDictionary(e => e.Id, e => e.Name, StringComparer.Ordinal);
        foreach (var r in Book.Relations)
        {
            if (string.Equals(r.SourceEntityId, SelectedEntity.Id, StringComparison.Ordinal))
            {
                var targetName = byId.GetValueOrDefault(r.TargetEntityId, "Unknown");
                SelectedEntityRelations.Add(new StoryRelationRow(r.Id, "→", targetName, r.Label));
            }
            else if (string.Equals(r.TargetEntityId, SelectedEntity.Id, StringComparison.Ordinal))
            {
                var srcName = byId.GetValueOrDefault(r.SourceEntityId, "Unknown");
                SelectedEntityRelations.Add(new StoryRelationRow(r.Id, "←", srcName, r.Label));
            }
        }
    }

    partial void OnEntityNameChanged(string value)
    {
        if (_syncing || SelectedEntity is null) return;
        SelectedEntity.Name = value ?? string.Empty;
        RefreshEntityListItem();
        RefreshEntityMentions();
        WebRenderVersion++;
        NotifyBookChanged();
    }
    partial void OnEntityKindChanged(string value)
    {
        if (_syncing || SelectedEntity is null) return;
        if (Enum.TryParse<StoryEntityKind>(value, true, out var k))
        {
            SelectedEntity.Kind = k;
            NotifyBookChanged();
        }
    }
    partial void OnEntityColorHexChanged(string value)
    {
        if (_syncing || SelectedEntity is null || string.IsNullOrWhiteSpace(value)) return;
        SelectedEntity.ColorHex = value;
        WebRenderVersion++;
        NotifyBookChanged();
    }
    partial void OnEntityRoleChanged(string value)
    {
        if (_syncing || SelectedEntity is null) return;
        SelectedEntity.Role = value ?? string.Empty;
        RefreshEntityListItem();
        NotifyBookChanged();
    }
    partial void OnEntityAliasesChanged(string value)
    {
        if (_syncing || SelectedEntity is null) return;
        SelectedEntity.Aliases = value ?? string.Empty;
        RefreshEntityMentions();
        NotifyBookChanged();
    }
    partial void OnEntitySummaryChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Summary = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEntityTraitsChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Traits = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEntityArcChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.ArcNotes = value ?? string.Empty; NotifyBookChanged(); } }

    [RelayCommand]
    public void SetEntityColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex)) EntityColorHex = hex;
    }

    private void RefreshEntityListItem()
    {
        if (SelectedEntity is null) return;
        var idx = Entities.IndexOf(SelectedEntity);
        if (idx >= 0)
        {
            var e = SelectedEntity;
            _syncing = true;
            Entities.RemoveAt(idx);
            Entities.Insert(idx, e);
            SelectedEntity = e;
            _syncing = false;
        }
    }

    // --- Compile Settings Auto-Sync (never lost on Ctrl+S!) ---
    private void OnCompileFieldMutated()
    {
        if (_syncing) return;
        SyncCompileFieldsToBook();
        NotifyBookChanged();
    }

    partial void OnCompileTitleChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileSubtitleChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileAuthorChanged(string value) => OnCompileFieldMutated();
    partial void OnCompilePublisherChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileIsbnChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileLanguageChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileCopyrightYearChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileDedicationChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileEpigraphChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileAcknowledgementsChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileAboutAuthorChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileThemeChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileTrimSizeChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileSceneBreakChanged(string value) => OnCompileFieldMutated();
    partial void OnCompileDropCapsChanged(bool value) { OnCompileFieldMutated(); NotifyPreviewChanged(); }
    partial void OnCompileIncludeTocChanged(bool value) => OnCompileFieldMutated();
    partial void OnCompileBodyFontChanged(string value) { OnCompileFieldMutated(); NotifyPreviewChanged(); }
    partial void OnCompileFontSizePtChanged(double value) { OnCompileFieldMutated(); NotifyPreviewChanged(); }
    partial void OnCompileLineSpacingChanged(double value) { OnCompileFieldMutated(); NotifyPreviewChanged(); }
    partial void OnCompileInsideGutterPtChanged(double value) => OnCompileFieldMutated();
    partial void OnCompileOutsideMarginPtChanged(double value) => OnCompileFieldMutated();
    partial void OnCompileFirstLineIndentPtChanged(double value) => OnCompileFieldMutated();
    partial void OnCompileCoverImagePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasCoverImage));
        OnPropertyChanged(nameof(CoverImageLabel));
        OnCompileFieldMutated();
    }

    private void NotifyPreviewChanged()
    {
        OnPropertyChanged(nameof(PreviewChapterHeading));
        OnPropertyChanged(nameof(PreviewSampleParagraph));
        OnPropertyChanged(nameof(PreviewDropCapChar));
        OnPropertyChanged(nameof(PreviewBodyAfterDropCap));
        OnPropertyChanged(nameof(PreviewPageEstimate));
        OnPropertyChanged(nameof(PreviewFontFamily));
        OnPropertyChanged(nameof(PreviewDisplayFontSize));
        OnPropertyChanged(nameof(PreviewLineHeight));
    }

    private void SyncCompileFieldsToBook()
    {
        Book.Title = string.IsNullOrWhiteSpace(CompileTitle) ? "Untitled Manuscript" : CompileTitle.Trim();
        Book.Compile.Subtitle = CompileSubtitle ?? string.Empty;
        Book.Compile.AuthorName = CompileAuthor ?? string.Empty;
        Book.Compile.Publisher = CompilePublisher ?? string.Empty;
        Book.Compile.Isbn = CompileIsbn ?? string.Empty;
        Book.Compile.Language = string.IsNullOrWhiteSpace(CompileLanguage) ? "en" : CompileLanguage.Trim();
        Book.Compile.CopyrightYear = string.IsNullOrWhiteSpace(CompileCopyrightYear) ? DateTime.Now.Year.ToString(CultureInfo.InvariantCulture) : CompileCopyrightYear.Trim();
        Book.Compile.Dedication = CompileDedication ?? string.Empty;
        Book.Compile.Epigraph = CompileEpigraph ?? string.Empty;
        Book.Compile.Acknowledgements = CompileAcknowledgements ?? string.Empty;
        Book.Compile.AboutAuthor = CompileAboutAuthor ?? string.Empty;
        Book.Compile.ThemeName = CompileTheme;
        Book.Compile.TrimSize = CompileTrimSize;
        Book.Compile.SceneBreakOrnament = string.IsNullOrWhiteSpace(CompileSceneBreak) ? "✦  ✦  ✦" : CompileSceneBreak;
        Book.Compile.UseDropCaps = CompileDropCaps;
        Book.Compile.IncludeToc = CompileIncludeToc;
        Book.Compile.CoverImagePath = string.IsNullOrWhiteSpace(CompileCoverImagePath) ? null : CompileCoverImagePath.Trim();
        Book.Compile.BodyFont = string.IsNullOrWhiteSpace(CompileBodyFont) ? "Georgia" : CompileBodyFont;
        Book.Compile.BodyFontSizePt = Math.Clamp(CompileFontSizePt, 8.5, 16.0);
        Book.Compile.LineSpacing = Math.Clamp(CompileLineSpacing, 1.1, 2.2);
        Book.Compile.InsideGutterPt = Math.Clamp(CompileInsideGutterPt, 28.0, 96.0);
        Book.Compile.OutsideMarginPt = Math.Clamp(CompileOutsideMarginPt, 24.0, 84.0);
        Book.Compile.FirstLineIndentPt = Math.Clamp(CompileFirstLineIndentPt, 0.0, 42.0);
    }

    // --- Writing Goals ---
    [RelayCommand]
    public void ApplyGoals()
    {
        if (int.TryParse(GoalManuscriptTargetText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mt) && mt >= 500)
            Book.Goals.ManuscriptTargetWords = mt;
        if (int.TryParse(GoalDailyTargetText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dt) && dt >= 50)
            Book.Goals.DailyTargetWords = dt;
        if (!string.IsNullOrWhiteSpace(GoalDeadlineIso))
            Book.Goals.DeadlineIso = GoalDeadlineIso.Trim();
        RefreshGoals();
        NotifyBookChanged();
    }

    private void RefreshGoals()
    {
        var total = Book.TotalManuscriptWords;
        var target = Math.Max(500, Book.Goals.ManuscriptTargetWords);
        var pct = Math.Min(100, (int)Math.Round(total * 100.0 / target));
        ManuscriptGoalPercent = pct;
        GoalProgressText = string.Create(CultureInfo.InvariantCulture, $"{total:N0} / {target:N0} words ({pct}%) · Today: {Book.Goals.TodayWords:N0}/{Book.Goals.DailyTargetWords:N0}");
        var streak = Book.Goals.ComputeStreakDays();
        StreakText = streak == 1 ? "1-day streak" : string.Create(CultureInfo.InvariantCulture, $"{streak}-day streak");

        if (DateOnly.TryParse(Book.Goals.DeadlineIso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
        {
            var daysLeft = Math.Max(1, due.DayNumber - DateOnly.FromDateTime(DateTime.Today).DayNumber);
            var remaining = Math.Max(0, target - total);
            var perDay = (int)Math.Ceiling(remaining / (double)daysLeft);
            GoalPaceHintText = string.Create(CultureInfo.InvariantCulture, $"{daysLeft} days left · Need ~{perDay:N0} words/day to finish by {due:yyyy-MM-dd}");
        }
        else
        {
            GoalPaceHintText = "Set a YYYY-MM-DD deadline to calculate required daily pace.";
        }
    }

    private void NotifyBookChanged()
    {
        _session.Book = Book;
        _onProjectMutated();
    }

    // --- Global Manuscript Search & Replace ---
    [RelayCommand]
    public void OpenManuscriptFind()
    {
        ActiveTab = AuthorWorkspaceTab.Draft;
        IsManuscriptFindOpen = true;
    }

    [RelayCommand]
    public void CloseManuscriptFind()
    {
        IsManuscriptFindOpen = false;
        ManuscriptSearchHits.Clear();
        ManuscriptFindStatus = string.Empty;
    }

    [RelayCommand]
    public void RunManuscriptSearch()
    {
        ManuscriptSearchHits.Clear();
        if (string.IsNullOrWhiteSpace(ManuscriptFindQuery))
        {
            ManuscriptFindStatus = string.Empty;
            return;
        }
        var hits = Book.SearchManuscript(ManuscriptFindQuery, ManuscriptFindMatchCase);
        foreach (var h in hits) ManuscriptSearchHits.Add(h);
        ManuscriptFindStatus = string.Create(CultureInfo.InvariantCulture, $"{hits.Count} match{(hits.Count == 1 ? "" : "es")} across manuscript");
    }

    [RelayCommand]
    public void ReplaceAllInManuscript()
    {
        if (string.IsNullOrEmpty(ManuscriptFindQuery)) return;
        var count = 0;
        ExecuteBookMutation("Replace All in Manuscript", () =>
        {
            count = Book.ReplaceAllInManuscript(ManuscriptFindQuery, ManuscriptReplaceQuery ?? string.Empty, ManuscriptFindMatchCase);
        });
        SyncSelectedNodeToEditor();
        RefreshCollections();
        RefreshGoals();
        RunManuscriptSearch();
        ManuscriptFindStatus = string.Create(CultureInfo.InvariantCulture, $"Replaced {count} occurrence{(count == 1 ? "" : "s")} across manuscript");
    }

    public void JumpToSceneById(string sceneId, int selectOffset = -1, int selectLength = 0)
    {
        if (string.IsNullOrWhiteSpace(sceneId)) return;
        var target = Book.Nodes.FirstOrDefault(n => !n.IsTrashed && string.Equals(n.Id, sceneId, StringComparison.Ordinal));
        if (target is not null)
        {
            IsScriveningsMode = false;
            SelectedNode = target;
            ActiveTab = AuthorWorkspaceTab.Draft;
            if (selectOffset >= 0 && selectLength > 0)
                SelectDraftSpanRequested?.Invoke(selectOffset, selectLength);
        }
    }

    public void JumpToProseIssue(ProseIssue issue) => JumpToSceneById(issue.SceneId, issue.StartOffset, issue.Length);

    [RelayCommand] public void SetStoryBibleView(string mode)
    {
        IsStoryWebView = string.Equals(mode, "Web", StringComparison.OrdinalIgnoreCase);
        IsCharacterMatrixView = !IsStoryWebView;
    }

    [RelayCommand] public void TogglePlotSwimlaneMode() => IsPlotSwimlaneMode = !IsPlotSwimlaneMode;

    public void CompareSnapshot(string snapshotId)
    {
        if (SelectedNode is null) return;
        var snap = SelectedNode.Snapshots.FirstOrDefault(s => string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (snap is null) return;
        SnapshotDiffLines.Clear();
        foreach (var line in Book.CompareSnapshotWithCurrent(SelectedNode.Id, snapshotId))
            SnapshotDiffLines.Add(line);
        SnapshotDiffTitle = $"{snap.Title} ({snap.WordCount}w) vs Current Draft ({SelectedNode.WordCount}w)";
        SnapshotDiffId = snapshotId;
        IsSnapshotDiffOpen = true;
    }

    [RelayCommand] public void CloseSnapshotDiff() => IsSnapshotDiffOpen = false;

    [RelayCommand] public void RestoreComparedSnapshot()
    {
        if (!string.IsNullOrEmpty(SnapshotDiffId))
            RestoreSnapshot(SnapshotDiffId);
        IsSnapshotDiffOpen = false;
    }

    public void NotifyInlineCardEdited()
    {
        RefreshBinderWordCounts();
        NotifyBookChanged();
    }

    public void NotifyInlineBeatEdited() => NotifyBookChanged();

    // --- Tab Switching ---
    [RelayCommand]
    public void SetTab(string tabName)
    {
        if (Enum.TryParse<AuthorWorkspaceTab>(tabName, true, out var parsed))
        {
            ActiveTab = parsed;
            if (parsed == AuthorWorkspaceTab.ProseEdit) RunProseAnalysis();
            if (parsed == AuthorWorkspaceTab.StoryBible) { RefreshCollections(); SyncSelectedEntityToFields(); }
            if (parsed == AuthorWorkspaceTab.Corkboard || parsed == AuthorWorkspaceTab.PlotGrid) RefreshCollections();
            if (parsed == AuthorWorkspaceTab.Compile) NotifyPreviewChanged();
        }
    }

    [RelayCommand] public void ToggleZenFocus() => IsZenFocusMode = !IsZenFocusMode;

    [RelayCommand]
    public void LoadSampleNovel()
    {
        Book = BookProject.CreateSampleNovel();
        _session.Book = Book;
        _lastTrackedWords = Book.TotalManuscriptWords;
        LoadFromBook();
        NotifyBookChanged();
        StatusMessage = "Loaded sample novel 'The Glass Meridian'";
    }

    // --- Binder, Corkboard & Snapshots ---
    [RelayCommand]
    public void AddChapter()
    {
        BookSceneNode? sc = null;
        ExecuteBookMutation("Add Chapter", () =>
        {
            var num = Book.Nodes.Count(n => !n.IsTrashed && n.Kind == BookNodeKind.Chapter) + 1;
            var ch = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = string.Create(CultureInfo.InvariantCulture, $"Chapter {num}"), LabelColorHex = "#6366F1" };
            sc = new BookSceneNode { ParentId = ch.Id, Kind = BookNodeKind.Scene, Title = "New Scene", Synopsis = "Outline the conflict and turning point of this scene." };
            Book.Nodes.Add(ch);
            Book.Nodes.Add(sc);
        });
        RefreshCollections();
        SelectedNode = sc;
    }

    [RelayCommand]
    public void AddScene()
    {
        BookSceneNode? sc = null;
        var currentSelected = SelectedNode;
        ExecuteBookMutation("Add Scene", () =>
        {
            var parentCh = Book.FindContainingChapter(currentSelected);
            sc = new BookSceneNode { ParentId = parentCh?.Id, Kind = BookNodeKind.Scene, Title = $"Scene {AllActiveScenes.Count + 1}", Synopsis = "Scene summary..." };
            if (parentCh is not null)
            {
                var lastIdx = Book.Nodes.IndexOf(parentCh);
                for (var i = lastIdx + 1; i < Book.Nodes.Count; i++)
                {
                    if (Book.Nodes[i].Kind == BookNodeKind.Chapter && !Book.Nodes[i].IsTrashed) break;
                    if (string.Equals(Book.Nodes[i].ParentId, parentCh.Id, StringComparison.Ordinal))
                        lastIdx = i;
                }
                Book.Nodes.Insert(lastIdx + 1, sc);
            }
            else
            {
                Book.Nodes.Add(sc);
            }
        });
        RefreshCollections();
        SelectedNode = sc;
    }

    [RelayCommand]
    public void AddFrontMatter()
    {
        BookSceneNode? fm = null;
        ExecuteBookMutation("Add Front Matter", () =>
        {
            fm = new BookSceneNode { Kind = BookNodeKind.FrontMatter, Title = "Prologue / Foreword", LabelColorHex = "#A855F7", Synopsis = "Front matter section." };
            Book.Nodes.Insert(0, fm);
        });
        RefreshCollections();
        SelectedNode = fm;
    }

    [RelayCommand]
    public void AddBackMatter()
    {
        BookSceneNode? bm = null;
        ExecuteBookMutation("Add Back Matter", () =>
        {
            bm = new BookSceneNode { Kind = BookNodeKind.BackMatter, Title = "Epilogue / Appendix", LabelColorHex = "#A855F7", Synopsis = "Back matter section." };
            Book.Nodes.Add(bm);
        });
        RefreshCollections();
        SelectedNode = bm;
    }

    [RelayCommand] public void MoveSelectedNodeUp() { if (SelectedNode is { } n) { ExecuteBookMutation("Move Node Up", () => Book.MoveNode(n.Id, true)); RefreshCollections(); } }
    [RelayCommand] public void MoveSelectedNodeDown() { if (SelectedNode is { } n) { ExecuteBookMutation("Move Node Down", () => Book.MoveNode(n.Id, false)); RefreshCollections(); } }

    [RelayCommand]
    public void TrashSelectedNode()
    {
        if (SelectedNode is null) return;
        var id = SelectedNode.Id;
        ExecuteBookMutation("Move to Trash", () => Book.TrashNode(id));
        RefreshCollections();
        SelectedNode = BinderRows.FirstOrDefault()?.Node;
    }

    [RelayCommand]
    public void EmptyTrash()
    {
        var removed = 0;
        ExecuteBookMutation("Empty Trash", () => removed = Book.EmptyTrash());
        if (removed > 0)
        {
            RefreshCollections();
            StatusMessage = $"Permanently deleted {removed} trashed item(s)";
        }
    }

    public void RestoreTrashedNode(string nodeId)
    {
        ExecuteBookMutation("Restore from Trash", () => Book.RestoreFromTrash(nodeId));
        RefreshCollections();
    }

    public void OpenCardInDraft(BookSceneNode card)
    {
        IsScriveningsMode = false;
        SelectedNode = card;
        ActiveTab = AuthorWorkspaceTab.Draft;
    }

    public void CycleCardStatus(BookSceneNode card)
    {
        ExecuteBookMutation("Cycle Scene Status", () =>
        {
            card.Status = card.Status switch
            {
                SceneStatus.Outline => SceneStatus.FirstDraft,
                SceneStatus.FirstDraft => SceneStatus.Revised,
                SceneStatus.Revised => SceneStatus.Final,
                _ => SceneStatus.Outline
            };
        });
        RefreshCollections();
    }

    public void MoveCard(BookSceneNode card, bool moveUp)
    {
        ExecuteBookMutation("Reorder Corkboard Card", () => Book.MoveNode(card.Id, moveUp));
        RefreshCollections();
    }

    [RelayCommand]
    public void TakeSnapshot()
    {
        if (SelectedNode is null) return;
        var id = SelectedNode.Id;
        BookSnapshot? snap = null;
        ExecuteBookMutation("Take Snapshot", () => snap = Book.TakeSnapshot(id));
        if (snap is not null)
        {
            SyncSelectedNodeToEditor();
            StatusMessage = $"Saved '{snap.Title}' ({snap.WordCount} words)";
        }
    }

    public void RestoreSnapshot(string snapshotId)
    {
        if (SelectedNode is null) return;
        var id = SelectedNode.Id;
        var ok = false;
        ExecuteBookMutation("Restore Snapshot", () => ok = Book.RestoreSnapshot(id, snapshotId));
        if (ok)
        {
            SyncSelectedNodeToEditor();
            RefreshBinderWordCounts();
            RefreshGoals();
            StatusMessage = "Restored snapshot (previous draft auto-backed up).";
        }
    }

    public void DeleteSnapshot(string snapshotId)
    {
        if (SelectedNode is null) return;
        var id = SelectedNode.Id;
        ExecuteBookMutation("Delete Snapshot", () => Book.DeleteSnapshot(id, snapshotId));
        SyncSelectedNodeToEditor();
    }

    // --- Cross-Suite Research Binder Links ---
    [RelayCommand]
    public async Task AttachResearchFileAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".pdf", ".docx", ".xlsx", ".fdesign", ".svg", ".png", ".jpg", ".md", ".txt"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        Book.Nodes.Add(new BookSceneNode
        {
            Kind = BookNodeKind.ResearchLink,
            Title = Path.GetFileName(path),
            ResearchFilePath = path,
            LabelColorHex = "#0EA5E9"
        });
        RefreshCollections();
        StatusMessage = $"Attached research file '{Path.GetFileName(path)}'";
        NotifyBookChanged();
    }

    public void RemoveResearchLink(string linkId)
    {
        if (Book.RemoveResearchLink(linkId))
        {
            RefreshCollections();
            NotifyBookChanged();
        }
    }

    public async Task OpenResearchLinkAsync(BookSceneNode link)
    {
        if (_openFileInShell is not null && !string.IsNullOrWhiteSpace(link.ResearchFilePath) && File.Exists(link.ResearchFilePath))
            await _openFileInShell(link.ResearchFilePath);
    }

    // --- Story Bible & Plot Grid ---
    [RelayCommand]
    public void AddEntity(string? kindStr)
    {
        var kind = Enum.TryParse<StoryEntityKind>(kindStr, true, out var parsed) ? parsed : StoryEntityKind.Character;
        var color = kind switch
        {
            StoryEntityKind.Location => "#3B82F6",
            StoryEntityKind.Faction => "#A855F7",
            StoryEntityKind.Item => "#F59E0B",
            StoryEntityKind.ResearchSource => "#10B981",
            _ => "#2DD4BF"
        };
        StoryEntity? ent = null;
        ExecuteBookMutation($"Add {kind}", () =>
        {
            ent = new StoryEntity { Kind = kind, Name = $"New {kind}", ColorHex = color };
            Book.Entities.Add(ent);
        });
        RefreshCollections();
        SelectedEntity = ent;
    }

    [RelayCommand]
    public void DeleteSelectedEntity()
    {
        if (SelectedEntity is null) return;
        var id = SelectedEntity.Id;
        ExecuteBookMutation("Delete Story Entity", () => Book.DeleteEntity(id));
        RefreshCollections();
        SelectedEntity = Entities.FirstOrDefault();
    }

    [RelayCommand]
    public void AddRelationship()
    {
        if (SelectedEntity is null || RelationTargetEntity is null || SelectedEntity.Id == RelationTargetEntity.Id) return;
        var label = string.IsNullOrWhiteSpace(NewRelationLabel) ? "Connected" : NewRelationLabel.Trim();
        var srcId = SelectedEntity.Id;
        var dstId = RelationTargetEntity.Id;
        ExecuteBookMutation("Add Relationship", () =>
            Book.Relations.Add(new StoryRelation(Guid.NewGuid().ToString("N")[..8], srcId, dstId, label)));
        RefreshCollections();
    }

    public void DeleteRelationship(string relationId)
    {
        ExecuteBookMutation("Delete Relationship", () => Book.DeleteRelation(relationId));
        RefreshCollections();
    }

    public void JumpToMentionScene(string sceneId) => JumpToSceneById(sceneId);

    [RelayCommand]
    public void ApplyBeatTemplate()
    {
        ExecuteBookMutation($"Apply {SelectedBeatTemplate}", () => Book.ApplyBeatTemplate(SelectedBeatTemplate));
        RefreshCollections();
        StatusMessage = $"Applied '{SelectedBeatTemplate}' plot structure.";
    }

    [RelayCommand]
    public void AddPlotBeat()
    {
        if (string.IsNullOrWhiteSpace(NewBeatTitle)) return;
        var ch = int.TryParse(NewBeatChapterText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCh) ? Math.Max(1, parsedCh) : 1;
        var beat = new PlotBeat
        {
            Plotline = string.IsNullOrWhiteSpace(NewBeatPlotline) ? "Main Plot" : NewBeatPlotline.Trim(),
            ChapterIndex = ch,
            Title = NewBeatTitle.Trim(),
            Description = NewBeatDesc?.Trim() ?? string.Empty,
            LinkedSceneId = NewBeatLinkedScene?.Id,
            ColorHex = "#6366F1"
        };
        ExecuteBookMutation("Add Plot Beat", () => Book.PlotBeats.Add(beat));
        NewBeatTitle = string.Empty;
        NewBeatDesc = string.Empty;
        RefreshCollections();
    }

    public void DeletePlotBeat(string beatId)
    {
        ExecuteBookMutation("Delete Plot Beat", () => Book.DeletePlotBeat(beatId));
        RefreshCollections();
    }

    // --- Prose Diagnostics ---
    partial void OnSelectedProseScopeChanged(string value) { if (!_syncing) RunProseAnalysis(); }
    partial void OnSelectedProseCategoryChanged(string value) { if (!_syncing) ApplyProseCategoryFilter(); }

    [RelayCommand]
    public void RunProseAnalysis()
    {
        ProseDiagnosticsReport report;
        if (SelectedProseScope == "Current Scene" && SelectedNode is not null && SelectedNode.Kind != BookNodeKind.Chapter)
            report = ProseDiagnosticsEngine.AnalyzeScene(SelectedNode);
        else
            report = ProseDiagnosticsEngine.AnalyzeBook(Book);

        Diagnostics = report;
        TopOverusedWords.Clear();
        foreach (var w in report.TopOverusedWords) TopOverusedWords.Add(w);

        KpiGrade = string.Create(CultureInfo.InvariantCulture, $"Grade {report.FleschKincaidGrade:0.0}");
        KpiGlue = string.Create(CultureInfo.InvariantCulture, $"{report.AvgGluePercent:0}%");
        KpiDialogue = string.Create(CultureInfo.InvariantCulture, $"{report.DialoguePercent:0}%");
        KpiPassive = report.PassiveVoiceCount.ToString(CultureInfo.InvariantCulture);
        KpiAdverbs = report.AdverbCount.ToString(CultureInfo.InvariantCulture);
        KpiFilter = report.FilterWordCount.ToString(CultureInfo.InvariantCulture);
        KpiEchoes = report.EchoCount.ToString(CultureInfo.InvariantCulture);
        KpiHard = (report.HardSentences + report.VeryHardSentences).ToString(CultureInfo.InvariantCulture);

        DiagnosticsHeadline = string.Create(CultureInfo.InvariantCulture,
            $"{report.TotalWords:N0} words · {report.SentenceCount} sentences · Flesch {report.FleschReadingEase:0.0} · Avg {report.AvgWordsPerSentence:0.0} words/sent");
        ApplyProseCategoryFilter();
        OnPropertyChanged(nameof(PacingPoints));
    }

    private void ApplyProseCategoryFilter()
    {
        ProseIssues.Clear();
        if (Diagnostics is null) return;
        foreach (var iss in Diagnostics.Issues)
        {
            var keep = SelectedProseCategory switch
            {
                "Sticky" => iss.Kind == ProseIssueKind.StickySentence,
                "Passive" => iss.Kind == ProseIssueKind.PassiveVoice,
                "Adverb" => iss.Kind == ProseIssueKind.Adverb,
                "Filter" => iss.Kind == ProseIssueKind.FilterWord,
                "Echo" => iss.Kind == ProseIssueKind.ProximityEcho,
                "Long" => iss.Kind is ProseIssueKind.HardSentence or ProseIssueKind.VeryHardSentence,
                "Dialogue" => iss.Kind == ProseIssueKind.DialogueTag,
                _ => true
            };
            if (keep) ProseIssues.Add(iss);
        }
    }

    // --- Writing Sprint Timer ---
    [RelayCommand]
    public void StartSprint(string? minutesStr)
    {
        if (!int.TryParse(minutesStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mins) || mins <= 0)
            mins = 25;
        _sprintRemainingSeconds = mins * 60;
        _sprintStartWords = Book.TotalManuscriptWords;
        IsSprintRunning = true;
        UpdateSprintDisplay();
        _sprintTimer.Start();
    }

    [RelayCommand]
    public void StopSprint()
    {
        _sprintTimer.Stop();
        IsSprintRunning = false;
        var gained = Math.Max(0, Book.TotalManuscriptWords - _sprintStartWords);
        SprintStatusText = string.Create(CultureInfo.InvariantCulture, $"Sprint stopped · +{gained} words written");
    }

    private void OnSprintTick(object? sender, EventArgs e)
    {
        if (_sprintRemainingSeconds > 0)
        {
            _sprintRemainingSeconds--;
            UpdateSprintDisplay();
        }
        else
        {
            _sprintTimer.Stop();
            IsSprintRunning = false;
            var gained = Math.Max(0, Book.TotalManuscriptWords - _sprintStartWords);
            SprintTimerText = "00:00";
            SprintStatusText = string.Create(CultureInfo.InvariantCulture, $"Sprint complete! +{gained} words!");
        }
    }

    private void UpdateSprintDisplay()
    {
        var m = _sprintRemainingSeconds / 60;
        var s = _sprintRemainingSeconds % 60;
        SprintTimerText = string.Create(CultureInfo.InvariantCulture, $"{m:D2}:{s:D2}");
        var gained = Math.Max(0, Book.TotalManuscriptWords - _sprintStartWords);
        SprintStatusText = string.Create(CultureInfo.InvariantCulture, $"Sprinting · +{gained} words");
    }

    // --- 1-Click Book Compile ---
    [RelayCommand]
    public async Task PickCoverImageAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg"]);
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            CompileCoverImagePath = path;
    }

    [RelayCommand]
    public void ClearCoverImage() => CompileCoverImagePath = string.Empty;

    [RelayCommand]
    public async Task SaveFbookAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}.fbook", ".fbook");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
        CompileStatusText = $"Saved manuscript project → {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task CompileEpubAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}.epub", ".epub");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.CompileToEpub(Book, dest));
        CompileStatusText = $"Compiled validated EPUB 3.0 ebook → {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task CompilePrintPdfAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}_Print_{Book.Compile.TrimSize}.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.CompileToPrintPdf(Book, dest));
        CompileStatusText = $"Compiled KDP Print Paperback PDF ({Book.Compile.TrimSize}) → {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task CompileShunnDocxAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}_Agent_Shunn.docx", ".docx");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.CompileToShunnDocx(Book, dest));
        CompileStatusText = $"Compiled Shunn Literary Agent manuscript → {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task CompileMarkdownAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}.md", ".md");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.CompileToMarkdown(Book, dest));
        CompileStatusText = $"Compiled Markdown manuscript → {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task CompilePlainTextAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}.txt", ".txt");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.CompileToPlainText(Book, dest));
        CompileStatusText = $"Compiled Plain Text manuscript → {Path.GetFileName(dest)}";
    }

    public void Dispose()
    {
        _proseUndoTimer?.Stop();
        _sprintTimer.Stop();
        _sprintTimer.Tick -= OnSprintTick;
        _session.BookReplaced -= OnSessionBookReplaced;
        _session.StateChanged -= OnSessionStateChanged;
    }
}
