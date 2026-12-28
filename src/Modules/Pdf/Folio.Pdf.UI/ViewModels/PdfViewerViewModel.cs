using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Services;
using Folio.Pdf.UI.Controls;
using Folio.Pdf.UI.Models;
using Folio.UI.Abstractions;

namespace Folio.Pdf.UI.ViewModels;

public sealed record PdfAnnotationSummaryItem(
    string PageId,
    int PageNumber,
    PdfAnnotation Annotation,
    string KindLabel,
    string DetailText);

public sealed partial class PdfFormFieldItem : ObservableObject
{
    private readonly Action<string, string, bool> _onChanged;

    [ObservableProperty]
    private string _value;

    [ObservableProperty]
    private bool _isChecked;

    public PdfFormFieldItem(PdfFormFieldInfo info, Action<string, string, bool> onChanged)
    {
        Name = info.Name;
        Kind = info.Kind;
        IsCheckBox = info.IsCheckBox || info.Kind == PdfFormFieldKind.CheckBox;
        Options = info.Options ?? [];
        _value = info.Value;
        _isChecked = info.IsChecked;
        _onChanged = onChanged;
    }

    public string Name { get; }
    public PdfFormFieldKind Kind { get; }
    public IReadOnlyList<string> Options { get; }
    public bool IsCheckBox { get; }
    public bool IsChoiceField => Kind is PdfFormFieldKind.Dropdown or PdfFormFieldKind.RadioGroup && Options.Count > 0;
    public bool IsSignatureField => Kind == PdfFormFieldKind.Signature;
    public bool IsTextField => !IsCheckBox && !IsChoiceField && !IsSignatureField;
    public string KindBadge => Kind.ToString().ToUpperInvariant();

    partial void OnValueChanged(string value) => _onChanged(Name, value ?? string.Empty, IsChecked);
    partial void OnIsCheckedChanged(bool value) => _onChanged(Name, Value ?? string.Empty, value);
}

