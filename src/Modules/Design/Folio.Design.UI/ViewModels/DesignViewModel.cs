using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Design.Core.Engine;
using Folio.Design.Core.IO;
using Folio.Design.Core.Models;
using Folio.Design.Core.Services;
using Folio.Design.UI.Controls;
using Folio.UI.Abstractions;

namespace Folio.Design.UI.ViewModels;

public sealed record StencilItem(string Category, string Label, DesignNodeKind Kind, double W, double H, string Fill, string Stroke, string DefaultText);

public sealed record ComponentEntry(string Id, string Name);

public sealed record CommentRowViewModel(string Id, int Number, string Author, string Text, bool IsResolved, double X, double Y)
{
    public string StatusBadge => IsResolved ? "Resolved" : "Open";
}

public sealed partial class LayerRowViewModel : ObservableObject
{
    public LayerRowViewModel(DesignNode node, bool isSelected)
    {
        Id = node.Id;
        Name = node.IsComponentMaster ? "❖ " + node.Name : (!string.IsNullOrEmpty(node.MasterComponentId) ? "◇ " + node.Name : node.Name);
        KindBadge = node.Kind switch
        {
            DesignNodeKind.Connector => "CONN",
            DesignNodeKind.Rectangle => "RECT",
            DesignNodeKind.StickyNote => "NOTE",
            DesignNodeKind.Cylinder => "DB",
            DesignNodeKind.Diamond => "DIAM",
            DesignNodeKind.Parallelogram => "I/O",
            DesignNodeKind.Document => "DOC",
            _ => node.Kind.ToString().ToUpperInvariant()
        };
        IsVisible = node.IsVisible;
        IsLocked = node.IsLocked;
        IsSelected = isSelected;
        IndentMargin = new Avalonia.Thickness(string.IsNullOrEmpty(node.ParentId) ? 0 : 12, 0, 0, 0);
    }

    public string Id { get; }
    public string Name { get; }
    public string KindBadge { get; }
    public bool IsVisible { get; }
    public bool IsLocked { get; }
    public bool IsSelected { get; }
    public Avalonia.Thickness IndentMargin { get; }
}

