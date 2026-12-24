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

public sealed partial class LayerRowViewModel : ObservableObject
{
    public LayerRowViewModel(DesignNode node, bool isSelected)
    {
        Id = node.Id;
        Name = node.Name;
        KindBadge = node.Kind switch
        {
            DesignNodeKind.Connector => "CONN",
            DesignNodeKind.Rectangle => "RECT",
            DesignNodeKind.StickyNote => "NOTE",
            DesignNodeKind.Cylinder => "DB",
            DesignNodeKind.Diamond => "DIAM",
            DesignNodeKind.Parallelogram => "I/O",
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
    private bool _syncingInspector;

    public static IReadOnlyList<string> RoutingOptions { get; } = ["Orthogonal", "Curved", "Straight"];
    public static IReadOnlyList<string> DashOptions { get; } = ["Solid", "Dashed", "Dotted"];
    public static IReadOnlyList<string> ArrowOptions { get; } = ["FilledArrow", "OpenArrow", "Circle", "None"];
    public static IReadOnlyList<string> AutoLayoutOptions { get; } = ["None", "Horizontal", "Vertical"];
    public static IReadOnlyList<string> AlignOptions { get; } = ["Start", "Center", "End"];
    public static IReadOnlyList<string> TextAlignOptions { get; } = ["Left", "Center", "Right"];
    public static IReadOnlyList<string> FillSwatches { get; } =
    [
        "#1E293B", "#134E4A", "#172554", "#2E1065", "#422006", "#3F1D2B",
        "#4F8CFF", "#2DD4BF", "#A78BFA", "#F472B6", "#FEF08A", "#FFFFFF"
    ];

    public static IReadOnlyList<StencilItem> Stencils { get; } =
    [
        // Frames (Figma)
        new("Frames", "Desktop 1440×900", DesignNodeKind.Frame, 720, 450, "#131924", "#334155", ""),
        new("Frames", "Mobile 393×852", DesignNodeKind.Frame, 360, 640, "#111827", "#334155", ""),
        new("Frames", "UI Card Frame", DesignNodeKind.Frame, 340, 240, "#181E29", "#334155", ""),
        // Flowchart (draw.io)
        new("Flowchart", "Process Step", DesignNodeKind.Rectangle, 170, 68, "#1E293B", "#4F8CFF", "Process"),
        new("Flowchart", "Decision", DesignNodeKind.Diamond, 150, 96, "#422006", "#FBBF24", "Condition?"),
        new("Flowchart", "Start / End", DesignNodeKind.Pill, 156, 52, "#134E4A", "#2DD4BF", "Start"),
        new("Flowchart", "Input / Output", DesignNodeKind.Parallelogram, 172, 66, "#1E1B4B", "#818CF8", "Data I/O"),
        // Cloud / Architecture
        new("Architecture", "Database", DesignNodeKind.Cylinder, 140, 82, "#172554", "#60A5FA", "Postgres DB"),
        new("Architecture", "Microservice", DesignNodeKind.Rectangle, 176, 72, "#2E1065", "#A78BFA", "API Service"),
        new("Architecture", "Cloud / Cluster", DesignNodeKind.Cloud, 190, 90, "#0F172A", "#38BDF8", "Cloud Region"),
        // UI Wireframe & Sticky
        new("Wireframe", "Primary Button", DesignNodeKind.Pill, 160, 44, "#4F8CFF", "transparent", "Get Started"),
        new("Wireframe", "Sticky Note", DesignNodeKind.StickyNote, 200, 120, "#FEF08A", "#EAB308", "Design note...")
    ];

    [ObservableProperty] private int _activePageIndex;
    [ObservableProperty] private DesignTool _activeTool = DesignTool.Select;
    [ObservableProperty] private bool _isLayersTab = true;
    [ObservableProperty] private bool _isShapesTab;
    [ObservableProperty] private bool _isDesignInspectorTab = true;
    [ObservableProperty] private bool _isCssInspectTab;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _snapToGrid = true;
    [ObservableProperty] private string _zoomText = "100%";
    [ObservableProperty] private string _statusText = "Drag shapes, wire anchor ports, or press Ctrl+Scroll to zoom";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private bool _isFrameSelected;
    [ObservableProperty] private bool _isConnectorSelected;
    [ObservableProperty] private bool _isMultiSelected;
    [ObservableProperty] private bool _isMermaidModalOpen;
    [ObservableProperty] private string _mermaidInput =
        "flowchart LR\n  A([User]) -->|HTTPS| B[API Gateway]\n  B --> C{Authenticated?}\n  C -->|Yes| D[App Service]\n  C -->|No| E([401 Unauthorized])\n  D --> F[(Postgres DB)]";

    // Inspector fields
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
    [ObservableProperty] private string _selStrokeHex = "#4F8CFF";
    [ObservableProperty] private double _selStrokeWidth = 1.5;
    [ObservableProperty] private string _selStrokeDash = "Solid";
    [ObservableProperty] private bool _selHasShadow;
    [ObservableProperty] private double _selFontSize = 14;
    [ObservableProperty] private bool _selBold;
    [ObservableProperty] private string _selTextAlign = "Center";
    [ObservableProperty] private string _selAutoLayout = "None";
    [ObservableProperty] private double _selLayoutGap = 12;
    [ObservableProperty] private double _selLayoutPadding = 16;
    [ObservableProperty] private string _selRouting = "Orthogonal";
    [ObservableProperty] private string _selEndArrow = "FilledArrow";
    [ObservableProperty] private string _devCssCode = "/* Select a layer to inspect CSS */";

    public DesignViewModel(
        DesignDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _session.StateChanged += OnSessionStateChanged;
        RefreshAll();
    }

    public DesignCanvasControl? CanvasControl { get; set; }
    public ObservableCollection<string> PageNames { get; } = [];
    public ObservableCollection<LayerRowViewModel> Layers { get; } = [];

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
    public bool IsToolPencil => ActiveTool == DesignTool.Pencil;
    public bool IsToolSticky => ActiveTool == DesignTool.Sticky;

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
        OnPropertyChanged(nameof(IsToolPencil));
        OnPropertyChanged(nameof(IsToolSticky));
    }

    partial void OnShowGridChanged(bool value)
    {
        if (CanvasControl is not null) { CanvasControl.ShowGrid = value; CanvasControl.InvalidateVisual(); }
    }

    partial void OnSnapToGridChanged(bool value)
    {
        if (CanvasControl is not null) CanvasControl.SnapToGrid = value;
    }

    partial void OnActivePageIndexChanged(int value)
    {
        if (CanvasControl is not null)
        {
            CanvasControl.SelectedIds.Clear();
            CanvasControl.Page = CurrentPage;
            CanvasControl.InvalidateVisual();
        }
        RefreshLayersAndInspector();
    }

    [RelayCommand] public void SetTool(string toolName)
    {
        if (Enum.TryParse<DesignTool>(toolName, true, out var tool))
            ActiveTool = tool;
    }

    [RelayCommand] public void SelectLeftTab(string tab)
    {
        IsLayersTab = string.Equals(tab, "Layers", StringComparison.OrdinalIgnoreCase);
        IsShapesTab = !IsLayersTab;
    }

    [RelayCommand] public void SelectInspectorTab(string tab)
    {
        IsDesignInspectorTab = string.Equals(tab, "Design", StringComparison.OrdinalIgnoreCase);
        IsCssInspectTab = !IsDesignInspectorTab;
    }

    [RelayCommand] public void AddPage()
    {
        _session.ExecuteMutation("Add Page", doc =>
        {
            doc.Pages.Add(new DesignPage { Name = $"Page {doc.Pages.Count + 1}" });
        });
        ActivePageIndex = _session.Model.Pages.Count - 1;
        RefreshAll();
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
            TextColorHex = item.Kind == DesignNodeKind.StickyNote ? "#1E293B" : "#F8FAFC",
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
        var selId = CanvasControl.SelectedIds.First();
        var pageId = CurrentPage.Id;

        _session.ExecuteMutation("Edit Properties", doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.Id == pageId);
            var n = page?.Nodes.FirstOrDefault(x => x.Id == selId);
            if (page is null || n is null) return;
            n.Name = string.IsNullOrWhiteSpace(SelName) ? n.Name : SelName.Trim();
            n.Text = SelText ?? string.Empty;
            n.X = SelX;
            n.Y = SelY;
            n.Width = Math.Max(16, SelWidth);
            n.Height = Math.Max(16, SelHeight);
            n.Rotation = SelRotation;
            n.CornerRadius = Math.Clamp(SelCornerRadius, 0, 200);
            n.Opacity = Math.Clamp(SelOpacity / 100.0, 0.05, 1.0);
            n.FillHex = SelFillHex;
            n.GradientEndHex = string.IsNullOrWhiteSpace(SelGradientEndHex) ? null : SelGradientEndHex.Trim();
            n.StrokeHex = SelStrokeHex;
            n.StrokeWidth = Math.Clamp(SelStrokeWidth, 0, 20);
            n.StrokeDash = SelStrokeDash;
            n.HasShadow = SelHasShadow;
            n.FontSize = Math.Clamp(SelFontSize, 8, 96);
            n.Bold = SelBold;
            n.TextAlign = SelTextAlign;
            if (Enum.TryParse<AutoLayoutDirection>(SelAutoLayout, out var dir)) n.AutoLayout = dir;
            n.LayoutGap = Math.Clamp(SelLayoutGap, 0, 120);
            n.LayoutPadding = Math.Clamp(SelLayoutPadding, 0, 120);
            if (Enum.TryParse<ConnectorRouting>(SelRouting, out var r)) n.Routing = r;
            if (Enum.TryParse<ArrowHeadStyle>(SelEndArrow, out var a)) n.EndArrow = a;

            if (n.IsFrame && n.AutoLayout != AutoLayoutDirection.None)
                DesignLayoutEngine.ApplyAutoLayout(page, n);
        });
        RefreshLayersAndInspector();
    }

    [RelayCommand] public void ApplyFillSwatch(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        SelFillHex = hex;
        ApplyInspectorChanges();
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

    [RelayCommand] public void ImportMermaidDiagram()
    {
        var parsed = MermaidDiagramImporter.ParseToPage(MermaidInput, "Mermaid Diagram");
        if (parsed.Nodes.Count == 0)
        {
            StatusText = "No Mermaid nodes found (try: flowchart LR / A[Start] --> B[End])";
            return;
        }
        _session.ExecuteMutation("Import Mermaid Diagram", doc =>
        {
            doc.Pages.Add(parsed);
        });
        ActivePageIndex = _session.Model.Pages.Count - 1;
        IsMermaidModalOpen = false;
        RefreshAll();
        CanvasControl?.ZoomToFit();
        StatusText = $"Imported {parsed.Nodes.Count} nodes & smart connectors from Mermaid";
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
            var nodes = p?.Nodes.Where(x => ids.Contains(x.Id) && !x.IsConnector).ToList();
            if (nodes is null || nodes.Count < 2) return;
            switch (mode)
            {
                case "Left": { var min = nodes.Min(n => n.X); foreach (var n in nodes) n.X = min; break; }
                case "Center": { var cx = (nodes.Min(n => n.X) + nodes.Max(n => n.X + n.Width)) / 2; foreach (var n in nodes) n.X = Math.Round(cx - n.Width / 2); break; }
                case "Right": { var max = nodes.Max(n => n.X + n.Width); foreach (var n in nodes) n.X = max - n.Width; break; }
                case "Top": { var min = nodes.Min(n => n.Y); foreach (var n in nodes) n.Y = min; break; }
                case "Middle": { var cy = (nodes.Min(n => n.Y) + nodes.Max(n => n.Y + n.Height)) / 2; foreach (var n in nodes) n.Y = Math.Round(cy - n.Height / 2); break; }
                case "DistributeH":
                {
                    var ordered = nodes.OrderBy(n => n.X).ToList();
                    var span = ordered[^1].X - ordered[0].X;
                    for (var i = 1; i < ordered.Count - 1; i++)
                        ordered[i].X = Math.Round(ordered[0].X + span * i / (ordered.Count - 1));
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
            var clones = p.Nodes.Where(n => ids.Contains(n.Id)).Select(n =>
            {
                var c = n.Clone();
                c.Id = Guid.NewGuid().ToString("N")[..10];
                c.Name += " Copy";
                c.X += 24;
                c.Y += 24;
                newIds.Add(c.Id);
                return c;
            }).ToList();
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
        _session.ExecuteMutation("Delete Layers", doc =>
        {
            var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
            p?.Nodes.RemoveAll(n => ids.Contains(n.Id) || (n.IsConnector && (ids.Contains(n.SourceNodeId ?? "") || ids.Contains(n.TargetNodeId ?? ""))));
        });
        CanvasControl.SelectedIds.Clear();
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
            if (n is not null) n.Text = newText;
        });
    }

    public void ExecuteCanvasMutation(string desc, Action<DesignDocumentModel> mutate)
        => _session.ExecuteMutation(desc, mutate);

    [RelayCommand] public void ZoomIn() => CanvasControl?.SetZoomCentered((CanvasControl?.Zoom ?? 1.0) * 1.2);
    [RelayCommand] public void ZoomOut() => CanvasControl?.SetZoomCentered((CanvasControl?.Zoom ?? 1.0) / 1.2);
    [RelayCommand] public void ZoomFit() => CanvasControl?.ZoomToFit();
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

    [RelayCommand] public async Task ExportSvgAsync()
    {
        var suggested = Path.ChangeExtension(_session.Title, ".svg");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".svg");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await File.WriteAllTextAsync(dest, DesignSerializer.ExportSvg(CurrentPage));
        StatusText = $"Exported SVG: {Path.GetFileName(dest)}";
    }

    [RelayCommand] public async Task ExportPngAsync()
    {
        var suggested = Path.ChangeExtension(_session.Title, ".png");
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, ".png");
        if (string.IsNullOrWhiteSpace(dest)) return;
        var bytes = DesignSerializer.RenderPageToPng(CurrentPage, scale: 2.0);
        await File.WriteAllBytesAsync(dest, bytes);
        StatusText = $"Exported 2× Retina PNG: {Path.GetFileName(dest)}";
        if (_openFileInShell is not null) await _openFileInShell(dest);
    }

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

    public void RefreshLayersAndInspector()
    {
        var selIds = CanvasControl?.SelectedIds ?? new HashSet<string>(StringComparer.Ordinal);
        Layers.Clear();
        foreach (var node in CurrentPage.Nodes.AsEnumerable().Reverse())
            Layers.Add(new LayerRowViewModel(node, selIds.Contains(node.Id)));

        var sel = GetPrimarySelected();
        HasSelection = sel is not null;
        IsMultiSelected = selIds.Count > 1;
        IsFrameSelected = sel?.IsFrame == true;
        IsConnectorSelected = sel?.IsConnector == true;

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
                SelStrokeHex = sel.StrokeHex;
                SelStrokeWidth = sel.StrokeWidth;
                SelStrokeDash = sel.StrokeDash;
                SelHasShadow = sel.HasShadow;
                SelFontSize = sel.FontSize;
                SelBold = sel.Bold;
                SelTextAlign = sel.TextAlign;
                SelAutoLayout = sel.AutoLayout.ToString();
                SelLayoutGap = sel.LayoutGap;
                SelLayoutPadding = sel.LayoutPadding;
                SelRouting = sel.Routing.ToString();
                SelEndArrow = sel.EndArrow.ToString();
                DevCssCode = DesignCssGenerator.GenerateCss(sel);
            }
            else
            {
                DevCssCode = "/* Select any layer to inspect production CSS */";
            }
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
        if (ActivePageIndex >= _session.Model.Pages.Count)
            ActivePageIndex = Math.Max(0, _session.Model.Pages.Count - 1);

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
        new("design.arrangeLR", "Auto-Arrange Diagram (Left → Right)", "Design", null, _ => { AutoArrangeLeftRight(); return Task.CompletedTask; }),
        new("design.arrangeTD", "Auto-Arrange Diagram (Top → Down)", "Design", null, _ => { AutoArrangeTopDown(); return Task.CompletedTask; }),
        new("design.exportSvg", "Export Design as SVG...", "Design", null, _ => ExportSvgAsync()),
        new("design.exportPng", "Export Design as 2× PNG...", "Design", null, _ => ExportPngAsync()),
        new("design.exportPdf", "Export Design Artboards to PDF...", "Design", null, _ => ExportPdfAsync())
    ];

    public void Dispose() => _session.StateChanged -= OnSessionStateChanged;
}
