using System.Collections.ObjectModel;
using System.Globalization;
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

    public static IReadOnlyList<string> StatusOptions { get; } = ["Outline", "FirstDraft", "Revised", "Final"];
    public static IReadOnlyList<string> EntityKindOptions { get; } = ["Character", "Location", "Faction", "Item", "ResearchSource"];
    public static IReadOnlyList<string> BeatTemplateOptions { get; } = ["Save the Cat (15 Beats)", "Three-Act Structure", "Hero's Journey (12 Stages)", "Non-Fiction Book Blueprint"];
    public static IReadOnlyList<string> CompileThemeOptions { get; } = ["Classic Literary", "Modern Thriller", "Non-Fiction Trade", "Academic Monograph"];
    public static IReadOnlyList<string> TrimSizeOptions { get; } = ["6x9", "5.5x8.5", "5x8", "A5", "A4"];
    public static IReadOnlyList<string> FocusThemeOptions { get; } = ["Midnight Ink", "Ivory Paper", "Sepia Manuscript", "Forest Slate"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftTab))]
    [NotifyPropertyChangedFor(nameof(IsCorkboardTab))]
    [NotifyPropertyChangedFor(nameof(IsPlotGridTab))]
    [NotifyPropertyChangedFor(nameof(IsStoryBibleTab))]
    [NotifyPropertyChangedFor(nameof(IsProseEditTab))]
    [NotifyPropertyChangedFor(nameof(IsCompileTab))]
    private AuthorWorkspaceTab _activeTab = AuthorWorkspaceTab.Draft;

    [ObservableProperty] private BookProject _book;
    [ObservableProperty] private BookSceneNode? _selectedNode;
    [ObservableProperty] private string _editorTitle = string.Empty;
    [ObservableProperty] private string _editorContent = string.Empty;
    [ObservableProperty] private string _editorSynopsis = string.Empty;
    [ObservableProperty] private string _editorPov = string.Empty;
    [ObservableProperty] private string _editorLocation = string.Empty;
    [ObservableProperty] private string _editorStoryDate = string.Empty;
    [ObservableProperty] private string _editorNotes = string.Empty;
    [ObservableProperty] private string _editorStatus = "FirstDraft";
    [ObservableProperty] private bool _isScriveningsMode;
    [ObservableProperty] private bool _isZenFocusMode;
    [ObservableProperty] private string _selectedFocusTheme = "Midnight Ink";

    // Story Bible
    [ObservableProperty] private StoryEntity? _selectedEntity;
    [ObservableProperty] private string _entityName = string.Empty;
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
    [ObservableProperty] private int _newBeatChapter = 1;

    // Prose Diagnostics
    [ObservableProperty] private ProseDiagnosticsReport? _diagnostics;
    [ObservableProperty] private string _diagnosticsHeadline = "Click Run Analysis to scan prose for sticky sentences, passive voice, adverbs, echoes & pacing.";

    // Goals & Sprint Timer
    [ObservableProperty] private string _goalProgressText = string.Empty;
    [ObservableProperty] private string _streakText = string.Empty;
    [ObservableProperty] private string _sprintTimerText = "25:00";
    [ObservableProperty] private bool _isSprintRunning;
    [ObservableProperty] private string _sprintStatusText = "Start a 15m or 25m sprint";

    // Compile Metadata
    [ObservableProperty] private string _compileTitle = string.Empty;
    [ObservableProperty] private string _compileSubtitle = string.Empty;
    [ObservableProperty] private string _compileAuthor = string.Empty;
    [ObservableProperty] private string _compilePublisher = string.Empty;
    [ObservableProperty] private string _compileIsbn = string.Empty;
    [ObservableProperty] private string _compileDedication = string.Empty;
    [ObservableProperty] private string _compileTheme = "Classic Literary";
    [ObservableProperty] private string _compileTrimSize = "6x9";
    [ObservableProperty] private bool _compileDropCaps = true;
    [ObservableProperty] private string _compileStatusText = "Ready to compile validated EPUB 3.0, KDP Print Paperback PDF, or Agent Shunn .docx.";
    [ObservableProperty] private string _statusMessage = "Author Studio active";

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

        LoadFromBook();
    }

    public ObservableCollection<BookSceneNode> BinderNodes { get; } = [];
    public ObservableCollection<BookSceneNode> CorkboardCards { get; } = [];
    public ObservableCollection<BookSceneNode> ResearchLinks { get; } = [];
    public ObservableCollection<BookSceneNode> TrashedNodes { get; } = [];
    public ObservableCollection<BookSnapshot> SelectedSnapshots { get; } = [];
    public ObservableCollection<StoryEntity> Entities { get; } = [];
    public ObservableCollection<StoryRelation> Relations { get; } = [];
    public ObservableCollection<EntityMention> EntityMentions { get; } = [];
    public ObservableCollection<PlotBeat> PlotBeats { get; } = [];
    public ObservableCollection<TimelineWarning> TimelineWarnings { get; } = [];
    public ObservableCollection<ProseIssue> ProseIssues { get; } = [];
    public ObservableCollection<WordFrequencyItem> TopOverusedWords { get; } = [];

    public bool IsDraftTab => ActiveTab == AuthorWorkspaceTab.Draft;
    public bool IsCorkboardTab => ActiveTab == AuthorWorkspaceTab.Corkboard;
    public bool IsPlotGridTab => ActiveTab == AuthorWorkspaceTab.PlotGrid;
    public bool IsStoryBibleTab => ActiveTab == AuthorWorkspaceTab.StoryBible;
    public bool IsProseEditTab => ActiveTab == AuthorWorkspaceTab.ProseEdit;
    public bool IsCompileTab => ActiveTab == AuthorWorkspaceTab.Compile;
    public bool HasSelectedScene => SelectedNode is { Kind: not BookNodeKind.Chapter };
    public bool HasTrashedNodes => TrashedNodes.Count > 0;
    public bool HasTimelineWarnings => TimelineWarnings.Count > 0;
    public IReadOnlyList<SentenceLengthPoint>? PacingPoints => Diagnostics?.PacingPoints;

    public string FocusCanvasBgHex => SelectedFocusTheme switch
    {
        "Ivory Paper" => "#FBF7EE",
        "Sepia Manuscript" => "#F4ECD8",
        "Forest Slate" => "#101D1B",
        _ => "#12161F"
    };

    public string FocusCanvasFgHex => SelectedFocusTheme is "Ivory Paper" or "Sepia Manuscript" ? "#1C1917" : "#E2E8F0";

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
            CompileDedication = Book.Compile.Dedication;
            CompileTheme = Book.Compile.ThemeName;
            CompileTrimSize = Book.Compile.TrimSize;
            CompileDropCaps = Book.Compile.UseDropCaps;
            RefreshCollections();
            SelectedNode = BinderNodes.FirstOrDefault(n => n.Kind == BookNodeKind.Scene) ?? BinderNodes.FirstOrDefault();
            SelectedEntity = Entities.FirstOrDefault();
        }
        finally { _syncing = false; }

        SyncSelectedNodeToEditor();
        SyncSelectedEntityToFields();
        RefreshGoals();
        RunProseAnalysis();
    }

    private void RefreshCollections()
    {
        BinderNodes.Clear();
        CorkboardCards.Clear();
        ResearchLinks.Clear();
        TrashedNodes.Clear();
        foreach (var n in Book.Nodes)
        {
            if (n.IsTrashed) { TrashedNodes.Add(n); continue; }
            if (n.Kind == BookNodeKind.ResearchLink) { ResearchLinks.Add(n); continue; }
            BinderNodes.Add(n);
            if (n.Kind is BookNodeKind.Scene or BookNodeKind.FrontMatter or BookNodeKind.BackMatter)
                CorkboardCards.Add(n);
        }

        Entities.Clear();
        foreach (var e in Book.Entities) Entities.Add(e);
        Relations.Clear();
        foreach (var r in Book.Relations) Relations.Add(r);
        PlotBeats.Clear();
        foreach (var b in Book.PlotBeats.OrderBy(x => x.ChapterIndex).ThenBy(x => x.Plotline)) PlotBeats.Add(b);
        TimelineWarnings.Clear();
        foreach (var w in Book.DetectTimelineConflicts()) TimelineWarnings.Add(w);

        OnPropertyChanged(nameof(HasTrashedNodes));
        OnPropertyChanged(nameof(HasTimelineWarnings));
        WebRenderVersion++;
    }

    partial void OnSelectedNodeChanged(BookSceneNode? value)
    {
        OnPropertyChanged(nameof(HasSelectedScene));
        SyncSelectedNodeToEditor();
    }

    private void SyncSelectedNodeToEditor()
    {
        _syncing = true;
        try
        {
            var n = SelectedNode;
            if (n is null)
            {
                EditorTitle = EditorContent = EditorSynopsis = EditorPov = EditorLocation = EditorStoryDate = EditorNotes = string.Empty;
                SelectedSnapshots.Clear();
                return;
            }
            EditorTitle = n.Title;
            EditorSynopsis = n.Synopsis;
            EditorPov = n.PovCharacter;
            EditorLocation = n.Location;
            EditorStoryDate = n.StoryDate;
            EditorNotes = n.Notes;
            EditorStatus = n.Status.ToString();

            if (IsScriveningsMode && n.Kind == BookNodeKind.Chapter)
            {
                var childScenes = Book.Nodes.Where(x => !x.IsTrashed && x.ParentId == n.Id && x.Kind == BookNodeKind.Scene);
                EditorContent = string.Join("\n\n─── ✦ ───\n\n", childScenes.Select(s => $"## {s.Title}\n\n{s.Content}"));
            }
            else
            {
                EditorContent = n.Content;
            }

            SelectedSnapshots.Clear();
            foreach (var sn in n.Snapshots) SelectedSnapshots.Add(sn);
        }
        finally { _syncing = false; }
    }

    partial void OnIsScriveningsModeChanged(bool value) => SyncSelectedNodeToEditor();

    partial void OnEditorTitleChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        SelectedNode.Title = value ?? string.Empty;
        RefreshCollections();
        NotifyBookChanged();
    }

    partial void OnEditorContentChanged(string value)
    {
        if (_syncing || SelectedNode is null || (IsScriveningsMode && SelectedNode.Kind == BookNodeKind.Chapter)) return;
        SelectedNode.Content = value ?? string.Empty;
        var total = Book.TotalManuscriptWords;
        if (total > _lastTrackedWords) Book.Goals.RecordSessionWords(total - _lastTrackedWords);
        _lastTrackedWords = total;
        RefreshGoals();
        NotifyBookChanged();
    }

    partial void OnEditorSynopsisChanged(string value) { if (!_syncing && SelectedNode is not null) { SelectedNode.Synopsis = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorPovChanged(string value) { if (!_syncing && SelectedNode is not null) { SelectedNode.PovCharacter = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorLocationChanged(string value) { if (!_syncing && SelectedNode is not null) { SelectedNode.Location = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEditorStoryDateChanged(string value)
    {
        if (_syncing || SelectedNode is null) return;
        SelectedNode.StoryDate = value ?? string.Empty;
        TimelineWarnings.Clear();
        foreach (var w in Book.DetectTimelineConflicts()) TimelineWarnings.Add(w);
        OnPropertyChanged(nameof(HasTimelineWarnings));
        NotifyBookChanged();
    }
    partial void OnEditorNotesChanged(string value) { if (!_syncing && SelectedNode is not null) { SelectedNode.Notes = value ?? string.Empty; NotifyBookChanged(); } }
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

    partial void OnSelectedEntityChanged(StoryEntity? value) => SyncSelectedEntityToFields();

    private void SyncSelectedEntityToFields()
    {
        _syncing = true;
        try
        {
            var e = SelectedEntity;
            EntityName = e?.Name ?? string.Empty;
            EntityRole = e?.Role ?? string.Empty;
            EntityAliases = e?.Aliases ?? string.Empty;
            EntitySummary = e?.Summary ?? string.Empty;
            EntityTraits = e?.Traits ?? string.Empty;
            EntityArc = e?.ArcNotes ?? string.Empty;
            EntityMentions.Clear();
            if (e is not null)
                foreach (var m in Book.FindEntityMentions(e)) EntityMentions.Add(m);
        }
        finally { _syncing = false; }
    }

    partial void OnEntityNameChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Name = value ?? string.Empty; WebRenderVersion++; NotifyBookChanged(); } }
    partial void OnEntityRoleChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Role = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEntityAliasesChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Aliases = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEntitySummaryChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Summary = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEntityTraitsChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.Traits = value ?? string.Empty; NotifyBookChanged(); } }
    partial void OnEntityArcChanged(string value) { if (!_syncing && SelectedEntity is not null) { SelectedEntity.ArcNotes = value ?? string.Empty; NotifyBookChanged(); } }

    private void SyncCompileFieldsToBook()
    {
        Book.Title = string.IsNullOrWhiteSpace(CompileTitle) ? "Untitled Manuscript" : CompileTitle.Trim();
        Book.Compile.Subtitle = CompileSubtitle ?? string.Empty;
        Book.Compile.AuthorName = CompileAuthor ?? string.Empty;
        Book.Compile.Publisher = CompilePublisher ?? string.Empty;
        Book.Compile.Isbn = CompileIsbn ?? string.Empty;
        Book.Compile.Dedication = CompileDedication ?? string.Empty;
        Book.Compile.ThemeName = CompileTheme;
        Book.Compile.TrimSize = CompileTrimSize;
        Book.Compile.UseDropCaps = CompileDropCaps;
    }

    private void RefreshGoals()
    {
        var total = Book.TotalManuscriptWords;
        var target = Math.Max(1000, Book.Goals.ManuscriptTargetWords);
        var pct = Math.Min(100, (int)Math.Round(total * 100.0 / target));
        GoalProgressText = string.Create(CultureInfo.InvariantCulture, $"{total:N0} / {target:N0} words ({pct}%) · Today: {Book.Goals.TodayWords:N0}/{Book.Goals.DailyTargetWords:N0}");
        var streak = Book.Goals.ComputeStreakDays();
        StreakText = streak == 1 ? "1-day streak" : string.Create(CultureInfo.InvariantCulture, $"{streak}-day streak");
    }

    private void NotifyBookChanged()
    {
        _session.Book = Book;
        _onProjectMutated();
    }

    // --- Tab Switching ---
    [RelayCommand] public void SetTab(string tabName)
    {
        if (Enum.TryParse<AuthorWorkspaceTab>(tabName, true, out var parsed))
        {
            ActiveTab = parsed;
            if (parsed == AuthorWorkspaceTab.ProseEdit) RunProseAnalysis();
            if (parsed == AuthorWorkspaceTab.StoryBible) SyncSelectedEntityToFields();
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
        StatusMessage = "Loaded sample novel 'The Glass Meridian'";
    }

    // --- Binder, Corkboard & Snapshots ---
    [RelayCommand]
    public void AddChapter()
    {
        var num = Book.Nodes.Count(n => !n.IsTrashed && n.Kind == BookNodeKind.Chapter) + 1;
        var ch = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = string.Create(CultureInfo.InvariantCulture, $"Chapter {num}"), LabelColorHex = "#6366F1" };
        var sc = new BookSceneNode { ParentId = ch.Id, Kind = BookNodeKind.Scene, Title = "New Scene", Synopsis = "Outline the conflict and turning point of this scene." };
        Book.Nodes.Add(ch);
        Book.Nodes.Add(sc);
        RefreshCollections();
        SelectedNode = sc;
        NotifyBookChanged();
    }

    [RelayCommand]
    public void AddScene()
    {
        var parentCh = SelectedNode?.Kind == BookNodeKind.Chapter ? SelectedNode.Id : SelectedNode?.ParentId;
        var sc = new BookSceneNode { ParentId = parentCh, Kind = BookNodeKind.Scene, Title = $"Scene {CorkboardCards.Count + 1}", Synopsis = "Scene summary..." };
        Book.Nodes.Add(sc);
        RefreshCollections();
        SelectedNode = sc;
        NotifyBookChanged();
    }

    [RelayCommand] public void MoveSelectedNodeUp() { if (SelectedNode is not null && Book.MoveNode(SelectedNode.Id, true)) { RefreshCollections(); NotifyBookChanged(); } }
    [RelayCommand] public void MoveSelectedNodeDown() { if (SelectedNode is not null && Book.MoveNode(SelectedNode.Id, false)) { RefreshCollections(); NotifyBookChanged(); } }

    [RelayCommand]
    public void TrashSelectedNode()
    {
        if (SelectedNode is null) return;
        Book.TrashNode(SelectedNode.Id);
        RefreshCollections();
        SelectedNode = BinderNodes.FirstOrDefault();
        NotifyBookChanged();
    }

    public void RestoreTrashedNode(string nodeId)
    {
        Book.RestoreFromTrash(nodeId);
        RefreshCollections();
        NotifyBookChanged();
    }

    public void OpenCardInDraft(BookSceneNode card)
    {
        SelectedNode = card;
        ActiveTab = AuthorWorkspaceTab.Draft;
    }

    [RelayCommand]
    public void TakeSnapshot()
    {
        if (SelectedNode is null) return;
        var snap = Book.TakeSnapshot(SelectedNode.Id);
        if (snap is not null)
        {
            SyncSelectedNodeToEditor();
            StatusMessage = $"Saved '{snap.Title}' ({snap.WordCount} words)";
            NotifyBookChanged();
        }
    }

    public void RestoreSnapshot(string snapshotId)
    {
        if (SelectedNode is null) return;
        if (Book.RestoreSnapshot(SelectedNode.Id, snapshotId))
        {
            SyncSelectedNodeToEditor();
            StatusMessage = "Restored snapshot (previous draft auto-backed up).";
            NotifyBookChanged();
        }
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
        var ent = new StoryEntity { Kind = kind, Name = $"New {kind}", ColorHex = color };
        Book.Entities.Add(ent);
        RefreshCollections();
        SelectedEntity = ent;
        NotifyBookChanged();
    }

    [RelayCommand]
    public void AddRelationship()
    {
        if (SelectedEntity is null || RelationTargetEntity is null || SelectedEntity.Id == RelationTargetEntity.Id) return;
        var label = string.IsNullOrWhiteSpace(NewRelationLabel) ? "Connected" : NewRelationLabel.Trim();
        Book.Relations.Add(new StoryRelation(Guid.NewGuid().ToString("N")[..8], SelectedEntity.Id, RelationTargetEntity.Id, label));
        RefreshCollections();
        NotifyBookChanged();
    }

    public void JumpToMentionScene(string sceneId)
    {
        var target = Book.Nodes.FirstOrDefault(n => string.Equals(n.Id, sceneId, StringComparison.Ordinal));
        if (target is not null) { SelectedNode = target; ActiveTab = AuthorWorkspaceTab.Draft; }
    }

    [RelayCommand]
    public void ApplyBeatTemplate()
    {
        Book.ApplyBeatTemplate(SelectedBeatTemplate);
        RefreshCollections();
        StatusMessage = $"Applied '{SelectedBeatTemplate}' plot structure.";
        NotifyBookChanged();
    }

    [RelayCommand]
    public void AddPlotBeat()
    {
        if (string.IsNullOrWhiteSpace(NewBeatTitle)) return;
        Book.PlotBeats.Add(new PlotBeat
        {
            Plotline = string.IsNullOrWhiteSpace(NewBeatPlotline) ? "Main Plot" : NewBeatPlotline.Trim(),
            ChapterIndex = Math.Max(1, NewBeatChapter),
            Title = NewBeatTitle.Trim(),
            Description = NewBeatDesc?.Trim() ?? string.Empty
        });
        NewBeatTitle = string.Empty;
        NewBeatDesc = string.Empty;
        RefreshCollections();
        NotifyBookChanged();
    }

    // --- Prose Diagnostics ---
    [RelayCommand]
    public void RunProseAnalysis()
    {
        var scenes = Book.ActiveScenes.Select(s => (s.Title, s.Content));
        var report = ProseDiagnosticsEngine.Analyze(scenes);
        Diagnostics = report;
        ProseIssues.Clear();
        foreach (var iss in report.Issues) ProseIssues.Add(iss);
        TopOverusedWords.Clear();
        foreach (var w in report.TopOverusedWords) TopOverusedWords.Add(w);
        DiagnosticsHeadline = string.Create(CultureInfo.InvariantCulture,
            $"Grade {report.FleschKincaidGrade:0.0} (Flesch {report.FleschReadingEase:0.0}) · Glue {report.AvgGluePercent:0}% · Dialogue {report.DialoguePercent:0}% · {report.PassiveVoiceCount} Passive · {report.AdverbCount} Adverbs · {report.EchoCount} Echoes");
        OnPropertyChanged(nameof(PacingPoints));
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
    public async Task SaveFbookAsync()
    {
        SyncCompileFieldsToBook();
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}.fbook", ".fbook");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.SaveFbook(Book, dest));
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
        var dest = await _fileDialogService.ShowSaveFileAsync($"{Book.Title}_AgentSubmission.docx", ".docx");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => BookCompileEngine.CompileToShunnDocx(Book, dest));
        CompileStatusText = $"Compiled Shunn Agent Manuscript (.docx) → {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    public void Dispose()
    {
        _sprintTimer.Stop();
        _sprintTimer.Tick -= OnSprintTick;
    }
}