public sealed partial class PdfViewerViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 3.0;
    private const double ZoomStep = 0.15;
    private const double PageVerticalSpacing = 20.0;
    private const double PointsToDip = 96.0 / 72.0;

    private readonly PdfDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private CancellationTokenSource? _searchCts;
    private IReadOnlyList<PdfSearchMatch> _allMatches = Array.Empty<PdfSearchMatch>();
    private string? _selectedAnnotationPageId;
    private PdfAnnotation? _selectedAnnotation;
    private string? _pendingTextPageId;
    private string? _editingTextAnnotationId;
    private double _pendingTextX;
    private double _pendingTextY;
    private PdfTextSelectionResult? _selectedTextResult;

    private double _lastViewportTop;
    private double _lastViewportHeight = 800;
    private double _lastViewportWidth = 900;
    private int _firstVisibleIndex = -1;
    private int _lastVisibleIndex = -1;
    private bool _syncingPages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    private double _zoomFactor = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMovePageUp))]
    [NotifyPropertyChangedFor(nameof(CanMovePageDown))]
    private int _currentPage = 1;

    [ObservableProperty]
    private string _pageInputText = "1";

    [ObservableProperty]
    private bool _isThumbnailRailVisible = true;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private PdfPageViewModel? _selectedThumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectTool))]
    [NotifyPropertyChangedFor(nameof(IsHighlightTool))]
    [NotifyPropertyChangedFor(nameof(IsTextTool))]
    [NotifyPropertyChangedFor(nameof(IsRectTool))]
    [NotifyPropertyChangedFor(nameof(IsEllipseTool))]
    [NotifyPropertyChangedFor(nameof(IsArrowTool))]
    [NotifyPropertyChangedFor(nameof(IsInkTool))]
    [NotifyPropertyChangedFor(nameof(IsWhiteoutTool))]
    [NotifyPropertyChangedFor(nameof(IsCropTool))]
    [NotifyPropertyChangedFor(nameof(IsStampTool))]
    [NotifyPropertyChangedFor(nameof(IsRedactTool))]
    [NotifyPropertyChangedFor(nameof(IsTextSelectTool))]
    [NotifyPropertyChangedFor(nameof(IsMeasureTool))]
    [NotifyPropertyChangedFor(nameof(IsStickyNoteTool))]
    [NotifyPropertyChangedFor(nameof(IsFormFieldTool))]
    private PdfEditTool _activeTool = PdfEditTool.Select;

    [ObservableProperty]
    private string _activeColorHex = "#EF4444";

    [ObservableProperty]
    private double _activeStrokeWidth = 2.0;

    [ObservableProperty]
    private double _activeTextFontSize = 14.0;

    [ObservableProperty]
    private string _activeStampLabel = "APPROVED";

    [ObservableProperty]
    private bool _invertColors;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpreadMaxWidth))]
    private bool _isTwoUpMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowThumbnailsTab))]
    [NotifyPropertyChangedFor(nameof(ShowOutlineTab))]
    [NotifyPropertyChangedFor(nameof(ShowNotesTab))]
    private int _sidebarTabIndex;

    [ObservableProperty]
    private string _splitRangeInput = "1-2";

    [ObservableProperty]
    private int _splitChunkSize = 2;

    [ObservableProperty]
    private string _editableTitle = string.Empty;

    [ObservableProperty]
    private string _editableAuthor = string.Empty;

    [ObservableProperty]
    private string _editableSubject = string.Empty;

    [ObservableProperty]
    private double _watermarkOpacity = 0.22;

    [ObservableProperty]
    private double _watermarkAngle = -35;

    [ObservableProperty]
    private double _watermarkFontSize = 54;

    [ObservableProperty]
    private string? _selectedAnnotationId;

    [ObservableProperty]
    private bool _isSearchOpen;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _useRegexSearch;

    [ObservableProperty]
    private string _searchStatusLabel = string.Empty;

    [ObservableProperty]
    private int _activeMatchGlobalIndex = -1;

    [ObservableProperty]
    private bool _hasSelectedText;

    [ObservableProperty]
    private string _selectedTextPreview = string.Empty;

    [ObservableProperty]
    private bool _isTextInputOpen;

    [ObservableProperty]
    private string _pendingTextValue = string.Empty;

    [ObservableProperty]
    private string _watermarkInput = "CONFIDENTIAL";

    [ObservableProperty]
    private bool _isSaving;

    [ObservableProperty]
    private bool _isSignaturePadOpen;

    [ObservableProperty]
    private string _typedSignatureName = string.Empty;

    [ObservableProperty]
    private string _signatureInkHex = "#0F172A";

    [ObservableProperty]
    private string _batesPrefixInput = "LEGAL";

    [ObservableProperty]
    private int _batesStartNumber = 1;

    [ObservableProperty]
    private int _batesDigits = 6;

    [ObservableProperty]
    private string _headerLeftInput = string.Empty;

    [ObservableProperty]
    private string _headerCenterInput = string.Empty;

    [ObservableProperty]
    private string _headerRightInput = string.Empty;

    [ObservableProperty]
    private string _footerLeftInput = string.Empty;

    [ObservableProperty]
    private string _footerCenterInput = string.Empty;

    [ObservableProperty]
    private string _footerRightInput = string.Empty;

    [ObservableProperty]
    private bool _isBatchPanelOpen;

    [ObservableProperty]
    private bool _batchOptimize = true;

    [ObservableProperty]
    private string _batchWatermark = string.Empty;

    [ObservableProperty]
    private string _batchBatesPrefix = string.Empty;

    [ObservableProperty]
    private string _batchPassword = string.Empty;

    [ObservableProperty]
    private string _batchStatusText = string.Empty;

    [ObservableProperty]
    private string _newBookmarkTitle = string.Empty;

    [ObservableProperty]
    private bool _isPreflightOpen;

    [ObservableProperty]
    private string _preflightSummary = string.Empty;

    [ObservableProperty]
    private bool _isPasswordPromptOpen;

    [ObservableProperty]
    private string _unlockPasswordInput = string.Empty;

    [ObservableProperty]
    private string _unlockErrorText = string.Empty;

    [ObservableProperty]
    private bool _isPageOrganizerOpen;

    [ObservableProperty]
    private string _newFormFieldKind = "Text";

    [ObservableProperty]
    private string _newFormFieldName = "Applicant.FullName";

    [ObservableProperty]
    private string _newFormFieldOptions = "Option A, Option B, Option C";

    [ObservableProperty]
    private string _stickyReplyInput = string.Empty;

    [ObservableProperty]
    private string _selectedStickyNoteText = string.Empty;

    [ObservableProperty]
    private string _selectedStickyNoteAuthor = string.Empty;

    [ObservableProperty]
    private bool _selectedStickyNoteResolved;

    [ObservableProperty]
    private bool _isSelectedStickyNote;

    public ObservableCollection<StickyNoteReply> SelectedStickyReplies { get; } = [];
    public string ResolveStickyButtonText => SelectedStickyNoteResolved ? "Reopen" : "Resolve ✓";

    public static IReadOnlyList<string> FormFieldKindOptions { get; } = ["Text", "CheckBox", "RadioGroup", "Dropdown", "Signature"];

    public ObservableCollection<PdfPreflightCheck> PreflightChecks { get; } = [];

    public PdfViewerViewModel(
        PdfDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _isPasswordPromptOpen = session.IsLocked;

        _session.PagesChanged += OnSessionPagesChanged;
        _session.AnnotationsChanged += OnSessionAnnotationsChanged;
        _session.StateChanged += OnSessionStateChanged;

        SyncMetadataFields();
        SyncBookmarks();
        SyncFormFields();
        RebuildOrSyncPages();
        UpdateTelemetry();
    }

    public event EventHandler<double>? ScrollToOffsetRequested;
    public event EventHandler? FocusSearchRequested;
    public event EventHandler? FocusTextInputRequested;

    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];
    public ObservableCollection<PdfBookmarkItem> Bookmarks { get; } = [];
    public ObservableCollection<PdfAnnotationSummaryItem> AnnotationItems { get; } = [];
    public ObservableCollection<PdfFormFieldItem> FormFields { get; } = [];
    public ObservableCollection<SavedSignatureItem> SavedSignatures { get; } = [];
    public bool HasSavedSignatures => SavedSignatures.Count > 0;
    public bool HasBates => _session.Model.Bates is not null;
    public bool HasHeaderFooter => _session.Model.HeaderFooter is { IsEmpty: false };
    public bool HasBookmarks => Bookmarks.Count > 0;
    public bool NoBookmarks => Bookmarks.Count == 0;
    public bool HasAnnotationItems => AnnotationItems.Count > 0;
    public bool NoAnnotationItems => AnnotationItems.Count == 0;
    public bool HasSearchMatches => _allMatches.Count > 0;
    public bool HasFormFields => FormFields.Count > 0;
    public bool NoFormFields => FormFields.Count == 0;
    public double SpreadMaxWidth
    {
        get
        {
            var maxW = Pages.Count > 0 ? Pages.Max(p => p.DisplayWidth) : 800;
            return IsTwoUpMode ? (maxW * 2.0 + 60.0) : (maxW + 30.0);
        }
    }
    public bool ShowThumbnailsTab => SidebarTabIndex == 0;
    public bool ShowOutlineTab => SidebarTabIndex == 1;
    public bool ShowNotesTab => SidebarTabIndex == 2;
    public int PageCount => Pages.Count;
    public bool AddPageNumbers
    {
        get => _session.Model.AddPageNumbers;
        set
        {
            _session.SetAddPageNumbers(value);
            OnPropertyChanged();
            UpdatePageNumberFooters();
        }
    }
    public bool CanDeletePage => Pages.Count > 1;
    public bool CanMovePageUp => CurrentPage > 1;
    public bool CanMovePageDown => CurrentPage < Pages.Count;
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public bool IsDirty => _session.IsDirty;
    public bool HasPendingRedactions => _session.HasPendingRedactions;
    public bool HasWatermark => _session.Model.Watermark is not null;
    public bool HasSelectedAnnotation => _selectedAnnotation is not null;

    public bool IsSelectTool => ActiveTool == PdfEditTool.Select;
    public bool IsHighlightTool => ActiveTool == PdfEditTool.Highlight;
    public bool IsTextTool => ActiveTool == PdfEditTool.Text;
    public bool IsRectTool => ActiveTool == PdfEditTool.Rectangle;
    public bool IsEllipseTool => ActiveTool == PdfEditTool.Ellipse;
    public bool IsArrowTool => ActiveTool == PdfEditTool.Arrow;
    public bool IsInkTool => ActiveTool == PdfEditTool.Ink;
    public bool IsWhiteoutTool => ActiveTool == PdfEditTool.Whiteout;
    public bool IsCropTool => ActiveTool == PdfEditTool.Crop;
    public bool IsStampTool => ActiveTool == PdfEditTool.Stamp;
    public bool IsRedactTool => ActiveTool == PdfEditTool.Redact;
    public bool IsTextSelectTool => ActiveTool == PdfEditTool.TextSelect;
    public bool IsMeasureTool => ActiveTool == PdfEditTool.Measure;
    public bool IsStickyNoteTool => ActiveTool == PdfEditTool.StickyNote;
    public bool IsFormFieldTool => ActiveTool == PdfEditTool.FormField;
    public string SelectedTextFull => _selectedTextResult?.Text ?? string.Empty;

    public string ZoomLabel => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(ZoomFactor * 100):0}%");
    public string FileName => _session.Title;
    public string DocumentTitle => _session.Model.Metadata.Title ?? "Untitled";
    public string DocumentAuthor => _session.Model.Metadata.Author ?? "Unknown";
    public string FileSizeLabel => FormatBytes(_session.Model.Metadata.FileSizeBytes);
    public string PageSizeLabel => Pages.Count == 0
        ? "—"
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(Pages[0].WidthPoints):0} × {Math.Round(Pages[0].HeightPoints):0} pt ({DescribePaperSize(Pages[0].WidthPoints, Pages[0].HeightPoints)})");

    partial void OnZoomFactorChanged(double value)
    {
        foreach (var page in Pages)
            page.UpdateZoom(value);
        OnPropertyChanged(nameof(SpreadMaxWidth));
        ScheduleVisibleRenders(forceCurrentViewport: true);
    }

    partial void OnIsTwoUpModeChanged(bool value)
    {
        ScheduleVisibleRenders(forceCurrentViewport: true);
    }

    partial void OnIsThumbnailRailVisibleChanged(bool value)
    {
        if (value)
            ScheduleVisibleRenders(forceCurrentViewport: true);
    }

    partial void OnSelectedThumbnailChanged(PdfPageViewModel? value)
    {
        if (!_syncingPages && value is not null && value.DisplayNumber != CurrentPage)
            GoToPage(value.DisplayNumber);
    }

    partial void OnActiveToolChanged(PdfEditTool value)
    {
        if (value != PdfEditTool.Select)
            ClearSelection();
        if (value != PdfEditTool.Text)
            IsTextInputOpen = false;
    }

    partial void OnSearchQueryChanged(string value)
    {
        _ = RunSearchAsync(value);
    }

    partial void OnUseRegexSearchChanged(bool value)
    {
        if (!string.IsNullOrWhiteSpace(SearchQuery))
            _ = RunSearchAsync(SearchQuery);
    }

    [RelayCommand]
    public void SetTool(string toolName)
    {
        if (Enum.TryParse<PdfEditTool>(toolName, ignoreCase: true, out var parsed))
        {
            ActiveTool = parsed;
            if (parsed == PdfEditTool.Highlight && ActiveColorHex == "#EF4444")
                ActiveColorHex = "#FACC15";
        }
    }

    [RelayCommand]
    public void SetColor(string hex) => ActiveColorHex = hex;

    [RelayCommand]
    public void SetStrokeWidth(string widthText)
    {
        if (double.TryParse(widthText, NumberStyles.Float, CultureInfo.InvariantCulture, out var w))
            ActiveStrokeWidth = Math.Clamp(w, 1.0, 8.0);
    }

    [RelayCommand]
    public void SetTextFontSize(string sizeText)
    {
        if (double.TryParse(sizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            ActiveTextFontSize = Math.Clamp(s, 9.0, 36.0);
    }

    [RelayCommand]
    public void SetStamp(string label)
    {
        ActiveStampLabel = label;
        ActiveTool = PdfEditTool.Stamp;
    }

    [RelayCommand]
    public void ToggleInvertColors()
    {
        InvertColors = !InvertColors;
        ScheduleVisibleRenders(forceCurrentViewport: true);
    }

    [RelayCommand]
    public void ToggleTwoUp() => IsTwoUpMode = !IsTwoUpMode;

    [RelayCommand]
    public void OpenSignaturePad()
    {
        RefreshSavedSignatures();
        IsSignaturePadOpen = true;
    }

    [RelayCommand]
    public void CloseSignaturePad() => IsSignaturePadOpen = false;

    [RelayCommand]
    public void SetSignatureInk(string hex) => SignatureInkHex = hex;

    public void RefreshSavedSignatures()
    {
        SavedSignatures.Clear();
        foreach (var item in SignatureStore.LoadAll())
            SavedSignatures.Add(item);
        OnPropertyChanged(nameof(HasSavedSignatures));
    }

    public void PlaceSignatureBytes(byte[] pngBytes, bool saveToStore = false, string? label = null)
    {
        if (pngBytes.Length == 0 || CurrentPage < 1 || CurrentPage > _session.PageCount) return;
        if (saveToStore)
        {
            SignatureStore.Save(label ?? "Signature", pngBytes);
            RefreshSavedSignatures();
        }
        var page = _session.Model.Pages[CurrentPage - 1];
        const double nw = 0.28;
        const double nh = 0.085;
        var ann = new ImageStampAnnotation(Guid.NewGuid().ToString("N"), new NormalizedRect(0.36, 0.72, nw, nh), pngBytes);
        _session.AddAnnotation(page.Id, ann);
        IsSignaturePadOpen = false;
        ActiveTool = PdfEditTool.Select;
        TelemetryText = "Signature placed — drag to position, then Save";
    }

    [RelayCommand]
    public void DeleteSavedSignature(string filePath)
    {
        SignatureStore.Delete(filePath);
        RefreshSavedSignatures();
    }

    public void OnCropBoxDrawn(string pageId, NormalizedRect crop)
    {
        var idx = _session.Model.Pages.FindIndex(p => p.Id == pageId);
        if (idx < 0) return;
        _session.SetPageCrop(idx, crop);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Visual crop set on page {idx + 1} (Save to commit)");
    }

    [RelayCommand]
    public void ApplyCurrentCropToAllPages()
    {
        if (CurrentPage < 1 || CurrentPage > _session.PageCount) return;
        var crop = _session.Model.Pages[CurrentPage - 1].CropBox ?? new NormalizedRect(0.06, 0.06, 0.88, 0.88);
        _session.SetCropAllPages(crop);
        TelemetryText = "Applied crop box to all pages (Save to commit)";
    }

    [RelayCommand]
    public void ResetAllCrops()
    {
        _session.SetCropAllPages(null);
        TelemetryText = "Cleared crop boxes on all pages";
    }

    [RelayCommand]
    public void ApplyBates()
    {
        if (string.IsNullOrWhiteSpace(BatesPrefixInput)) return;
        var start = Math.Max(0, BatesStartNumber);
        var digits = Math.Clamp(BatesDigits, 1, 10);
        _session.SetBates(new PdfBatesOptions(BatesPrefixInput.Trim(), start, digits));
        OnPropertyChanged(nameof(HasBates));
        UpdatePageNumberFooters();
        TelemetryText = $"Bates numbering set: {BatesPrefixInput.Trim()}-{start.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0')}…";
    }

    [RelayCommand]
    public void ClearBates()
    {
        _session.SetBates(null);
        OnPropertyChanged(nameof(HasBates));
        UpdatePageNumberFooters();
        TelemetryText = "Cleared Bates numbering";
    }

    [RelayCommand]
    public void ApplyHeaderFooter()
    {
        var opts = new PdfHeaderFooterOptions(
            HeaderLeftInput.Trim(), HeaderCenterInput.Trim(), HeaderRightInput.Trim(),
            FooterLeftInput.Trim(), FooterCenterInput.Trim(), FooterRightInput.Trim());
        _session.SetHeaderFooter(opts.IsEmpty ? null : opts);
        OnPropertyChanged(nameof(HasHeaderFooter));
        TelemetryText = opts.IsEmpty ? "Cleared headers & footers" : "Custom headers & footers set (Save to commit)";
    }

    [RelayCommand]
    public void ClearHeaderFooter()
    {
        HeaderLeftInput = HeaderCenterInput = HeaderRightInput = string.Empty;
        FooterLeftInput = FooterCenterInput = FooterRightInput = string.Empty;
        _session.SetHeaderFooter(null);
        OnPropertyChanged(nameof(HasHeaderFooter));
        TelemetryText = "Cleared headers & footers";
    }

    [RelayCommand]
    public async Task SanitizePrivacyCopyAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_sanitized.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        IsSaving = true;
        try
        {
            var zeroLeaks = await _session.SanitizePrivacyAsync(dest);
            TelemetryText = zeroLeaks
                ? $"Sanitized & Verified Zero Leaks: {Path.GetFileName(dest)}"
                : $"Sanitized copy saved: {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    public void InsertBlankPage()
    {
        _session.InsertBlankPage(CurrentPage);
        GoToPage(CurrentPage + 1);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Inserted blank page at {CurrentPage}");
    }

    [RelayCommand]
    public void DuplicateCurrentPage()
    {
        if (CurrentPage < 1 || CurrentPage > _session.PageCount) return;
        _session.DuplicatePage(CurrentPage - 1);
        GoToPage(CurrentPage + 1);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Duplicated page {CurrentPage - 1}");
    }

    [RelayCommand]
    public void ReverseAllPages()
    {
        if (_session.PageCount <= 1) return;
        _session.ReverseAllPages();
        GoToPage(1);
        TelemetryText = "Reversed page order";
    }

    [RelayCommand]
    public async Task SplitEveryNPagesAsync()
    {
        var n = Math.Clamp(SplitChunkSize, 1, Math.Max(1, PageCount));
        var folder = await _fileDialogService.ShowOpenFolderAsync($"Split Every {n} Page(s) Into Folder");
        if (string.IsNullOrWhiteSpace(folder)) return;
        var chunks = await _session.SplitEveryNPagesAsync(n, folder);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Split into {chunks} PDF files (every {n} pages)");
    }

    [RelayCommand]
    public async Task ExportToDocxAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.docx", ".docx");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportToDocxAsync(dest);
        TelemetryText = $"Converted to {Path.GetFileName(dest)}";
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task FlattenPdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_flattened.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        IsSaving = true;
        try
        {
            await _session.FlattenCopyAsync(dest);
            TelemetryText = $"Flattened copy saved: {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    public void OpenBatchPanel() => IsBatchPanelOpen = true;

    [RelayCommand]
    public void CloseBatchPanel() => IsBatchPanelOpen = false;

    [RelayCommand]
    public async Task RunBatchPipelineAsync()
    {
        try
        {
            var src = await _fileDialogService.ShowOpenFolderAsync("Select Source PDF Folder");
            if (string.IsNullOrWhiteSpace(src)) return;
            var dst = await _fileDialogService.ShowOpenFolderAsync("Select Output Folder");
            if (string.IsNullOrWhiteSpace(dst)) return;

            BatchStatusText = "Processing PDFs…";
            var opts = new PdfBatchPipelineOptions(
                Optimize: BatchOptimize,
                WatermarkText: string.IsNullOrWhiteSpace(BatchWatermark) ? null : BatchWatermark.Trim(),
                BatesPrefix: string.IsNullOrWhiteSpace(BatchBatesPrefix) ? null : BatchBatesPrefix.Trim(),
                UserPassword: string.IsNullOrWhiteSpace(BatchPassword) ? null : BatchPassword);
            var res = await PdfBatchProcessor.ProcessFolderAsync(src, dst, opts);
            BatchStatusText = string.Create(CultureInfo.InvariantCulture,
                $"Done: {res.ProcessedCount} PDF(s) · {FormatBytes(res.TotalBeforeBytes)} → {FormatBytes(res.TotalAfterBytes)}");
            TelemetryText = BatchStatusText;
        }
        catch (Exception ex)
        {
            BatchStatusText = $"Failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void TrimPageMargins()
    {
        if (CurrentPage < 1 || CurrentPage > _session.PageCount) return;
        var idx = CurrentPage - 1;
        var existing = _session.Model.Pages[idx].CropBox;
        var next = existing is null ? new NormalizedRect(0.06, 0.06, 0.88, 0.88) : (NormalizedRect?)null;
        _session.SetPageCrop(idx, next);
        TelemetryText = next is not null
            ? string.Create(CultureInfo.InvariantCulture, $"Cropped 6% margins on page {CurrentPage} (Save to commit)")
            : string.Create(CultureInfo.InvariantCulture, $"Reset crop on page {CurrentPage}");
    }

    [RelayCommand]
    public async Task OptimizePdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_optimized.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        var (before, after) = await _session.OptimizeToAsync(dest);
        var savedPct = before > 0 ? Math.Round((before - after) * 100.0 / before) : 0;
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Optimized: {FormatBytes(before)} → {FormatBytes(after)} ({savedPct:0}% saved)");
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public void ShowThumbnails() => SidebarTabIndex = 0;

    [RelayCommand]
    public void ShowOutline() => SidebarTabIndex = 1;

    [RelayCommand]
    public void ShowNotes()
    {
        SyncAnnotationItems();
        SidebarTabIndex = 2;
    }

    [RelayCommand]
    public void JumpToAnnotation(PdfAnnotationSummaryItem? item)
    {
        if (item is null) return;
        GoToPage(item.PageNumber);
        OnAnnotationSelected(item.PageId, item.Annotation);
    }

    [RelayCommand]
    public void DeleteAnnotationItem(PdfAnnotationSummaryItem? item)
    {
        if (item is null) return;
        if (_selectedAnnotation?.Id == item.Annotation.Id)
            ClearSelection();
        _session.RemoveAnnotation(item.PageId, item.Annotation);
    }

    [RelayCommand]
    public void SaveMetadata()
    {
        _session.UpdateMetadata(EditableTitle, EditableAuthor, EditableSubject);
        OnPropertyChanged(nameof(DocumentTitle));
        OnPropertyChanged(nameof(DocumentAuthor));
    }

    [RelayCommand]
    public async Task ExtractRangeAsync()
    {
        var indices = PdfPageRangeParser.Parse(SplitRangeInput, PageCount);
        if (indices.Count == 0) return;
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_extracted.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExtractPagesAsync(indices, dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [ObservableProperty]
    private string _passwordInput = string.Empty;

    public bool HasPassword => !string.IsNullOrEmpty(_session.Model.UserPassword);

    [RelayCommand]
    public void ApplyPassword()
    {
        _session.SetPassword(PasswordInput);
        OnPropertyChanged(nameof(HasPassword));
    }

    [RelayCommand]
    public void ClearPassword()
    {
        PasswordInput = string.Empty;
        _session.SetPassword(null, null);
        OnPropertyChanged(nameof(HasPassword));
    }

    [RelayCommand]
    public async Task ExportAllPagesPngAsync()
    {
        var folder = await _fileDialogService.ShowOpenFolderAsync("Export All Pages as PNG");
        if (string.IsNullOrWhiteSpace(folder)) return;
        await _session.ExportAllPagesAsPngAsync(folder, dpi: 150);
    }

    [RelayCommand]
    public async Task InsertImageStampAsync()
    {
        if (CurrentPage < 1 || CurrentPage > _session.PageCount) return;
        var path = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var bytes = await File.ReadAllBytesAsync(path);
        var page = _session.Model.Pages[CurrentPage - 1];
        double aspect = 2.0;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var bmp = new Avalonia.Media.Imaging.Bitmap(ms);
            if (bmp.PixelSize.Height > 0) aspect = bmp.PixelSize.Width / (double)bmp.PixelSize.Height;
        }
        catch { /* fallback */ }
        var nw = 0.28;
        var nh = Math.Clamp((nw * page.EffectiveWidthPoints / aspect) / page.EffectiveHeightPoints, 0.04, 0.45);
        var ann = new ImageStampAnnotation(Guid.NewGuid().ToString("N"), new NormalizedRect(0.36, 0.40, nw, nh), bytes);
        _session.AddAnnotation(page.Id, ann);
        ActiveTool = PdfEditTool.Select;
    }

    [RelayCommand]
    public async Task ExportCurrentPagePngAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_p{CurrentPage}.png", ".png");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportPageAsPngAsync(CurrentPage - 1, dest, dpi: 150);
    }

    [RelayCommand]
    public async Task ExtractAllTextAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(FileName);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.txt", ".txt");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExtractAllTextAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public void ToggleThumbnailRail() => IsThumbnailRailVisible = !IsThumbnailRailVisible;

    [RelayCommand]
    public void ZoomIn() => ZoomFactor = Math.Min(MaxZoom, Math.Round((ZoomFactor + ZoomStep) * 20) / 20);

    [RelayCommand]
    public void ZoomOut() => ZoomFactor = Math.Max(MinZoom, Math.Round((ZoomFactor - ZoomStep) * 20) / 20);

    [RelayCommand]
    public void ResetZoom() => ZoomFactor = 1.0;

    [RelayCommand]
    public void FitWidth()
    {
        if (Pages.Count == 0 || _lastViewportWidth <= 80) return;
        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        ZoomFactor = Math.Clamp((_lastViewportWidth - 64) / (page.WidthPoints * PointsToDip), MinZoom, MaxZoom);
    }

    [RelayCommand]
    public void FitPage()
    {
        if (Pages.Count == 0 || _lastViewportWidth <= 80 || _lastViewportHeight <= 80) return;
        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        var zoomW = (_lastViewportWidth - 64) / (page.WidthPoints * PointsToDip);
        var zoomH = (_lastViewportHeight - 40) / (page.HeightPoints * PointsToDip);
        ZoomFactor = Math.Clamp(Math.Min(zoomW, zoomH), MinZoom, MaxZoom);
    }

    [RelayCommand]
    public void PreviousPage() => GoToPage(CurrentPage - 1);

    [RelayCommand]
    public void NextPage() => GoToPage(CurrentPage + 1);

    [RelayCommand]
    public void Undo()
    {
        ClearSelection();
        _session.Undo();
    }

    [RelayCommand]
    public void Redo()
    {
        ClearSelection();
        _session.Redo();
    }

    [RelayCommand]
    public void RotateLeft() => _session.RotatePage(CurrentPage - 1, -90);

    [RelayCommand]
    public void RotateRight() => _session.RotatePage(CurrentPage - 1, 90);

    [RelayCommand]
    public void MovePageUp()
    {
        var idx = CurrentPage - 1;
        if (idx <= 0) return;
        _session.ReorderPage(idx, idx - 1);
        GoToPage(idx);
    }

    [RelayCommand]
    public void MovePageDown()
    {
        var idx = CurrentPage - 1;
        if (idx < 0 || idx >= Pages.Count - 1) return;
        _session.ReorderPage(idx, idx + 1);
        GoToPage(idx + 2);
    }

    [RelayCommand]
    public void DeleteCurrentPage()
    {
        if (Pages.Count <= 1) return;
        var idx = CurrentPage - 1;
        _session.DeletePage(idx);
        SetCurrentPage(Math.Clamp(idx + 1, 1, Pages.Count));
    }

    [RelayCommand]
    public async Task InsertPdfAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".pdf"]);
        if (string.IsNullOrWhiteSpace(path)) return;
        await _session.InsertPdfAsync(path, CurrentPage);
    }

    [RelayCommand]
    public void ApplyWatermark()
    {
        var text = WatermarkInput.Trim();
        _session.SetWatermark(string.IsNullOrEmpty(text)
            ? null
            : new PdfWatermarkOptions(text, Opacity: WatermarkOpacity, FontSize: WatermarkFontSize, AngleDegrees: WatermarkAngle));
    }

    [RelayCommand]
    public void ClearWatermark()
    {
        _session.SetWatermark(null);
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (IsSaving) return;
        try
        {
            IsSaving = true;
            await _session.SaveAsync();
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    public void OpenSearch()
    {
        IsSearchOpen = true;
        FocusSearchRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        _searchCts?.Cancel();
        _allMatches = Array.Empty<PdfSearchMatch>();
        ActiveMatchGlobalIndex = -1;
        SearchStatusLabel = string.Empty;
        OnPropertyChanged(nameof(HasSearchMatches));
        ApplyMatchesToPages();
    }

    [RelayCommand]
    public void RedactAllMatches()
    {
        if (_allMatches.Count == 0) return;
        var count = _session.MarkMatchesForRedaction(_allMatches);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Marked {count} search match(es) for permanent redaction — Save to burn");
    }

    [RelayCommand]
    public void NextMatch()
    {
        if (_allMatches.Count == 0) return;
        ActiveMatchGlobalIndex = (ActiveMatchGlobalIndex + 1) % _allMatches.Count;
        JumpToActiveMatch();
    }

    [RelayCommand]
    public void PreviousMatch()
    {
        if (_allMatches.Count == 0) return;
        ActiveMatchGlobalIndex = (ActiveMatchGlobalIndex - 1 + _allMatches.Count) % _allMatches.Count;
        JumpToActiveMatch();
    }

    public void OnAnnotationCreated(string pageId, PdfAnnotation annotation)
    {
        _session.AddAnnotation(pageId, annotation);
        if (annotation is StickyNoteAnnotation)
        {
            OnAnnotationSelected(pageId, annotation);
            ShowNotes();
            IsThumbnailRailVisible = true;
        }
    }

    public void OnAnnotationSelected(string pageId, PdfAnnotation? annotation)
    {
        _selectedAnnotationPageId = annotation is null ? null : pageId;
        _selectedAnnotation = annotation;
        SelectedAnnotationId = annotation?.Id;
        OnPropertyChanged(nameof(HasSelectedAnnotation));
        RefreshSelectedStickyState();
    }

    private void RefreshSelectedStickyState()
    {
        SelectedStickyReplies.Clear();
        if (_selectedAnnotationPageId is not null && _selectedAnnotation is StickyNoteAnnotation sn)
        {
            // Re-fetch latest instance from page model in case it was edited
            var page = _session.Model.Pages.FirstOrDefault(p => p.Id == _selectedAnnotationPageId);
            var latest = page?.Annotations.OfType<StickyNoteAnnotation>().FirstOrDefault(a => a.Id == sn.Id) ?? sn;
            _selectedAnnotation = latest;
            IsSelectedStickyNote = true;
            SelectedStickyNoteText = latest.Text;
            SelectedStickyNoteAuthor = latest.Author;
            SelectedStickyNoteResolved = latest.IsResolved;
            if (latest.Replies is not null)
            {
                foreach (var r in latest.Replies) SelectedStickyReplies.Add(r);
            }
        }
        else
        {
            IsSelectedStickyNote = false;
            SelectedStickyNoteText = string.Empty;
            SelectedStickyNoteAuthor = string.Empty;
            SelectedStickyNoteResolved = false;
        }
        OnPropertyChanged(nameof(ResolveStickyButtonText));
    }

    public void OnAnnotationMoved(string pageId, string annotationId, double dx, double dy)
    {
        _session.MoveAnnotation(pageId, annotationId, dx, dy);
    }

    public void OnAnnotationResized(string pageId, string annotationId, NormalizedRect nextRect)
    {
        _session.ResizeAnnotation(pageId, annotationId, nextRect);
    }

    public void OnMeasurementUpdated(string summary)
    {
        TelemetryText = $"Measured: {summary}";
    }

    public async Task OnTextRegionSelectedAsync(string pageId, NormalizedRect region)
    {
        ClearSelectedText();
        var result = await _session.ExtractTextInRegionAsync(pageId, region);
        if (result is null || string.IsNullOrWhiteSpace(result.Text))
        {
            TelemetryText = "No selectable text in region";
            return;
        }
        _selectedTextResult = result;
        HasSelectedText = true;
        SelectedTextPreview = result.Text.Length > 72 ? result.Text[..72] + "…" : result.Text;
        OnPropertyChanged(nameof(SelectedTextFull));
        var page = Pages.FirstOrDefault(p => p.PageId == pageId);
        if (page is not null)
        {
            page.SelectedTextRects = result.Rects;
            page.NotifyOverlayChanged();
        }
    }

    [RelayCommand]
    public void HighlightSelectedText()
    {
        if (_selectedTextResult is null) return;
        var hlColor = ActiveColorHex is "#111827" or "#EF4444" ? "#FACC15" : ActiveColorHex;
        var items = _selectedTextResult.Rects
            .Select(r => (_selectedTextResult.PageId, (PdfAnnotation)new HighlightAnnotation(Guid.NewGuid().ToString("N"), r, hlColor)))
            .ToList();
        _session.AddAnnotationsBatch("Highlight selection", items);
        ClearSelectedText();
    }

    [RelayCommand]
    public void RedactSelectedText()
    {
        if (_selectedTextResult is null) return;
        var items = _selectedTextResult.Rects
            .Select(r => (_selectedTextResult.PageId, (PdfAnnotation)new RedactionAnnotation(Guid.NewGuid().ToString("N"), r)))
            .ToList();
        _session.AddAnnotationsBatch("Redact selection", items);
        ClearSelectedText();
    }

    [RelayCommand]
    public void ClearSelectedText()
    {
        _selectedTextResult = null;
        HasSelectedText = false;
        SelectedTextPreview = string.Empty;
        OnPropertyChanged(nameof(SelectedTextFull));
        foreach (var page in Pages)
        {
            if (page.SelectedTextRects is not null)
            {
                page.SelectedTextRects = null;
                page.NotifyOverlayChanged();
            }
        }
    }

    public bool DeleteSelectedAnnotation()
    {
        if (_selectedAnnotationPageId is null || _selectedAnnotation is null)
            return false;

        _session.RemoveAnnotation(_selectedAnnotationPageId, _selectedAnnotation);
        ClearSelection();
        return true;
    }

    public void BeginTextInput(string pageId, double normX, double normY)
    {
        _pendingTextPageId = pageId;
        _editingTextAnnotationId = null;
        _pendingTextX = normX;
        _pendingTextY = normY;
        PendingTextValue = string.Empty;
        IsTextInputOpen = true;
        FocusTextInputRequested?.Invoke(this, EventArgs.Empty);
    }

    public void BeginEditTextAnnotation(string pageId, TextAnnotation annotation)
    {
        _pendingTextPageId = pageId;
        _editingTextAnnotationId = annotation.Id;
        _pendingTextX = annotation.X;
        _pendingTextY = annotation.Y;
        ActiveTextFontSize = annotation.FontSize;
        ActiveColorHex = annotation.ColorHex;
        PendingTextValue = annotation.Text;
        IsTextInputOpen = true;
        FocusTextInputRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CommitTextInput()
    {
        var text = PendingTextValue.Trim();
        if (!string.IsNullOrEmpty(text) && _pendingTextPageId is not null)
        {
            if (_editingTextAnnotationId is not null)
            {
                _session.UpdateTextAnnotation(_pendingTextPageId, _editingTextAnnotationId, text, ActiveTextFontSize, ActiveColorHex);
            }
            else
            {
                _session.AddAnnotation(_pendingTextPageId, new TextAnnotation(
                    Guid.NewGuid().ToString("N"),
                    _pendingTextX,
                    _pendingTextY,
                    text,
                    ActiveTextFontSize,
                    ActiveColorHex));
            }
        }

        CancelTextInput();
    }

    [RelayCommand]
    public void CancelTextInput()
    {
        IsTextInputOpen = false;
        PendingTextValue = string.Empty;
        _pendingTextPageId = null;
        _editingTextAnnotationId = null;
    }

    public void CommitPageInput()
    {
        if (int.TryParse(PageInputText, out var parsed))
            GoToPage(parsed);
        else
            PageInputText = CurrentPage.ToString(CultureInfo.InvariantCulture);
    }

    public void GoToPage(int oneBasedPage)
    {
        if (Pages.Count == 0) return;
        var target = Math.Clamp(oneBasedPage, 1, Pages.Count);
        var offset = 24.0;
        if (IsTwoUpMode)
        {
            var targetRow = (target - 1) / 2;
            for (var r = 0; r < targetRow; r++)
            {
                var leftIdx = r * 2;
                var rowH = Pages[leftIdx].DisplayHeight;
                if (leftIdx + 1 < Pages.Count) rowH = Math.Max(rowH, Pages[leftIdx + 1].DisplayHeight);
                offset += rowH + PageVerticalSpacing;
            }
        }
        else
        {
            for (var i = 0; i < target - 1; i++)
                offset += Pages[i].DisplayHeight + PageVerticalSpacing;
        }

        SetCurrentPage(target);
        ScrollToOffsetRequested?.Invoke(this, offset);
    }

    public void OnViewportChanged(double offsetY, double viewportHeight, double viewportWidth)
    {
        _lastViewportTop = offsetY;
        _lastViewportHeight = Math.Max(1, viewportHeight);
        _lastViewportWidth = Math.Max(1, viewportWidth);
        ScheduleVisibleRenders(forceCurrentViewport: false);
    }

    private void ClearSelection()
    {
        _selectedAnnotationPageId = null;
        _selectedAnnotation = null;
        SelectedAnnotationId = null;
        OnPropertyChanged(nameof(HasSelectedAnnotation));
        RefreshSelectedStickyState();
    }

    private async Task RunSearchAsync(string query)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        if (string.IsNullOrWhiteSpace(query))
        {
            _allMatches = Array.Empty<PdfSearchMatch>();
            ActiveMatchGlobalIndex = -1;
            SearchStatusLabel = string.Empty;
            OnPropertyChanged(nameof(HasSearchMatches));
            ApplyMatchesToPages();
            return;
        }

        try
        {
            await Task.Delay(120, cts.Token);
            var matches = await _session.SearchAsync(query, UseRegexSearch, cts.Token);
            if (cts.IsCancellationRequested) return;

            _allMatches = matches;
            ActiveMatchGlobalIndex = matches.Count > 0 ? 0 : -1;
            OnPropertyChanged(nameof(HasSearchMatches));
            SearchStatusLabel = matches.Count == 0
                ? "No matches"
                : string.Create(CultureInfo.InvariantCulture, $"1 of {matches.Count}");
            ApplyMatchesToPages();

            if (matches.Count > 0)
                JumpToActiveMatch();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer query.
        }
    }

    private void JumpToActiveMatch()
    {
        if (ActiveMatchGlobalIndex < 0 || ActiveMatchGlobalIndex >= _allMatches.Count)
            return;

        var match = _allMatches[ActiveMatchGlobalIndex];
        SearchStatusLabel = string.Create(CultureInfo.InvariantCulture, $"{ActiveMatchGlobalIndex + 1} of {_allMatches.Count}");
        GoToPage(match.LogicalPageIndex + 1);
    }

    private void ApplyMatchesToPages()
    {
        var grouped = _allMatches.GroupBy(m => m.PageId).ToDictionary(g => g.Key, g => (IReadOnlyList<PdfSearchMatch>)g.ToList());
        foreach (var page in Pages)
        {
            page.SearchMatches = grouped.GetValueOrDefault(page.PageId);
            page.NotifyOverlayChanged();
        }
    }

    private bool _disposed;

    private void OnSessionPagesChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (_disposed) return;
            RebuildOrSyncPages();
            if (IsSearchOpen && !string.IsNullOrWhiteSpace(SearchQuery))
                _ = RunSearchAsync(SearchQuery);
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void OnSessionAnnotationsChanged(object? sender, string pageId)
    {
        void Apply()
        {
            if (_disposed) return;
            var page = Pages.FirstOrDefault(p => p.PageId == pageId);
            page?.NotifyOverlayChanged();
            SyncAnnotationItems();
            NotifySessionState();
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (_disposed) return;
            NotifySessionState();
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void NotifySessionState()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(HasPendingRedactions));
        OnPropertyChanged(nameof(HasWatermark));
        OnPropertyChanged(nameof(AddPageNumbers));
        OnPropertyChanged(nameof(HasPassword));
        OnPropertyChanged(nameof(DocumentTitle));
        OnPropertyChanged(nameof(DocumentAuthor));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(CanDeletePage));
        OnPropertyChanged(nameof(CanMovePageUp));
        OnPropertyChanged(nameof(CanMovePageDown));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(FileSizeLabel));
        OnPropertyChanged(nameof(PageSizeLabel));
        UpdateTelemetry();
    }

    private void RebuildOrSyncPages()
    {
        _syncingPages = true;
        try
        {
            var existingById = Pages.ToDictionary(p => p.PageId);
            var desiredIds = new HashSet<string>(_session.Model.Pages.Select(p => p.Id));

            // Dispose pages that were removed from the model.
            for (var i = Pages.Count - 1; i >= 0; i--)
            {
                if (!desiredIds.Contains(Pages[i].PageId))
                {
                    var removed = Pages[i];
                    Pages.RemoveAt(i);
                    removed.Dispose();
                }
            }

            // Reorder or insert existing/new view models to match model order.
            for (var i = 0; i < _session.Model.Pages.Count; i++)
            {
                var info = _session.Model.Pages[i];
                if (existingById.TryGetValue(info.Id, out var vm))
                {
                    var currentIdx = Pages.IndexOf(vm);
                    if (currentIdx != i)
                        Pages.Move(currentIdx, i);
                    vm.SyncFrom(i, info, ZoomFactor, _session.Model.Watermark);
                }
                else
                {
                    var created = new PdfPageViewModel(_session, i, info);
                    created.SyncFrom(i, info, ZoomFactor, _session.Model.Watermark);
                    Pages.Insert(i, created);
                }
            }

            var clamped = Pages.Count == 0 ? 1 : Math.Clamp(CurrentPage, 1, Pages.Count);
            CurrentPage = 0;
            SetCurrentPage(clamped);
            _firstVisibleIndex = -1;
            _lastVisibleIndex = -1;
        }
        finally
        {
            _syncingPages = false;
        }

        NotifySessionState();
        SyncMetadataFields();
        SyncBookmarks();
        SyncAnnotationItems();
        SyncFormFields();
        OnPropertyChanged(nameof(SpreadMaxWidth));
        OnPropertyChanged(nameof(HasBates));
        OnPropertyChanged(nameof(HasHeaderFooter));
        UpdatePageNumberFooters();
        ScheduleVisibleRenders(forceCurrentViewport: true);
    }

    private void SyncAnnotationItems()
    {
        AnnotationItems.Clear();
        for (var i = 0; i < _session.Model.Pages.Count; i++)
        {
            var p = _session.Model.Pages[i];
            foreach (var ann in p.Annotations)
            {
                var (kind, detail) = ann switch
                {
                    TextAnnotation t => ("Note", t.Text),
                    StickyNoteAnnotation sn => (sn.IsResolved ? "Sticky ✓" : "Sticky", $"{sn.Text} ({sn.Replies?.Count ?? 0} replies)"),
                    HighlightAnnotation => ("Highlight", "Highlighted region"),
                    RedactionAnnotation => ("Redaction", "Pending permanent burn"),
                    StampAnnotation s => ("Stamp", s.Label),
                    ImageStampAnnotation => ("Signature", "Embedded image / signature"),
                    RectAnnotation => ("Rectangle", "Shape markup"),
                    EllipseAnnotation => ("Ellipse", "Shape markup"),
                    ArrowAnnotation => ("Arrow", "Callout arrow"),
                    InkAnnotation => ("Ink", "Freehand stroke"),
                    WhiteoutAnnotation => ("Whiteout", "Cover box"),
                    _ => ("Markup", ann.GetType().Name)
                };
                AnnotationItems.Add(new PdfAnnotationSummaryItem(p.Id, i + 1, ann, kind, detail));
            }
        }
        OnPropertyChanged(nameof(HasAnnotationItems));
        OnPropertyChanged(nameof(NoAnnotationItems));
    }

    private void SyncFormFields()
    {
        FormFields.Clear();
        foreach (var f in _session.Model.FormFields)
            FormFields.Add(new PdfFormFieldItem(f, (name, val, chk) => _session.UpdateFormField(name, val, chk)));
        OnPropertyChanged(nameof(HasFormFields));
        OnPropertyChanged(nameof(NoFormFields));
    }

    private void SyncMetadataFields()
    {
        EditableTitle = _session.Model.Metadata.Title ?? string.Empty;
        EditableAuthor = _session.Model.Metadata.Author ?? string.Empty;
        EditableSubject = _session.Model.Metadata.Subject ?? string.Empty;
    }

    private void SyncBookmarks()
    {
        Bookmarks.Clear();
        foreach (var bm in _session.Model.Bookmarks)
            Bookmarks.Add(bm);
        OnPropertyChanged(nameof(HasBookmarks));
        OnPropertyChanged(nameof(NoBookmarks));
    }

    private void UpdatePageNumberFooters()
    {
        var show = _session.Model.AddPageNumbers;
        var bates = _session.Model.Bates;
        var hf = _session.Model.HeaderFooter;
        var dateStr = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var docTitle = _session.Model.Metadata.Title ?? Path.GetFileNameWithoutExtension(_session.Model.FilePath);

        string Expand(string? tpl, int pg)
        {
            if (string.IsNullOrWhiteSpace(tpl)) return string.Empty;
            return tpl
                .Replace("{page}", pg.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{pages}", Pages.Count.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{date}", dateStr, StringComparison.OrdinalIgnoreCase)
                .Replace("{title}", docTitle, StringComparison.OrdinalIgnoreCase);
        }

        for (var i = 0; i < Pages.Count; i++)
        {
            Pages[i].PageNumberFooter = show
                ? string.Create(CultureInfo.InvariantCulture, $"Page {i + 1} of {Pages.Count}")
                : null;
            Pages[i].BatesFooter = bates is not null && !string.IsNullOrWhiteSpace(bates.Prefix)
                ? $"{bates.Prefix}-{(bates.StartNumber + i).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(bates.Digits, 1, 10), '0')}"
                : null;
            if (hf is { IsEmpty: false })
            {
                var hParts = new[] { Expand(hf.LeftHeader, i + 1), Expand(hf.CenterHeader, i + 1), Expand(hf.RightHeader, i + 1) }.Where(s => !string.IsNullOrEmpty(s));
                var fParts = new[] { Expand(hf.LeftFooter, i + 1), Expand(hf.CenterFooter, i + 1), Expand(hf.RightFooter, i + 1) }.Where(s => !string.IsNullOrEmpty(s));
                Pages[i].HeaderPreviewText = string.Join("  ·  ", hParts);
                Pages[i].CustomFooterPreviewText = string.Join("  ·  ", fParts);
            }
            else
            {
                Pages[i].HeaderPreviewText = null;
                Pages[i].CustomFooterPreviewText = null;
            }
            Pages[i].NotifyOverlayChanged();
        }
    }

    private void ScheduleVisibleRenders(bool forceCurrentViewport)
    {
        if (Pages.Count == 0) return;

        var viewTop = _lastViewportTop;
        var viewBottom = _lastViewportTop + _lastViewportHeight;
        var y = 24.0;
        var first = Pages.Count - 1;
        var last = 0;
        var centerPage = CurrentPage;
        var bestOverlap = -1.0;

        if (IsTwoUpMode)
        {
            for (var i = 0; i < Pages.Count; i += 2)
            {
                var rowH = Pages[i].DisplayHeight;
                if (i + 1 < Pages.Count) rowH = Math.Max(rowH, Pages[i + 1].DisplayHeight);
                var rowTop = y;
                var rowBottom = y + rowH;
                var overlap = Math.Min(viewBottom, rowBottom) - Math.Max(viewTop, rowTop);
                if (overlap > 0)
                {
                    if (i < first) first = i;
                    var endIdx = Math.Min(i + 1, Pages.Count - 1);
                    if (endIdx > last) last = endIdx;
                    if (overlap > bestOverlap)
                    {
                        bestOverlap = overlap;
                        centerPage = i + 1;
                    }
                }
                y = rowBottom + PageVerticalSpacing;
            }
        }
        else
        {
            for (var i = 0; i < Pages.Count; i++)
            {
                var page = Pages[i];
                var pageTop = y;
                var pageBottom = y + page.DisplayHeight;

                var overlap = Math.Min(viewBottom, pageBottom) - Math.Max(viewTop, pageTop);
                if (overlap > 0)
                {
                    if (i < first) first = i;
                    if (i > last) last = i;
                    if (overlap > bestOverlap)
                    {
                        bestOverlap = overlap;
                        centerPage = i + 1;
                    }
                }

                y = pageBottom + PageVerticalSpacing;
            }
        }

        if (last < first)
        {
            first = 0;
            last = Math.Min(1, Pages.Count - 1);
        }

        SetCurrentPage(centerPage);

        if (!forceCurrentViewport && first == _firstVisibleIndex && last == _lastVisibleIndex && Pages[first].PageImage is not null)
            return;

        _firstVisibleIndex = first;
        _lastVisibleIndex = last;

        var rawDpi = (int)Math.Round(96 * ZoomFactor);
        var targetDpi = Math.Clamp((int)Math.Round(rawDpi / 18.0) * 18, 54, 288);

        const int prefetchRadius = 2;
        const int keepAliveRadius = 6;
        const int thumbRadius = 15;

        for (var i = 0; i < Pages.Count; i++)
        {
            var page = Pages[i];
            if (i >= first && i <= last)
                page.EnsureRendered(targetDpi, RenderPriority.VisibleViewport, InvertColors, UpdateTelemetry);
            else if (i >= first - prefetchRadius && i <= last + prefetchRadius)
                page.EnsureRendered(targetDpi, RenderPriority.AdjacentPrefetch, InvertColors, UpdateTelemetry);
            else if (i < first - keepAliveRadius || i > last + keepAliveRadius)
                page.ReleasePageImage();
            else
                page.CancelPendingRender();

            if ((IsThumbnailRailVisible && i >= first - thumbRadius && i <= last + thumbRadius) || IsPageOrganizerOpen)
                page.EnsureThumbnail();
        }

        UpdateTelemetry();
    }

    [RelayCommand]
    public async Task UnlockPdfAsync()
    {
        if (string.IsNullOrEmpty(UnlockPasswordInput))
        {
            UnlockErrorText = "Please enter the document password.";
            return;
        }
        UnlockErrorText = string.Empty;
        var ok = await _session.UnlockAsync(UnlockPasswordInput);
        if (ok)
        {
            IsPasswordPromptOpen = false;
            UnlockPasswordInput = string.Empty;
            TelemetryText = $"Unlocked {_session.Title} ({_session.PageCount} pages)";
        }
        else
        {
            UnlockErrorText = "Incorrect password. Please try again.";
        }
    }

    [RelayCommand]
    public void TogglePageOrganizer()
    {
        IsPageOrganizerOpen = !IsPageOrganizerOpen;
        if (IsPageOrganizerOpen)
            ScheduleVisibleRenders(forceCurrentViewport: true);
    }

    public void OrganizerRotatePage(PdfPageViewModel page, int delta) => _session.RotatePage(page.LogicalIndex, delta);
    public void OrganizerDuplicatePage(PdfPageViewModel page) => _session.DuplicatePage(page.LogicalIndex);
    public void OrganizerDeletePage(PdfPageViewModel page) => _session.DeletePage(page.LogicalIndex);
    public void OrganizerMovePage(PdfPageViewModel page, int delta)
    {
        var target = Math.Clamp(page.LogicalIndex + delta, 0, Pages.Count - 1);
        if (target != page.LogicalIndex)
            _session.ReorderPage(page.LogicalIndex, target);
    }

    [RelayCommand]
    public void SaveSelectedStickyNoteText()
    {
        if (_selectedAnnotationPageId is null || _selectedAnnotation is not StickyNoteAnnotation sn || string.IsNullOrWhiteSpace(SelectedStickyNoteText))
            return;
        _session.UpdateStickyNoteText(_selectedAnnotationPageId, sn.Id, SelectedStickyNoteText);
        RefreshSelectedStickyState();
        SyncAnnotationItems();
        TelemetryText = "Updated sticky note text";
    }

    [RelayCommand]
    public void ReplyToSelectedStickyNote()
    {
        if (_selectedAnnotationPageId is null || _selectedAnnotation is not StickyNoteAnnotation sn || string.IsNullOrWhiteSpace(StickyReplyInput))
            return;
        _session.AddStickyNoteReply(_selectedAnnotationPageId, sn.Id, StickyReplyInput);
        StickyReplyInput = string.Empty;
        RefreshSelectedStickyState();
        SyncAnnotationItems();
        TelemetryText = "Added reply to sticky note thread";
    }

    [RelayCommand]
    public void ToggleSelectedStickyNoteResolved()
    {
        if (_selectedAnnotationPageId is null || _selectedAnnotation is not StickyNoteAnnotation sn)
            return;
        _session.ToggleStickyNoteResolved(_selectedAnnotationPageId, sn.Id);
        RefreshSelectedStickyState();
        SyncAnnotationItems();
        TelemetryText = SelectedStickyNoteResolved ? "Marked sticky note resolved" : "Reopened sticky note";
    }

    public void ToggleStickyNoteResolved(PdfAnnotationSummaryItem item)
    {
        if (item.Annotation is StickyNoteAnnotation sn)
        {
            _session.ToggleStickyNoteResolved(item.PageId, sn.Id);
            RefreshSelectedStickyState();
            SyncAnnotationItems();
        }
    }

    public async Task OnFormFieldDrawnAsync(string pageId, NormalizedRect rect)
    {
        var pageIdx = _session.Model.Pages.FindIndex(p => string.Equals(p.Id, pageId, StringComparison.Ordinal));
        if (pageIdx < 0) return;

        var kind = Enum.TryParse<PdfFormFieldKind>(NewFormFieldKind, true, out var parsed) ? parsed : PdfFormFieldKind.Text;
        var name = string.IsNullOrWhiteSpace(NewFormFieldName) ? $"{kind}_{pageIdx + 1}" : NewFormFieldName.Trim();
        var opts = (NewFormFieldOptions ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_form.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;

        var (workPdf, workPwd, deleteTemp) = await _session.PrepareWorkingPdfAsync();
        try
        {
            await Task.Run(() => PdfProTools.AddInteractiveFormFields(
                workPdf,
                dest,
                [new PdfNewFormFieldSpec(pageIdx, name, kind == PdfFormFieldKind.CheckBox, rect, string.Empty, kind, opts)],
                workPwd));
        }
        finally
        {
            if (deleteTemp && File.Exists(workPdf)) { try { File.Delete(workPdf); } catch { /* ignore */ } }
        }

        ActiveTool = PdfEditTool.Select;
        TelemetryText = $"Placed {kind} field '{name}' → {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task CompressWithPresetAsync(string? presetName)
    {
        if (!File.Exists(_session.Model.FilePath)) return;
        var preset = Enum.TryParse<PdfCompressionPreset>(presetName, true, out var p) ? p : PdfCompressionPreset.Ebook150;
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_{preset}.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;

        TelemetryText = $"Compressing ({preset})…";
        var res = await _session.CompressToAsync(dest, preset);
        var savedPct = res.BeforeBytes > 0 ? Math.Max(0, (1.0 - res.AfterBytes / (double)res.BeforeBytes) * 100.0) : 0;
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Compressed ({preset}): {FormatBytes(res.BeforeBytes)} → {FormatBytes(res.AfterBytes)} (-{savedPct:0}%, {res.ImagesRecompressed} images)");
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task RunOfflineOcrAsync()
    {
        if (!File.Exists(_session.Model.FilePath)) return;
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_searchable_ocr.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;

        TelemetryText = "Running offline OCR & embedding searchable text layer…";
        var res = await _session.RunOfflineOcrAsync(dest);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Offline OCR complete: {res.TotalWordsRecognized} word(s) across {res.PagesProcessed} page(s)");
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    private void SetCurrentPage(int oneBasedPage)
    {
        if (Pages.Count == 0) return;
        oneBasedPage = Math.Clamp(oneBasedPage, 1, Pages.Count);
        if (CurrentPage == oneBasedPage) return;

        if (CurrentPage >= 1 && CurrentPage <= Pages.Count)
            Pages[CurrentPage - 1].IsCurrent = false;

        CurrentPage = oneBasedPage;
        PageInputText = oneBasedPage.ToString(CultureInfo.InvariantCulture);
        Pages[CurrentPage - 1].IsCurrent = true;
        SelectedThumbnail = Pages[CurrentPage - 1];
    }

    private void UpdateTelemetry()
    {
        var stats = _session.GetCacheStats();
        var usedMb = stats.CurrentBytes / (1024.0 * 1024.0);
        var maxMb = stats.MaxBytes / (1024.0 * 1024.0);
        var hitPct = Math.Round(stats.HitRate * 100);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{usedMb:0.0} / {maxMb:0} MB · {hitPct:0}% hit");
    }

    [RelayCommand]
    public void AddBookmarkForCurrentPage()
    {
        var title = string.IsNullOrWhiteSpace(NewBookmarkTitle)
            ? string.Create(CultureInfo.InvariantCulture, $"Page {CurrentPage}")
            : NewBookmarkTitle.Trim();
        _session.AddBookmark(title, CurrentPage);
        NewBookmarkTitle = string.Empty;
        TelemetryText = $"Added bookmark \"{title}\" → p.{CurrentPage}";
    }

    public void DeleteBookmark(PdfBookmarkItem item) => _session.RemoveBookmark(item);

    [RelayCommand]
    public void RunPreflightAudit()
    {
        if (!File.Exists(_session.Model.FilePath)) return;
        var report = PdfProTools.RunPreflight(_session.Model.FilePath, _session.Model.OpenPassword);
        PreflightChecks.Clear();
        foreach (var check in report.Checks) PreflightChecks.Add(check);
        PreflightSummary = $"{report.FileName} · {FormatBytes(report.FileSizeBytes)} · {report.SummaryText}";
        IsPreflightOpen = true;
        TelemetryText = $"Preflight: {report.SummaryText}";
    }

    [RelayCommand]
    public void ClosePreflight() => IsPreflightOpen = false;

    [RelayCommand]
    public async Task AutoRedactPiiAsync(string? presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName) || !PdfProTools.PiiPresets.TryGetValue(presetName, out var pattern))
            return;

        var matches = await _session.SearchAsync(pattern, useRegex: true);
        if (matches.Count == 0)
        {
            TelemetryText = $"PII Scan ({presetName}): 0 matches found";
            return;
        }

        var items = matches
            .SelectMany(m => m.Rects.Select(r => (m.PageId, (PdfAnnotation)new RedactionAnnotation(Guid.NewGuid().ToString("N"), r))))
            .ToList();
        _session.AddAnnotationsBatch($"PII Auto-Redact ({presetName})", items);
        TelemetryText = $"PII Auto-Redacted {matches.Count} {presetName} match(es) — Save to burn permanently";
    }

    [RelayCommand]
    public async Task CreateInteractiveFieldAsync(string? kind)
    {
        if (!File.Exists(_session.Model.FilePath)) return;
        var isCheck = string.Equals(kind, "checkbox", StringComparison.OrdinalIgnoreCase);
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_fillable.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;

        var fieldName = isCheck ? $"CheckBox_{CurrentPage}" : $"TextField_{CurrentPage}";
        var rect = isCheck ? new NormalizedRect(0.12, 0.22, 0.04, 0.03) : new NormalizedRect(0.12, 0.18, 0.36, 0.045);
        var (workPdf, workPwd, deleteTemp) = await _session.PrepareWorkingPdfAsync();
        try
        {
            await Task.Run(() => PdfProTools.AddInteractiveFormFields(
                workPdf, dest,
                [new PdfNewFormFieldSpec(Math.Max(0, CurrentPage - 1), fieldName, isCheck, rect)],
                workPwd));
        }
        finally
        {
            if (deleteTemp && File.Exists(workPdf)) { try { File.Delete(workPdf); } catch { /* ignore */ } }
        }

        TelemetryText = $"Created fillable {(isCheck ? "Checkbox" : "Text")} field in {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task ExportIntegritySealAsync()
    {
        if (!File.Exists(_session.Model.FilePath)) return;
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}_sealed.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;

        var sha = await Task.Run(() => PdfProTools.ExportWithIntegritySeal(_session.Model.FilePath, dest, Environment.UserName, _session.Model.OpenPassword));
        TelemetryText = $"SHA-256 Integrity Seal embedded ({sha[..12]}…)";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("pdf.search", "Find in Document", "PDF", "Ctrl+F", _ => { OpenSearch(); return Task.CompletedTask; }),
        new("pdf.togglePages", "Toggle Pages Sidebar", "PDF", "Ctrl+B", _ => { ToggleThumbnailRail(); return Task.CompletedTask; }),
        new("pdf.rotateCw", "Rotate Page Clockwise", "PDF", null, _ => { RotateRight(); return Task.CompletedTask; }),
        new("pdf.rotateCcw", "Rotate Page Counter-Clockwise", "PDF", null, _ => { RotateLeft(); return Task.CompletedTask; }),
        new("pdf.insert", "Insert / Merge PDF...", "PDF", null, _ => InsertPdfAsync()),
        new("pdf.deletePage", "Delete Current Page", "PDF", null, _ => { DeleteCurrentPage(); return Task.CompletedTask; }, () => CanDeletePage),
        new("pdf.zoomIn", "Zoom In", "PDF", "Ctrl++", _ => { ZoomIn(); return Task.CompletedTask; }),
        new("pdf.zoomOut", "Zoom Out", "PDF", "Ctrl+-", _ => { ZoomOut(); return Task.CompletedTask; }),
        new("pdf.zoomReset", "Reset Zoom (100%)", "PDF", "Ctrl+0", _ => { ResetZoom(); return Task.CompletedTask; }),
        new("pdf.fitWidth", "Fit Page Width", "PDF", null, _ => { FitWidth(); return Task.CompletedTask; }),
        new("pdf.fitPage", "Fit Whole Page", "PDF", null, _ => { FitPage(); return Task.CompletedTask; }),
        new("pdf.twoUp", "PDF: Toggle 2-Up Facing Pages", "PDF", null, _ => { ToggleTwoUp(); return Task.CompletedTask; }),
        new("pdf.sign", "PDF: Open E-Signature Pad", "PDF", null, _ => { OpenSignaturePad(); return Task.CompletedTask; }),
        new("pdf.toDocx", "PDF: Convert to Editable Word (.docx)...", "PDF", null, _ => ExportToDocxAsync()),
        new("pdf.flatten", "PDF: Save Flattened Copy...", "PDF", null, _ => FlattenPdfAsync()),
        new("pdf.sanitize", "PDF: Privacy Sanitize Copy (Zero Leaks)...", "PDF", null, _ => SanitizePrivacyCopyAsync()),
        new("pdf.insertBlank", "PDF: Insert Blank Page After Current", "PDF", null, _ => { InsertBlankPage(); return Task.CompletedTask; }),
        new("pdf.duplicatePage", "PDF: Duplicate Current Page", "PDF", null, _ => { DuplicateCurrentPage(); return Task.CompletedTask; }),
        new("pdf.reversePages", "PDF: Reverse All Page Order", "PDF", null, _ => { ReverseAllPages(); return Task.CompletedTask; }),
        new("pdf.splitEveryN", "PDF: Split Every N Pages...", "PDF", null, _ => SplitEveryNPagesAsync()),
        new("pdf.batch", "PDF: Offline Batch Folder Pipeline...", "PDF", null, _ => { OpenBatchPanel(); return Task.CompletedTask; }),
        new("pdf.trimMargins", "PDF: Trim / Reset Current Page Margins", "PDF", null, _ => { TrimPageMargins(); return Task.CompletedTask; }),
        new("pdf.optimize", "PDF: Optimize & Compress Copy...", "PDF", null, _ => OptimizePdfAsync()),
        new("pdf.compressScreen", "PDF: Compress for Screen (72 DPI)...", "PDF", null, _ => CompressWithPresetAsync("Screen72")),
        new("pdf.compressEbook", "PDF: Compress for Ebook (150 DPI)...", "PDF", null, _ => CompressWithPresetAsync("Ebook150")),
        new("pdf.offlineOcr", "PDF: Offline OCR — Make Searchable PDF...", "PDF", null, _ => RunOfflineOcrAsync()),
        new("pdf.organizer", "PDF: Toggle Page Organizer Grid", "PDF", null, _ => { TogglePageOrganizer(); return Task.CompletedTask; }),
        new("pdf.preflight", "PDF: Run Preflight & Compliance Audit", "PDF", null, _ => { RunPreflightAudit(); return Task.CompletedTask; }),
        new("pdf.piiEmails", "PDF: Auto-Redact All Emails (PII)", "PDF", null, _ => AutoRedactPiiAsync("Emails")),
        new("pdf.piiSsn", "PDF: Auto-Redact All SSNs / IDs (PII)", "PDF", null, _ => AutoRedactPiiAsync("SSNs / IDs")),
        new("pdf.createFormText", "PDF: Prepare Form — Add Fillable Text Field...", "PDF", null, _ => CreateInteractiveFieldAsync("text")),
        new("pdf.integritySeal", "PDF: Export with SHA-256 Integrity Seal Certificate...", "PDF", null, _ => ExportIntegritySealAsync())
    ];

    private static string DescribePaperSize(double w, double h)
    {
        var min = Math.Min(w, h);
        var max = Math.Max(w, h);
        if (Math.Abs(min - 595) <= 4 && Math.Abs(max - 842) <= 4) return "A4";
        if (Math.Abs(min - 612) <= 4 && Math.Abs(max - 792) <= 4) return "Letter";
        if (Math.Abs(min - 612) <= 4 && Math.Abs(max - 1008) <= 4) return "Legal";
        if (Math.Abs(min - 420) <= 4 && Math.Abs(max - 595) <= 4) return "A5";
        if (Math.Abs(min - 842) <= 4 && Math.Abs(max - 1191) <= 4) return "A3";
        return "Custom";
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B"
    };

    public void Dispose()
    {
        _disposed = true;
        _session.PagesChanged -= OnSessionPagesChanged;
        _session.AnnotationsChanged -= OnSessionAnnotationsChanged;
        _session.StateChanged -= OnSessionStateChanged;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        foreach (var page in Pages)
            page.Dispose();
    }
}