public sealed partial class DesignViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly DesignDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private readonly List<DesignNode> _clipboard = [];
    private int _pasteCount;
    private bool _syncingInspector;
    private Dictionary<string, double>? _pendingOpacityOriginals;
    private Avalonia.Threading.DispatcherTimer? _opacityCommitTimer;

    public static IReadOnlyList<string> RoutingOptions { get; } = ["Orthogonal", "Curved", "Straight"];
    public static IReadOnlyList<string> DashOptions { get; } = ["Solid", "Dashed", "Dotted"];
    public static IReadOnlyList<string> ArrowOptions { get; } = ["FilledArrow", "OpenArrow", "Circle", "Diamond", "None"];
    public static IReadOnlyList<string> GradientKindOptions { get; } = ["Linear", "Radial"];
    public static IReadOnlyList<string> AutoLayoutOptions { get; } = ["None", "Horizontal", "Vertical"];
    public static IReadOnlyList<string> AlignOptions { get; } = ["Start", "Center", "End"];
    public static IReadOnlyList<string> TextAlignOptions { get; } = ["Left", "Center", "Right"];
    public static IReadOnlyList<string> FontFamilyOptions { get; } = ["Inter", "Segoe UI", "Consolas", "Georgia", "Arial"];
    public static IReadOnlyList<string> CanvasBgOptions { get; } = ["#0D1117", "#111827", "#1E293B", "#F8FAFC", "#FFFFFF"];

    public static IReadOnlyList<StencilItem> Stencils { get; } =
    [
        // Frames (Figma Artboards)
        new("Frames", "Desktop 1440×900", DesignNodeKind.Frame, 1440, 900, "#131924", "#334155", ""),
        new("Frames", "Mobile 390×844", DesignNodeKind.Frame, 390, 844, "#111827", "#334155", ""),
        new("Frames", "Slide 16:9 (960×540)", DesignNodeKind.Frame, 960, 540, "#0F172A", "#334155", ""),
        new("Frames", "A4 Document (595×842)", DesignNodeKind.Frame, 595, 842, "#FFFFFF", "#CBD5E1", ""),
        new("Frames", "UI Card Frame", DesignNodeKind.Frame, 360, 260, "#181E29", "#334155", ""),
        // Flowchart (draw.io)
        new("Flowchart", "Process Step", DesignNodeKind.Rectangle, 176, 68, "#1E293B", "#4F8CFF", "Process"),
        new("Flowchart", "Decision", DesignNodeKind.Diamond, 152, 98, "#422006", "#FBBF24", "Condition?"),
        new("Flowchart", "Start / End", DesignNodeKind.Pill, 156, 52, "#134E4A", "#2DD4BF", "Start"),
        new("Flowchart", "Input / Output", DesignNodeKind.Parallelogram, 176, 66, "#1E1B4B", "#818CF8", "Data I/O"),
        new("Flowchart", "Document", DesignNodeKind.Document, 168, 86, "#1E293B", "#60A5FA", "Report.pdf"),
        // Cloud & Architecture
        new("Architecture", "Postgres DB", DesignNodeKind.Cylinder, 144, 86, "#172554", "#60A5FA", "Postgres DB"),
        new("Architecture", "Microservice", DesignNodeKind.Rectangle, 180, 74, "#2E1065", "#A78BFA", "API Service"),
        new("Architecture", "Cloud / Cluster", DesignNodeKind.Cloud, 204, 102, "#0F172A", "#38BDF8", "Cloud Region"),
        new("Architecture", "Swimlane Pool", DesignNodeKind.Frame, 760, 220, "#0F172A", "#475569", ""),
        // UML & ERD
        new("UML / ERD", "UML Class", DesignNodeKind.Rectangle, 210, 128, "#1E293B", "#38BDF8", "UserService\n──────────\n+ id: Guid\n+ Save(): Task"),
        new("UML / ERD", "ERD Entity Table", DesignNodeKind.Rectangle, 220, 132, "#172554", "#60A5FA", "ORDERS\n──────────\nPK order_id\nFK user_id\ntotal_cents"),
        new("UML / ERD", "Actor / User", DesignNodeKind.Ellipse, 110, 110, "#134E4A", "#2DD4BF", "Actor"),
        // UI Wireframe & Sticky
        new("Wireframe", "Primary Button", DesignNodeKind.Pill, 160, 44, "#4F8CFF", "transparent", "Get Started"),
        new("Wireframe", "Text Input", DesignNodeKind.Rectangle, 240, 42, "#0F172A", "#475569", "Enter email..."),
        new("Wireframe", "Navbar Header", DesignNodeKind.Rectangle, 640, 56, "#111827", "#334155", "Folio   ·   Docs   ·   Pricing"),
        new("Wireframe", "Sticky Note", DesignNodeKind.StickyNote, 200, 124, "#FEF08A", "#EAB308", "Design note...")
    ];

    [ObservableProperty] private int _activePageIndex;
    [ObservableProperty] private string _pageRenameText = "Page 1";
    [ObservableProperty] private string _pageBgHex = "#0D1117";
    [ObservableProperty] private DesignTool _activeTool = DesignTool.Select;
    [ObservableProperty] private bool _isLayersTab = true;
    [ObservableProperty] private bool _isShapesTab;
    [ObservableProperty] private bool _isCommentsTab;
    [ObservableProperty] private bool _isDesignInspectorTab = true;
    [ObservableProperty] private bool _isCssInspectTab;
    [ObservableProperty] private string _devCodeMode = "CSS";
    [ObservableProperty] private string _stencilSearchText = string.Empty;
    [ObservableProperty] private string _newCommentText = string.Empty;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _snapToGrid = true;
    [ObservableProperty] private bool _showRulers = true;
    [ObservableProperty] private string _newColorTokenHex = "#4F8CFF";
    [ObservableProperty] private string _zoomText = "100%";
    [ObservableProperty] private string _statusText = "Scroll to pan · Ctrl+Scroll to zoom · Hover shapes to wire connectors";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private bool _isFrameSelected;
    [ObservableProperty] private bool _isConnectorSelected;
    [ObservableProperty] private bool _isMultiSelected;
    [ObservableProperty] private bool _isComponentMasterSelected;
    [ObservableProperty] private bool _hasMasterComponents;
    [ObservableProperty] private bool _canDeletePage;
    [ObservableProperty] private bool _isMermaidModalOpen;
    [ObservableProperty] private string _mermaidInput =
        "flowchart LR\n  subgraph Edge\n    A([User]) -->|HTTPS| B[API Gateway]\n  end\n  B --> C{Authenticated?}\n  C -->|Yes| D[App Service] --> F[(Postgres DB)]\n  C -->|No| E([401 Unauthorized])";

    // Inspector fields (live-applied)
    [ObservableProperty] private string _selName = string.Empty;
    [ObservableProperty] private string _selText = string.Empty;
    [ObservableProperty] private double _selX;
    [ObservableProperty] private double _selY;
    [ObservableProperty] private double _selWidth;
    [ObservableProperty] private double _selHeight;
    [ObservableProperty] private double _selRotation;
    [ObservableProperty] private double _selCornerRadius;
    [ObservableProperty] private double _selOpacity = 100;
    [ObservableProperty] private string _selFillHex = "#1E293B";
    [ObservableProperty] private string _selGradientEndHex = string.Empty;
    [ObservableProperty] private double _selGradientAngle = 135;
    [ObservableProperty] private string _selGradientKind = "Linear";
    [ObservableProperty] private string _selStrokeHex = "#4F8CFF";
    [ObservableProperty] private double _selStrokeWidth = 1.5;
    [ObservableProperty] private string _selStrokeDash = "Solid";
    [ObservableProperty] private bool _selHasShadow;
    [ObservableProperty] private string _selShadowColorHex = "#55000000";
    [ObservableProperty] private double _selShadowBlur = 14;
    [ObservableProperty] private double _selShadowOffsetX;
    [ObservableProperty] private double _selShadowOffsetY = 6;
    [ObservableProperty] private bool _selClipContent = true;
    [ObservableProperty] private string _selFontFamily = "Inter";
    [ObservableProperty] private double _selFontSize = 14;
    [ObservableProperty] private bool _selBold;
    [ObservableProperty] private bool _selItalic;
    [ObservableProperty] private string _selTextColorHex = "#F8FAFC";
    [ObservableProperty] private string _selTextAlign = "Center";
    [ObservableProperty] private string _selAutoLayout = "None";
    [ObservableProperty] private string _selLayoutAlign = "Start";
    [ObservableProperty] private double _selLayoutGap = 12;
    [ObservableProperty] private double _selLayoutPadding = 16;
    [ObservableProperty] private string _selRouting = "Orthogonal";
    [ObservableProperty] private string _selStartArrow = "None";
    [ObservableProperty] private string _selEndArrow = "FilledArrow";
    [ObservableProperty] private string _devCssCode = "/* Select a layer to inspect CSS, Tailwind, or SVG */";

    public DesignViewModel(
        DesignDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _session.StateChanged += OnSessionStateChanged;
        RefreshFilteredStencils();
        RefreshAll();
    }

    public DesignCanvasControl? CanvasControl { get; set; }
    public ObservableCollection<string> PageNames { get; } = [];
    public ObservableCollection<LayerRowViewModel> Layers { get; } = [];
    public ObservableCollection<StencilItem> FilteredStencils { get; } = [];
    public ObservableCollection<ComponentEntry> MasterComponents { get; } = [];
    public ObservableCollection<CommentRowViewModel> Comments { get; } = [];
    public ObservableCollection<string> ColorTokens { get; } = [];

    public DesignPage CurrentPage =>
        _session.Model.Pages[Math.Clamp(ActivePageIndex, 0, Math.Max(0, _session.Model.Pages.Count - 1))];

    public bool IsToolSelect => ActiveTool == DesignTool.Select;
    public bool IsToolHand => ActiveTool == DesignTool.Hand;
    public bool IsToolFrame => ActiveTool == DesignTool.Frame;
    public bool IsToolRect => ActiveTool == DesignTool.Rectangle;
    public bool IsToolEllipse => ActiveTool == DesignTool.Ellipse;
    public bool IsToolDiamond => ActiveTool == DesignTool.Diamond;
    public bool IsToolText => ActiveTool == DesignTool.Text;
    public bool IsToolConnector => ActiveTool == DesignTool.Connector;
    public bool IsToolPen => ActiveTool == DesignTool.Pen;
    public bool IsToolPencil => ActiveTool == DesignTool.Pencil;
    public bool IsToolEyedropper => ActiveTool == DesignTool.Eyedropper;
    public bool IsToolSticky => ActiveTool == DesignTool.Sticky;
    public bool IsToolComment => ActiveTool == DesignTool.Comment;

    public bool IsDevCss => string.Equals(DevCodeMode, "CSS", StringComparison.OrdinalIgnoreCase);
    public bool IsDevTailwind => string.Equals(DevCodeMode, "Tailwind", StringComparison.OrdinalIgnoreCase);
    public bool IsDevSvg => string.Equals(DevCodeMode, "SVG", StringComparison.OrdinalIgnoreCase);

    partial void OnActiveToolChanged(DesignTool value)
    {
        if (CanvasControl is not null) CanvasControl.ActiveTool = value;
        OnPropertyChanged(nameof(IsToolSelect));
        OnPropertyChanged(nameof(IsToolHand));
        OnPropertyChanged(nameof(IsToolFrame));
        OnPropertyChanged(nameof(IsToolRect));
        OnPropertyChanged(nameof(IsToolEllipse));
        OnPropertyChanged(nameof(IsToolDiamond));
        OnPropertyChanged(nameof(IsToolText));
        OnPropertyChanged(nameof(IsToolConnector));
        OnPropertyChanged(nameof(IsToolPen));
        OnPropertyChanged(nameof(IsToolPencil));
        OnPropertyChanged(nameof(IsToolEyedropper));
        OnPropertyChanged(nameof(IsToolSticky));
        OnPropertyChanged(nameof(IsToolComment));
    }

    partial void OnStencilSearchTextChanged(string value) => RefreshFilteredStencils();

    partial void OnDevCodeModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsDevCss));
        OnPropertyChanged(nameof(IsDevTailwind));
        OnPropertyChanged(nameof(IsDevSvg));
        UpdateDevCode();
    }

    partial void OnShowGridChanged(bool value)
    {
        if (CanvasControl is not null) { CanvasControl.ShowGrid = value; CanvasControl.InvalidateVisual(); }
    }

    partial void OnSnapToGridChanged(bool value)
    {
        if (CanvasControl is not null) CanvasControl.SnapToGrid = value;
    }

    partial void OnShowRulersChanged(bool value)
    {
        if (CanvasControl is not null) { CanvasControl.ShowRulers = value; CanvasControl.InvalidateVisual(); }
    }

    partial void OnActivePageIndexChanged(int value)
    {
        if (CanvasControl is not null)
        {
            CanvasControl.SelectedIds.Clear();
            CanvasControl.Page = CurrentPage;
            CanvasControl.InvalidateVisual();
        }
        PageRenameText = CurrentPage.Name;
        PageBgHex = CurrentPage.BackgroundHex;
        RefreshLayersAndInspector();
    }

    // Live-apply hooks for instant Figma-style Inspector edits
    partial void OnSelStrokeDashChanged(string value) => LiveApplyStyle();
    partial void OnSelGradientKindChanged(string value) => LiveApplyStyle();
    partial void OnSelHasShadowChanged(bool value) => LiveApplyStyle();
    partial void OnSelClipContentChanged(bool value) => LiveApplyStyle();
    partial void OnSelFontFamilyChanged(string value) => LiveApplyStyle();
    partial void OnSelBoldChanged(bool value) => LiveApplyStyle();
    partial void OnSelItalicChanged(bool value) => LiveApplyStyle();
    partial void OnSelTextAlignChanged(string value) => LiveApplyStyle();
    partial void OnSelAutoLayoutChanged(string value) => LiveApplyStyle();
    partial void OnSelLayoutAlignChanged(string value) => LiveApplyStyle();
    partial void OnSelRoutingChanged(string value) => LiveApplyStyle();
    partial void OnSelStartArrowChanged(string value) => LiveApplyStyle();
    partial void OnSelEndArrowChanged(string value) => LiveApplyStyle();
    partial void OnSelOpacityChanged(double value) => PreviewOpacityLive(value);

    private void PreviewOpacityLive(double opacityPercent)
    {
        if (_syncingInspector || CanvasControl is null || CanvasControl.SelectedIds.Count == 0)
            return;

        var selectedIds = CanvasControl.SelectedIds;
        if (_pendingOpacityOriginals is null)
        {
            _pendingOpacityOriginals = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var n in CurrentPage.Nodes.Where(x => selectedIds.Contains(x.Id)))
                _pendingOpacityOriginals[n.Id] = n.Opacity;
        }

        var nextOpacity = Math.Clamp(opacityPercent / 100.0, 0.05, 1.0);
        foreach (var n in CurrentPage.Nodes.Where(x => selectedIds.Contains(x.Id)))
            n.Opacity = nextOpacity;

        CanvasControl.InvalidateVisual();
        UpdateDevCode();

        _opacityCommitTimer ??= new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _opacityCommitTimer.Tick -= OnOpacityCommitTimerTick;
        _opacityCommitTimer.Tick += OnOpacityCommitTimerTick;
        _opacityCommitTimer.Stop();
        _opacityCommitTimer.Start();
    }

    private void OnOpacityCommitTimerTick(object? sender, EventArgs e)
    {
        _opacityCommitTimer?.Stop();
        CommitPendingOpacity();
    }

    public void CommitPendingOpacity()
    {
        _opacityCommitTimer?.Stop();
        if (_pendingOpacityOriginals is null || _pendingOpacityOriginals.Count == 0)
            return;

        var originals = _pendingOpacityOriginals;
        _pendingOpacityOriginals = null;
        var nextOpacity = Math.Clamp(SelOpacity / 100.0, 0.05, 1.0);
        var changed = false;
        foreach (var (id, orig) in originals)
        {
            if (Math.Abs(orig - nextOpacity) > 0.004)
                changed = true;
            var liveNode = CurrentPage.Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));
            if (liveNode is not null)
                liveNode.Opacity = orig; // Restore before ExecuteMutation so Undo captures original value
        }

        if (!changed) return;

        var pageId = CurrentPage.Id;
        var targetIds = originals.Keys.ToHashSet(StringComparer.Ordinal);
        _session.ExecuteMutation("Change Opacity", doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is null) return;
            foreach (var n in page.Nodes.Where(x => targetIds.Contains(x.Id)))
                n.Opacity = nextOpacity;
        });
    }

    private void LiveApplyStyle()
    {
        if (!_syncingInspector && HasSelection)
            ApplyInspectorChanges();
    }

    private void RefreshFilteredStencils()
    {
        FilteredStencils.Clear();
        var q = StencilSearchText.Trim();
        foreach (var item in Stencils)
        {
            if (string.IsNullOrEmpty(q) ||
                item.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredStencils.Add(item);
            }
        }
    }

    [RelayCommand] public void SetTool(string toolName)
    {
        if (Enum.TryParse<DesignTool>(toolName, true, out var tool))
            ActiveTool = tool;
    }

    [RelayCommand] public void SelectLeftTab(string tab)
    {
        IsLayersTab = string.Equals(tab, "Layers", StringComparison.OrdinalIgnoreCase);
        IsShapesTab = string.Equals(tab, "Shapes", StringComparison.OrdinalIgnoreCase);
        IsCommentsTab = string.Equals(tab, "Comments", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand] public void SelectInspectorTab(string tab)
    {
        IsDesignInspectorTab = string.Equals(tab, "Design", StringComparison.OrdinalIgnoreCase);
        IsCssInspectTab = !IsDesignInspectorTab;
    }

    [RelayCommand] public void SetDevCodeMode(string mode) => DevCodeMode = mode;

    [RelayCommand] public void AddPage()
    {
        _session.ExecuteMutation("Add Page", doc =>
        {
            doc.Pages.Add(new DesignPage { Name = $"Page {doc.Pages.Count + 1}" });
        });
        ActivePageIndex = _session.Model.Pages.Count - 1;
        RefreshAll();
    }

    [RelayCommand] public void RenameCurrentPage()
    {
        var name = PageRenameText.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Rename Page", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is not null) p.Name = name;
        });
        StatusText = $"Renamed page to {name}";
    }

    [RelayCommand] public void DuplicateCurrentPage()
    {
        var clone = CurrentPage.Clone();
        clone.Id = Guid.NewGuid().ToString("N")[..10];
        clone.Name = CurrentPage.Name + " Copy";
        _session.ExecuteMutation("Duplicate Page", doc => doc.Pages.Add(clone));
        ActivePageIndex = _session.Model.Pages.Count - 1;
        RefreshAll();
        StatusText = $"Duplicated page as {clone.Name}";
    }

    [RelayCommand] public void DeleteCurrentPage()
    {
        if (_session.Model.Pages.Count <= 1) return;
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Delete Page", doc =>
        {
            if (doc.Pages.Count > 1)
                doc.Pages.RemoveAll(p => p.Id == pageId);
        });
        ActivePageIndex = Math.Clamp(ActivePageIndex, 0, _session.Model.Pages.Count - 1);
        RefreshAll();
    }

    [RelayCommand] public void SetCanvasBackground(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Change Canvas Background", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is not null) p.BackgroundHex = hex;
        });
        PageBgHex = hex;
        StatusText = $"Canvas background set to {hex}";
    }

    [RelayCommand] public void InsertStencil(StencilItem? item)
    {
        if (item is null) return;
        var pageId = CurrentPage.Id;
        var cx = CanvasControl is not null ? Math.Round((CanvasControl.Bounds.Width / 2.0 - CanvasControl.PanX) / CanvasControl.Zoom - item.W / 2.0) : 160;
        var cy = CanvasControl is not null ? Math.Round((CanvasControl.Bounds.Height / 2.0 - CanvasControl.PanY) / CanvasControl.Zoom - item.H / 2.0) : 140;

        var node = new DesignNode
        {
            Name = item.Label,
            Kind = item.Kind,
            X = cx, Y = cy, Width = item.W, Height = item.H,
            FillHex = item.Fill, StrokeHex = item.Stroke, StrokeWidth = item.Stroke == "transparent" ? 0 : 1.75,
            Text = item.DefaultText,
            TextColorHex = item.Kind == DesignNodeKind.StickyNote || item.Fill == "#FFFFFF" ? "#1E293B" : "#F8FAFC",
            Bold = item.Kind is DesignNodeKind.Pill or DesignNodeKind.Diamond,
            HasShadow = item.Kind != DesignNodeKind.Frame
        };
        _session.ExecuteMutation($"Insert {item.Label}", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.Add(node.Clone());
        });
        if (CanvasControl is not null)
        {
            CanvasControl.SelectedIds.Clear();
            CanvasControl.SelectedIds.Add(node.Id);
            CanvasControl.InvalidateVisual();
        }
        RefreshLayersAndInspector();
        StatusText = $"Inserted {item.Label}";
    }

    [RelayCommand] public async Task InsertImageAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg", ".webp", ".bmp"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var bytes = await File.ReadAllBytesAsync(path);
        var b64 = Convert.ToBase64String(bytes);
        var pageId = CurrentPage.Id;
        var imgNode = new DesignNode
        {
            Name = Path.GetFileNameWithoutExtension(path),
            Kind = DesignNodeKind.Image,
            X = 140, Y = 120, Width = 280, Height = 180,
            FillHex = "transparent", StrokeHex = "#334155", StrokeWidth = 1,
            ImageBase64 = b64
        };
        _session.ExecuteMutation("Insert Image", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.Add(imgNode.Clone());
        });
        StatusText = $"Embedded {Path.GetFileName(path)}";
    }

    [RelayCommand] public void ApplyInspectorChanges()
    {
        if (_syncingInspector || CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var selectedIds = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var primaryId = CanvasControl.SelectedIds.First();
        var single = selectedIds.Count == 1;
        var pageId = CurrentPage.Id;

        _session.ExecuteMutation("Edit Properties", doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is null) return;
            foreach (var n in page.Nodes.Where(x => selectedIds.Contains(x.Id)))
            {
                if (single && string.Equals(n.Id, primaryId, StringComparison.Ordinal))
                {
                    n.Name = string.IsNullOrWhiteSpace(SelName) ? n.Name : SelName.Trim();
                    n.Text = SelText ?? string.Empty;
                    n.X = SelX;
                    n.Y = SelY;
                    n.Width = Math.Max(16, SelWidth);
                    n.Height = Math.Max(16, SelHeight);
                    n.Rotation = SelRotation;
                }

                n.CornerRadius = Math.Clamp(SelCornerRadius, 0, 200);
                n.Opacity = Math.Clamp(SelOpacity / 100.0, 0.05, 1.0);
                n.FillHex = SelFillHex;
                n.GradientEndHex = string.IsNullOrWhiteSpace(SelGradientEndHex) ? null : SelGradientEndHex.Trim();
                n.GradientAngle = SelGradientAngle;
                if (Enum.TryParse<DesignGradientKind>(SelGradientKind, out var gk)) n.GradientKind = gk;
                n.StrokeHex = SelStrokeHex;
                n.StrokeWidth = Math.Clamp(SelStrokeWidth, 0, 20);
                n.StrokeDash = SelStrokeDash;
                n.HasShadow = SelHasShadow;
                n.ShadowColorHex = string.IsNullOrWhiteSpace(SelShadowColorHex) ? "#55000000" : SelShadowColorHex.Trim();
                n.ShadowBlur = Math.Clamp(SelShadowBlur, 0, 64);
                n.ShadowOffsetX = Math.Clamp(SelShadowOffsetX, -64, 64);
                n.ShadowOffsetY = Math.Clamp(SelShadowOffsetY, -64, 64);
                n.ClipContent = SelClipContent;
                n.FontFamily = string.IsNullOrWhiteSpace(SelFontFamily) ? "Inter" : SelFontFamily;
                n.FontSize = Math.Clamp(SelFontSize, 8, 96);
                n.Bold = SelBold;
                n.Italic = SelItalic;
                n.TextColorHex = string.IsNullOrWhiteSpace(SelTextColorHex) ? "#F8FAFC" : SelTextColorHex.Trim();
                n.TextAlign = SelTextAlign;
                if (Enum.TryParse<AutoLayoutDirection>(SelAutoLayout, out var dir)) n.AutoLayout = dir;
                n.LayoutAlign = SelLayoutAlign;
                n.LayoutGap = Math.Clamp(SelLayoutGap, 0, 120);
                n.LayoutPadding = Math.Clamp(SelLayoutPadding, 0, 120);
                if (Enum.TryParse<ConnectorRouting>(SelRouting, out var r)) n.Routing = r;
                if (Enum.TryParse<ArrowHeadStyle>(SelStartArrow, out var sa)) n.StartArrow = sa;
                if (Enum.TryParse<ArrowHeadStyle>(SelEndArrow, out var ea)) n.EndArrow = ea;

                if (n.IsFrame && n.AutoLayout != AutoLayoutDirection.None)
                    DesignLayoutEngine.ApplyAutoLayout(page, n);
            }
        });
        RefreshLayersAndInspector();
    }

    [RelayCommand] public void ApplyFillSwatch(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        SelFillHex = hex;
        ApplyInspectorChanges();
    }

    public void OnColorSampledFromCanvas(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        NewColorTokenHex = hex;
        if (HasSelection)
        {
            SelFillHex = hex;
            ApplyInspectorChanges();
            StatusText = $"Sampled {hex} and applied to selection";
        }
        else
        {
            StatusText = $"Sampled color {hex}";
        }
    }

    [RelayCommand] public void AddColorToken()
    {
        var hex = (HasSelection && !string.IsNullOrWhiteSpace(SelFillHex) ? SelFillHex : NewColorTokenHex).Trim();
        if (string.IsNullOrWhiteSpace(hex) || !hex.StartsWith('#')) return;
        if (_session.Model.ColorTokens.Contains(hex, StringComparer.OrdinalIgnoreCase)) return;
        _session.ExecuteMutation("Add Color Token", doc => doc.ColorTokens.Add(hex));
        StatusText = $"Saved color token {hex}";
    }

    [RelayCommand] public void RemoveColorToken(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        _session.ExecuteMutation("Remove Color Token", doc => doc.ColorTokens.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase)));
    }

    [RelayCommand] public void ClearPageGuides()
    {
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Clear Ruler Guides", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null) return;
            p.VerticalGuides.Clear();
            p.HorizontalGuides.Clear();
        });
        StatusText = "Cleared page ruler guides";
    }

    [RelayCommand] public void BooleanOp(string? opName)
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count < 2 || string.IsNullOrWhiteSpace(opName))
        {
            StatusText = "Select 2 or more shapes to run a Boolean operation";
            return;
        }
        if (!Enum.TryParse<VectorBooleanOp>(opName, true, out var op)) return;

        var selectedNodes = CurrentPage.Nodes
            .Where(n => CanvasControl.SelectedIds.Contains(n.Id) && !n.IsConnector && !n.IsFrame && !n.IsLocked)
            .ToList();
        if (selectedNodes.Count < 2)
        {
            StatusText = "Select at least 2 unlocked vector shapes for Boolean operations";
            return;
        }

        var result = DesignVectorEngine.PerformBooleanOp(selectedNodes, op);
        if (result is null)
        {
            StatusText = $"Boolean {op} produced an empty path";
            return;
        }

        var pageId = CurrentPage.Id;
        var removeIds = selectedNodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        _session.ExecuteMutation($"Boolean {op}", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null) return;
            p.Nodes.RemoveAll(n => removeIds.Contains(n.Id));
            p.Nodes.Add(result.Clone());
        });

        CanvasControl.SelectedIds.Clear();
        CanvasControl.SelectedIds.Add(result.Id);
        RefreshLayersAndInspector();
        CanvasControl.InvalidateVisual();
        StatusText = $"Applied Boolean {op} → editable Bézier path ({result.BezierAnchors.Count} anchors)";
    }

    [RelayCommand] public void ApplyAutoLayoutNow()
    {
        var sel = GetPrimarySelected();
        if (sel is null || !sel.IsFrame) return;
        var pageId = CurrentPage.Id;
        var frameId = sel.Id;
        var count = 0;
        _session.ExecuteMutation("Apply Flex Auto-Layout", doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.Id == pageId);
            var frame = page?.Nodes.FirstOrDefault(n => n.Id == frameId);
            if (page is null || frame is null) return;
            if (frame.AutoLayout == AutoLayoutDirection.None)
                frame.AutoLayout = AutoLayoutDirection.Vertical;
            count = DesignLayoutEngine.ApplyAutoLayout(page, frame);
        });
        StatusText = $"Reflowed {count} layer{(count == 1 ? "" : "s")} with Auto-Layout";
    }

    // Reusable Components (Figma Master / Instance)
    [RelayCommand] public void MakeComponent()
    {
        var sel = GetPrimarySelected();
        if (sel is null || sel.IsConnector) return;
        var pageId = CurrentPage.Id;
        var nodeId = sel.Id;
        _session.ExecuteMutation("Create Component Master", doc =>
        {
            var n = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.FirstOrDefault(x => x.Id == nodeId);
            if (n is not null)
            {
                n.IsComponentMaster = true;
                n.MasterComponentId = null;
            }
        });
        StatusText = $"Created Component Master: {sel.Name}";
    }

    [RelayCommand] public void InsertComponentInstance(string? masterId)
    {
        if (string.IsNullOrWhiteSpace(masterId)) return;
        var master = _session.Model.Pages
            .SelectMany(p => p.Nodes)
            .FirstOrDefault(n => string.Equals(n.Id, masterId, StringComparison.Ordinal));
        if (master is null) return;
        var onCurrentPage = CurrentPage.Nodes.Any(n => string.Equals(n.Id, masterId, StringComparison.Ordinal));
        var pageId = CurrentPage.Id;
        var inst = master.Clone();
        inst.Id = Guid.NewGuid().ToString("N")[..10];
        inst.IsComponentMaster = false;
        inst.MasterComponentId = master.Id;
        inst.X = onCurrentPage ? master.X + master.Width + 32 : 120;
        inst.Y = onCurrentPage ? master.Y : 120;
        _session.ExecuteMutation("Insert Component Instance", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.Add(inst.Clone());
        });
        if (CanvasControl is not null)
        {
            CanvasControl.SelectedIds.Clear();
            CanvasControl.SelectedIds.Add(inst.Id);
            CanvasControl.InvalidateVisual();
        }
        RefreshLayersAndInspector();
        StatusText = $"Inserted instance of {master.Name}";
    }

    [RelayCommand] public void SyncComponentInstances()
    {
        var sel = GetPrimarySelected();
        if (sel is null || !sel.IsComponentMaster) return;
        var masterId = sel.Id;
        var updated = 0;
        _session.ExecuteMutation("Sync Component Instances", doc =>
        {
            var master = doc.Pages.SelectMany(p => p.Nodes).FirstOrDefault(n => string.Equals(n.Id, masterId, StringComparison.Ordinal));
            if (master is null) return;
            foreach (var inst in doc.Pages.SelectMany(p => p.Nodes).Where(n => string.Equals(n.MasterComponentId, masterId, StringComparison.Ordinal)))
            {
                inst.Width = master.Width;
                inst.Height = master.Height;
                inst.CornerRadius = master.CornerRadius;
                inst.Opacity = master.Opacity;
                inst.FillHex = master.FillHex;
                inst.GradientEndHex = master.GradientEndHex;
                inst.GradientAngle = master.GradientAngle;
                inst.GradientKind = master.GradientKind;
                inst.StrokeHex = master.StrokeHex;
                inst.StrokeWidth = master.StrokeWidth;
                inst.StrokeDash = master.StrokeDash;
                inst.HasShadow = master.HasShadow;
                inst.ShadowColorHex = master.ShadowColorHex;
                inst.ShadowBlur = master.ShadowBlur;
                inst.ShadowOffsetX = master.ShadowOffsetX;
                inst.ShadowOffsetY = master.ShadowOffsetY;
                inst.ClipContent = master.ClipContent;
                inst.FontFamily = master.FontFamily;
                inst.FontSize = master.FontSize;
                inst.Bold = master.Bold;
                inst.Italic = master.Italic;
                inst.TextColorHex = master.TextColorHex;
                inst.TextAlign = master.TextAlign;
                inst.IsClosedPath = master.IsClosedPath;
                inst.Points = master.Points.ToList();
                inst.BezierAnchors = master.BezierAnchors.ToList();
                updated++;
            }
        });
        StatusText = $"Synced {updated} component instance{(updated == 1 ? "" : "s")} across all pages from {sel.Name}";
    }

    // Design Comments / Pins
    public void AddCommentAt(double x, double y, string? text = null)
    {
        var body = string.IsNullOrWhiteSpace(text) ? (string.IsNullOrWhiteSpace(NewCommentText) ? "Review note" : NewCommentText.Trim()) : text.Trim();
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Add Comment Pin", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Comments.Add(new DesignComment
            {
                X = Math.Round(x),
                Y = Math.Round(y),
                Text = body
            });
        });
        NewCommentText = string.Empty;
        SelectLeftTab("Comments");
        StatusText = "Pinned comment on canvas";
    }

    [RelayCommand] public void ToggleCommentResolved(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Toggle Comment Resolved", doc =>
        {
            var c = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Comments.FirstOrDefault(x => x.Id == id);
            if (c is not null) c.IsResolved = !c.IsResolved;
        });
    }

    [RelayCommand] public void DeleteComment(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Delete Comment", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Comments.RemoveAll(x => x.Id == id);
        });
    }

    public void JumpToComment(string id)
    {
        var c = CurrentPage.Comments.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
        if (c is null) return;
        SelectLeftTab("Comments");
        CanvasControl?.PanToPoint(c.X, c.Y);
        StatusText = $"Comment: {c.Text}";
    }

    [RelayCommand] public void AutoArrangeTopDown() => RunAutoArrange(false);
    [RelayCommand] public void AutoArrangeLeftRight() => RunAutoArrange(true);

    private void RunAutoArrange(bool leftToRight)
    {
        var pageId = CurrentPage.Id;
        var arranged = 0;
        _session.ExecuteMutation(leftToRight ? "Auto-Arrange Left-Right" : "Auto-Arrange Top-Down", doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is not null)
                arranged = DesignLayoutEngine.AutoArrangeDiagram(page, leftToRight);
        });
        CanvasControl?.ZoomToFit();
        StatusText = $"Auto-arranged {arranged} diagram nodes ({(leftToRight ? "Left → Right" : "Top → Down")})";
    }

    [RelayCommand] public void OpenMermaidModal() => IsMermaidModalOpen = true;
    [RelayCommand] public void CloseMermaidModal() => IsMermaidModalOpen = false;

    [RelayCommand] public void ExportMermaidFromCanvas()
    {
        MermaidInput = MermaidDiagramImporter.ExportFromPage(CurrentPage, leftToRight: true);
        IsMermaidModalOpen = true;
        StatusText = "Exported current canvas to Mermaid code";
    }

    [RelayCommand] public void ImportMermaidDiagram()
    {
        var parsed = MermaidDiagramImporter.ParseToPage(MermaidInput, "Mermaid Diagram");
        if (parsed.Nodes.Count == 0)
        {
            StatusText = "No Mermaid nodes found (try: flowchart LR / A[Start] --> B[End])";
            return;
        }
        _session.ExecuteMutation("Import Mermaid Diagram", doc => doc.Pages.Add(parsed));
        ActivePageIndex = _session.Model.Pages.Count - 1;
        IsMermaidModalOpen = false;
        RefreshAll();
        CanvasControl?.ZoomToFit();
        StatusText = $"Imported {parsed.Nodes.Count} nodes & smart connectors from Mermaid";
    }

    // Clipboard, Selection & Nudge
    [RelayCommand] public void SelectAll()
    {
        if (CanvasControl is null) return;
        CanvasControl.SelectedIds.Clear();
        foreach (var n in CurrentPage.Nodes.Where(x => x.IsVisible && !x.IsLocked))
            CanvasControl.SelectedIds.Add(n.Id);
        RefreshLayersAndInspector();
        CanvasControl.InvalidateVisual();
    }

    [RelayCommand] public void CopySelected()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds;
        _clipboard.Clear();
        foreach (var n in CurrentPage.Nodes.Where(x => ids.Contains(x.Id)))
            _clipboard.Add(n.Clone());
        _pasteCount = 0;
        StatusText = $"Copied {_clipboard.Count} layer{(_clipboard.Count == 1 ? "" : "s")}";
    }

    [RelayCommand] public void CutSelected()
    {
        CopySelected();
        DeleteSelected();
    }

    [RelayCommand] public void PasteClipboard()
    {
        if (CanvasControl is null || _clipboard.Count == 0) return;
        _pasteCount++;
        var offset = 24 * _pasteCount;
        var pageId = CurrentPage.Id;
        var newIds = new List<string>();
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var groupMap = new Dictionary<string, string>(StringComparer.Ordinal);

        var clones = _clipboard.Select(n =>
        {
            var c = n.Clone();
            c.Id = Guid.NewGuid().ToString("N")[..10];
            idMap[n.Id] = c.Id;
            c.X += offset;
            c.Y += offset;
            if (c.IsConnector) { c.EndX += offset; c.EndY += offset; }
            if (!string.IsNullOrEmpty(c.GroupId))
            {
                if (!groupMap.TryGetValue(c.GroupId, out var ng))
                    groupMap[c.GroupId] = ng = Guid.NewGuid().ToString("N")[..8];
                c.GroupId = ng;
            }
            newIds.Add(c.Id);
            return c;
        }).ToList();

        foreach (var c in clones)
        {
            if (c.ParentId is not null && idMap.TryGetValue(c.ParentId, out var np)) c.ParentId = np;
            if (c.SourceNodeId is not null && idMap.TryGetValue(c.SourceNodeId, out var ns)) c.SourceNodeId = ns;
            if (c.TargetNodeId is not null && idMap.TryGetValue(c.TargetNodeId, out var nt)) c.TargetNodeId = nt;
        }

        _session.ExecuteMutation("Paste Layers", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.AddRange(clones.Select(x => x.Clone()));
        });
        CanvasControl.SelectedIds.Clear();
        foreach (var id in newIds) CanvasControl.SelectedIds.Add(id);
        RefreshLayersAndInspector();
        CanvasControl.InvalidateVisual();
        StatusText = $"Pasted {clones.Count} layer{(clones.Count == 1 ? "" : "s")}";
    }

    public void NudgeSelected(double dx, double dy)
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Nudge Layers", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null) return;
            foreach (var n in p.Nodes.Where(x => ids.Contains(x.Id) && !x.IsLocked))
            {
                n.X += dx;
                n.Y += dy;
                if (n.IsConnector && n.SourceNodeId is null) { n.EndX += dx; n.EndY += dy; }
            }
        });
    }

    // Z-Order & Flip
    [RelayCommand] public void BringForward() => ReorderSelected(+1, false);
    [RelayCommand] public void BringToFront() => ReorderSelected(+1, true);
    [RelayCommand] public void SendBackward() => ReorderSelected(-1, false);
    [RelayCommand] public void SendToBack() => ReorderSelected(-1, true);

    private void ReorderSelected(int dir, bool extreme)
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation(dir > 0 ? "Bring Forward" : "Send Backward", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null || p.Nodes.Count < 2) return;
            if (extreme)
            {
                var moved = p.Nodes.Where(n => ids.Contains(n.Id)).ToList();
                var rest = p.Nodes.Where(n => !ids.Contains(n.Id)).ToList();
                p.Nodes.Clear();
                if (dir > 0) { p.Nodes.AddRange(rest); p.Nodes.AddRange(moved); }
                else { p.Nodes.AddRange(moved); p.Nodes.AddRange(rest); }
            }
            else if (dir > 0)
            {
                for (var i = p.Nodes.Count - 2; i >= 0; i--)
                {
                    if (ids.Contains(p.Nodes[i].Id) && !ids.Contains(p.Nodes[i + 1].Id))
                        (p.Nodes[i], p.Nodes[i + 1]) = (p.Nodes[i + 1], p.Nodes[i]);
                }
            }
            else
            {
                for (var i = 1; i < p.Nodes.Count; i++)
                {
                    if (ids.Contains(p.Nodes[i].Id) && !ids.Contains(p.Nodes[i - 1].Id))
                        (p.Nodes[i], p.Nodes[i - 1]) = (p.Nodes[i - 1], p.Nodes[i]);
                }
            }
        });
    }

    [RelayCommand] public void FlipHorizontal() => FlipSelected(horizontal: true);
    [RelayCommand] public void FlipVertical() => FlipSelected(horizontal: false);

    private void FlipSelected(bool horizontal)
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation(horizontal ? "Flip Horizontal" : "Flip Vertical", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            var nodes = p?.Nodes.Where(n => ids.Contains(n.Id) && !n.IsLocked && !n.IsConnector).ToList();
            if (nodes is null || nodes.Count == 0) return;
            var minX = nodes.Min(n => n.X); var maxX = nodes.Max(n => n.X + n.Width);
            var minY = nodes.Min(n => n.Y); var maxY = nodes.Max(n => n.Y + n.Height);
            foreach (var n in nodes)
            {
                if (horizontal)
                {
                    n.X = Math.Round(maxX - (n.X - minX) - n.Width);
                    DesignVectorEngine.FlipNodeGeometry(n, horizontal: true);
                    n.Rotation = -n.Rotation;
                }
                else
                {
                    n.Y = Math.Round(maxY - (n.Y - minY) - n.Height);
                    DesignVectorEngine.FlipNodeGeometry(n, horizontal: false);
                    n.Rotation = -n.Rotation;
                }
            }
        });
    }

    [RelayCommand] public void GroupSelected()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count < 2) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var gid = Guid.NewGuid().ToString("N")[..8];
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Group Layers", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null) return;
            foreach (var n in p.Nodes.Where(x => ids.Contains(x.Id)))
                n.GroupId = gid;
        });
        StatusText = $"Grouped {ids.Count} layers";
    }

    [RelayCommand] public void UngroupSelected()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Ungroup Layers", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null) return;
            foreach (var n in p.Nodes.Where(x => ids.Contains(x.Id)))
                n.GroupId = null;
        });
        StatusText = "Ungrouped selection";
    }

    [RelayCommand] public void AlignSelected(string? mode)
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count < 2 || string.IsNullOrWhiteSpace(mode)) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation($"Align {mode}", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            var nodes = p?.Nodes.Where(x => ids.Contains(x.Id) && !x.IsConnector && !x.IsLocked).ToList();
            if (nodes is null || nodes.Count < 2) return;
            switch (mode)
            {
                case "Left": { var min = nodes.Min(n => n.X); foreach (var n in nodes) n.X = min; break; }
                case "Center": { var cx = (nodes.Min(n => n.X) + nodes.Max(n => n.X + n.Width)) / 2; foreach (var n in nodes) n.X = Math.Round(cx - n.Width / 2); break; }
                case "Right": { var max = nodes.Max(n => n.X + n.Width); foreach (var n in nodes) n.X = max - n.Width; break; }
                case "Top": { var min = nodes.Min(n => n.Y); foreach (var n in nodes) n.Y = min; break; }
                case "Middle": { var cy = (nodes.Min(n => n.Y) + nodes.Max(n => n.Y + n.Height)) / 2; foreach (var n in nodes) n.Y = Math.Round(cy - n.Height / 2); break; }
                case "Bottom": { var max = nodes.Max(n => n.Y + n.Height); foreach (var n in nodes) n.Y = max - n.Height; break; }
                case "DistributeH" when nodes.Count >= 3:
                {
                    var ordered = nodes.OrderBy(n => n.X).ToList();
                    var totalW = ordered.Sum(n => n.Width);
                    var span = (ordered[^1].X + ordered[^1].Width) - ordered[0].X;
                    var gap = (span - totalW) / (ordered.Count - 1);
                    var curX = ordered[0].X;
                    foreach (var n in ordered) { n.X = Math.Round(curX); curX += n.Width + gap; }
                    break;
                }
                case "DistributeV" when nodes.Count >= 3:
                {
                    var ordered = nodes.OrderBy(n => n.Y).ToList();
                    var totalH = ordered.Sum(n => n.Height);
                    var span = (ordered[^1].Y + ordered[^1].Height) - ordered[0].Y;
                    var gap = (span - totalH) / (ordered.Count - 1);
                    var curY = ordered[0].Y;
                    foreach (var n in ordered) { n.Y = Math.Round(curY); curY += n.Height + gap; }
                    break;
                }
            }
        });
    }

    [RelayCommand] public void DuplicateSelected()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        var newIds = new List<string>();
        _session.ExecuteMutation("Duplicate Layers", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            if (p is null) return;
            var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var groupMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var clones = p.Nodes.Where(n => ids.Contains(n.Id)).Select(n =>
            {
                var c = n.Clone();
                c.Id = Guid.NewGuid().ToString("N")[..10];
                idMap[n.Id] = c.Id;
                c.Name += " Copy";
                c.X += 24;
                c.Y += 24;
                if (c.IsConnector) { c.EndX += 24; c.EndY += 24; }
                if (!string.IsNullOrEmpty(c.GroupId))
                {
                    if (!groupMap.TryGetValue(c.GroupId, out var ng))
                        groupMap[c.GroupId] = ng = Guid.NewGuid().ToString("N")[..8];
                    c.GroupId = ng;
                }
                newIds.Add(c.Id);
                return c;
            }).ToList();

            foreach (var c in clones)
            {
                if (c.ParentId is not null && idMap.TryGetValue(c.ParentId, out var np)) c.ParentId = np;
                if (c.SourceNodeId is not null && idMap.TryGetValue(c.SourceNodeId, out var ns)) c.SourceNodeId = ns;
                if (c.TargetNodeId is not null && idMap.TryGetValue(c.TargetNodeId, out var nt)) c.TargetNodeId = nt;
            }
            p.Nodes.AddRange(clones);
        });
        CanvasControl.SelectedIds.Clear();
        foreach (var id in newIds) CanvasControl.SelectedIds.Add(id);
        RefreshLayersAndInspector();
        CanvasControl.InvalidateVisual();
    }

    [RelayCommand] public void DeleteSelected()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return;
        var ids = CanvasControl.SelectedIds.ToHashSet(StringComparer.Ordinal);
        var pageId = CurrentPage.Id;
        var unlockedIds = CurrentPage.Nodes.Where(n => ids.Contains(n.Id) && !n.IsLocked).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        if (unlockedIds.Count == 0)
        {
            StatusText = "Selected layer(s) are locked — unlock first to delete";
            return;
        }
        _session.ExecuteMutation("Delete Layers", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            p?.Nodes.RemoveAll(n => unlockedIds.Contains(n.Id) || (n.IsConnector && (unlockedIds.Contains(n.SourceNodeId ?? "") || unlockedIds.Contains(n.TargetNodeId ?? ""))));
        });
        foreach (var id in unlockedIds) CanvasControl.SelectedIds.Remove(id);
        RefreshLayersAndInspector();
        CanvasControl.InvalidateVisual();
    }

    public void SelectLayerById(string id)
    {
        if (CanvasControl is null) return;
        CanvasControl.SelectedIds.Clear();
        CanvasControl.SelectedIds.Add(id);
        RefreshLayersAndInspector();
        CanvasControl.InvalidateVisual();
    }

    public void ToggleLayerVisibility(string id)
    {
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Toggle Layer Visibility", doc =>
        {
            var n = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.FirstOrDefault(x => x.Id == id);
            if (n is not null) n.IsVisible = !n.IsVisible;
        });
    }

    public void ToggleLayerLock(string id)
    {
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Toggle Layer Lock", doc =>
        {
            var n = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.FirstOrDefault(x => x.Id == id);
            if (n is not null) n.IsLocked = !n.IsLocked;
        });
    }

    public void CommitInlineText(string nodeId, string newText)
    {
        var pageId = CurrentPage.Id;
        _session.ExecuteMutation("Edit Text", doc =>
        {
            var n = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.FirstOrDefault(x => x.Id == nodeId);
            if (n is null) return;
            if (n.IsFrame) n.Name = string.IsNullOrWhiteSpace(newText) ? n.Name : newText.Trim();
            else n.Text = newText;
        });
    }

    public void ExecuteCanvasMutation(string desc, Action<DesignDocumentModel> mutate)
        => _session.ExecuteMutation(desc, mutate);

    [RelayCommand] public void ZoomIn() => CanvasControl?.SetZoomCentered((CanvasControl?.Zoom ?? 1.0) * 1.2);
    [RelayCommand] public void ZoomOut() => CanvasControl?.SetZoomCentered((CanvasControl?.Zoom ?? 1.0) / 1.2);
    [RelayCommand] public void ZoomFit() => CanvasControl?.ZoomToFit();
    [RelayCommand] public void ZoomSelection() => CanvasControl?.ZoomToSelection();
    [RelayCommand] public void Undo() => _session.Undo();
    [RelayCommand] public void Redo() => _session.Redo();

    [RelayCommand] public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.FilePath))
        {
            var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".fdesign");
            if (string.IsNullOrWhiteSpace(dest)) return;
            await _session.SaveAsAsync(dest);
        }
        else
        {
            await _session.SaveAsync();
        }
        StatusText = $"Saved {_session.Title}";
    }

    [RelayCommand] public async Task ExportSvgAsync() => await ExportSvgInternalAsync(false);
    [RelayCommand] public async Task ExportTransparentSvgAsync() => await ExportSvgInternalAsync(true);

    private async Task ExportSvgInternalAsync(bool transparent)
    {
        var suggested = Path.ChangeExtension(_session.Title, ".svg");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".svg");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await File.WriteAllTextAsync(dest, DesignSerializer.ExportSvg(CurrentPage, transparent));
        StatusText = $"Exported {(transparent ? "transparent " : "")}SVG: {Path.GetFileName(dest)}";
    }

    [RelayCommand] public async Task ExportPngScaleAsync(string? scaleText)
    {
        var scale = double.TryParse(scaleText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 2.0;
        var suggested = Path.ChangeExtension(_session.Title, ".png");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".png");
        if (string.IsNullOrWhiteSpace(dest)) return;
        var bytes = DesignSerializer.RenderPageToPng(CurrentPage, scale: scale);
        await File.WriteAllBytesAsync(dest, bytes);
        StatusText = $"Exported {scale:0.#}× PNG: {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand] public async Task ExportTransparentPngAsync()
    {
        var suggested = Path.ChangeExtension(_session.Title, ".png");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".png");
        if (string.IsNullOrWhiteSpace(dest)) return;
        var bytes = DesignSerializer.RenderPageToPng(CurrentPage, scale: 2.0, transparentBackground: true);
        await File.WriteAllBytesAsync(dest, bytes);
        StatusText = $"Exported Transparent 2× PNG: {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand] public async Task ExportSelectionPngAsync()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0)
        {
            StatusText = "Select one or more layers first to export selection";
            return;
        }
        var suggested = Path.ChangeExtension(_session.Title + "_selection", ".png");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".png");
        if (string.IsNullOrWhiteSpace(dest)) return;
        var bytes = DesignSerializer.RenderNodesToPng(CurrentPage, CanvasControl.SelectedIds, scale: 2.0, transparentBackground: true);
        await File.WriteAllBytesAsync(dest, bytes);
        StatusText = $"Exported Selection PNG: {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    [RelayCommand] public async Task ExportPngAsync() => await ExportPngScaleAsync("2");

    [RelayCommand] public async Task ExportPdfAsync()
    {
        var suggested = Path.ChangeExtension(_session.Title, ".pdf");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        DesignSerializer.ExportPdf(_session.Model, dest);
        StatusText = $"Exported PDF: {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

    public void SyncZoomLabel()
    {
        if (CanvasControl is not null)
            ZoomText = $"{Math.Round(CanvasControl.Zoom * 100)}%";
    }

    private void UpdateDevCode()
    {
        var sel = GetPrimarySelected();
        if (sel is null)
        {
            DevCssCode = "/* Select any layer to inspect production CSS, Tailwind, or SVG */";
            return;
        }
        DevCssCode = DevCodeMode switch
        {
            "Tailwind" => DesignCssGenerator.GenerateTailwind(sel),
            "SVG" => DesignCssGenerator.GenerateSvgSnippet(sel),
            _ => DesignCssGenerator.GenerateCss(sel)
        };
    }

    public void RefreshLayersAndInspector()
    {
        var selIds = CanvasControl?.SelectedIds ?? new HashSet<string>(StringComparer.Ordinal);
        Layers.Clear();
        foreach (var node in CurrentPage.Nodes.AsEnumerable().Reverse())
            Layers.Add(new LayerRowViewModel(node, selIds.Contains(node.Id)));

        MasterComponents.Clear();
        foreach (var master in _session.Model.Pages.SelectMany(p => p.Nodes).Where(n => n.IsComponentMaster))
            MasterComponents.Add(new ComponentEntry(master.Id, master.Name));
        HasMasterComponents = MasterComponents.Count > 0;

        Comments.Clear();
        var cIdx = 1;
        foreach (var c in CurrentPage.Comments)
            Comments.Add(new CommentRowViewModel(c.Id, cIdx++, c.Author, c.Text, c.IsResolved, c.X, c.Y));

        var sel = GetPrimarySelected();
        HasSelection = sel is not null;
        IsMultiSelected = selIds.Count > 1;
        IsFrameSelected = sel?.IsFrame == true;
        IsConnectorSelected = sel?.IsConnector == true;
        IsComponentMasterSelected = sel?.IsComponentMaster == true;

        _syncingInspector = true;
        try
        {
            if (sel is not null)
            {
                SelName = sel.Name;
                SelText = sel.Text;
                SelX = Math.Round(sel.X, 1);
                SelY = Math.Round(sel.Y, 1);
                SelWidth = Math.Round(sel.Width, 1);
                SelHeight = Math.Round(sel.Height, 1);
                SelRotation = Math.Round(sel.Rotation, 1);
                SelCornerRadius = sel.CornerRadius;
                SelOpacity = Math.Round(sel.Opacity * 100);
                SelFillHex = sel.FillHex;
                SelGradientEndHex = sel.GradientEndHex ?? string.Empty;
                SelGradientAngle = sel.GradientAngle;
                SelGradientKind = sel.GradientKind.ToString();
                SelStrokeHex = sel.StrokeHex;
                SelStrokeWidth = sel.StrokeWidth;
                SelStrokeDash = sel.StrokeDash;
                SelHasShadow = sel.HasShadow;
                SelShadowColorHex = sel.ShadowColorHex;
                SelShadowBlur = sel.ShadowBlur;
                SelShadowOffsetX = sel.ShadowOffsetX;
                SelShadowOffsetY = sel.ShadowOffsetY;
                SelClipContent = sel.ClipContent;
                SelFontFamily = sel.FontFamily;
                SelFontSize = sel.FontSize;
                SelBold = sel.Bold;
                SelItalic = sel.Italic;
                SelTextColorHex = sel.TextColorHex;
                SelTextAlign = sel.TextAlign;
                SelAutoLayout = sel.AutoLayout.ToString();
                SelLayoutAlign = sel.LayoutAlign;
                SelLayoutGap = sel.LayoutGap;
                SelLayoutPadding = sel.LayoutPadding;
                SelRouting = sel.Routing.ToString();
                SelStartArrow = sel.StartArrow.ToString();
                SelEndArrow = sel.EndArrow.ToString();
            }
            UpdateDevCode();
        }
        finally
        {
            _syncingInspector = false;
        }
    }

    private DesignNode? GetPrimarySelected()
    {
        if (CanvasControl is null || CanvasControl.SelectedIds.Count == 0) return null;
        var id = CanvasControl.SelectedIds.First();
        return CurrentPage.Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));
    }

    private void RefreshAll()
    {
        IsDirty = _session.IsDirty;
        CanUndo = _session.CommandHistory.CanUndo;
        CanRedo = _session.CommandHistory.CanRedo;

        PageNames.Clear();
        foreach (var p in _session.Model.Pages) PageNames.Add(p.Name);
        ColorTokens.Clear();
        foreach (var tok in _session.Model.ColorTokens) ColorTokens.Add(tok);
        if (ActivePageIndex >= _session.Model.Pages.Count)
            ActivePageIndex = Math.Max(0, _session.Model.Pages.Count - 1);
        CanDeletePage = _session.Model.Pages.Count > 1;
        PageRenameText = CurrentPage.Name;
        PageBgHex = CurrentPage.BackgroundHex;

        if (CanvasControl is not null)
        {
            CanvasControl.Page = CurrentPage;
            CanvasControl.InvalidateVisual();
        }
        RefreshLayersAndInspector();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => RefreshAll();

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("design.mermaid", "Import Mermaid Diagram to Canvas", "Design", null, _ => { OpenMermaidModal(); return Task.CompletedTask; }),
        new("design.mermaidExport", "Export Canvas Diagram to Mermaid Code", "Design", null, _ => { ExportMermaidFromCanvas(); return Task.CompletedTask; }),
        new("design.arrangeLR", "Auto-Arrange Diagram (Left → Right)", "Design", null, _ => { AutoArrangeLeftRight(); return Task.CompletedTask; }),
        new("design.arrangeTD", "Auto-Arrange Diagram (Top → Down)", "Design", null, _ => { AutoArrangeTopDown(); return Task.CompletedTask; }),
        new("design.exportSvg", "Export Design as SVG...", "Design", null, _ => ExportSvgAsync()),
        new("design.exportPng", "Export Design as 2× PNG...", "Design", null, _ => ExportPngAsync()),
        new("design.exportPdf", "Export Design Artboards to PDF...", "Design", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _opacityCommitTimer?.Stop();
        _session.StateChanged -= OnSessionStateChanged;
    }
}
