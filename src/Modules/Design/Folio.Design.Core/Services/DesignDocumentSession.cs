using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Design.Core.IO;
using Folio.Design.Core.Models;

namespace Folio.Design.Core.Services;

public static class SampleDesignFactory
{
    public static DesignDocumentModel CreateSampleWorkspace()
    {
        var model = new DesignDocumentModel { Title = "System Architecture & UI Kit" };
        model.Pages.Clear();

        // Page 1: Architecture Diagram + Figma UI Card
        var arch = new DesignPage { Name = "System Architecture", BackgroundHex = "#0D1117" };

        var frame = new DesignNode
        {
            Id = "frm_cloud",
            Name = "Production Cluster (Auto-Layout)",
            Kind = DesignNodeKind.Frame,
            X = 60, Y = 56, Width = 860, Height = 520,
            FillHex = "#131924", StrokeHex = "#2A3447", StrokeWidth = 1.5, CornerRadius = 14
        };
        arch.Nodes.Add(frame);

        var client = new DesignNode
        {
            Id = "n_client", Name = "Desktop Client", Kind = DesignNodeKind.Pill,
            X = 96, Y = 236, Width = 156, Height = 58,
            FillHex = "#134E4A", GradientEndHex = "#0F766E", StrokeHex = "#2DD4BF", StrokeWidth = 1.75,
            Text = "Folio Desktop\n(.NET 10)", Bold = true, FontSize = 13, HasShadow = true
        };
        var gw = new DesignNode
        {
            Id = "n_gw", Name = "API Gateway", Kind = DesignNodeKind.Rectangle,
            X = 310, Y = 230, Width = 154, Height = 70,
            FillHex = "#1E293B", GradientEndHex = "#1E3A5F", StrokeHex = "#4F8CFF", StrokeWidth = 1.75, CornerRadius = 10,
            Text = "API Gateway\nTLS · Rate Limit", Bold = true, FontSize = 13, HasShadow = true
        };
        var auth = new DesignNode
        {
            Id = "n_auth", Name = "Auth Decision", Kind = DesignNodeKind.Diamond,
            X = 526, Y = 216, Width = 146, Height = 98,
            FillHex = "#422006", StrokeHex = "#FBBF24", StrokeWidth = 1.75,
            Text = "Valid JWT?", Bold = true, FontSize = 12.5, HasShadow = true
        };
        var worker = new DesignNode
        {
            Id = "n_worker", Name = "Render Engine", Kind = DesignNodeKind.Rectangle,
            X = 730, Y = 124, Width = 156, Height = 70,
            FillHex = "#2E1065", GradientEndHex = "#4C1D95", StrokeHex = "#A78BFA", StrokeWidth = 1.75, CornerRadius = 10,
            Text = "Render Worker\nSkia + PDFium", Bold = true, FontSize = 13, HasShadow = true
        };
        var db = new DesignNode
        {
            Id = "n_db", Name = "Primary DB", Kind = DesignNodeKind.Cylinder,
            X = 736, Y = 316, Width = 144, Height = 82,
            FillHex = "#172554", StrokeHex = "#60A5FA", StrokeWidth = 1.75,
            Text = "Postgres 17\nPrimary", Bold = true, FontSize = 12.5, HasShadow = true
        };
        var note = new DesignNode
        {
            Id = "n_note", Name = "Architecture Note", Kind = DesignNodeKind.StickyNote,
            X = 100, Y = 410, Width = 230, Height = 124,
            FillHex = "#FEF08A", StrokeHex = "#EAB308", StrokeWidth = 1.2, CornerRadius = 4,
            Text = "Smart Connectors stay attached\nwhen you drag any shape!\n\nTry Mermaid → Diagram or\nFlex Auto-Layout on Frames.",
            TextColorHex = "#1E293B", FontSize = 12, TextAlign = "Left", HasShadow = true
        };

        arch.Nodes.AddRange([client, gw, auth, worker, db, note]);
        arch.Nodes.Add(new DesignNode
        {
            Name = "Client → Gateway", Kind = DesignNodeKind.Connector,
            SourceNodeId = client.Id, TargetNodeId = gw.Id, Text = "HTTPS",
            StrokeHex = "#2DD4BF", StrokeWidth = 2, Routing = ConnectorRouting.Orthogonal, FontSize = 11
        });
        arch.Nodes.Add(new DesignNode
        {
            Name = "Gateway → Auth", Kind = DesignNodeKind.Connector,
            SourceNodeId = gw.Id, TargetNodeId = auth.Id, Text = "Verify",
            StrokeHex = "#4F8CFF", StrokeWidth = 2, Routing = ConnectorRouting.Orthogonal, FontSize = 11
        });
        arch.Nodes.Add(new DesignNode
        {
            Name = "Auth → Worker", Kind = DesignNodeKind.Connector,
            SourceNodeId = auth.Id, SourceSide = AnchorSide.Top, TargetNodeId = worker.Id, TargetSide = AnchorSide.Left, Text = "Yes",
            StrokeHex = "#34D399", StrokeWidth = 2, Routing = ConnectorRouting.Orthogonal, FontSize = 11
        });
        arch.Nodes.Add(new DesignNode
        {
            Name = "Auth → DB", Kind = DesignNodeKind.Connector,
            SourceNodeId = auth.Id, SourceSide = AnchorSide.Bottom, TargetNodeId = db.Id, TargetSide = AnchorSide.Left, Text = "Audit Log",
            StrokeHex = "#60A5FA", StrokeWidth = 1.75, StrokeDash = "Dashed", Routing = ConnectorRouting.Curved, FontSize = 11
        });
        model.Pages.Add(arch);

        // Page 2: Figma Mobile UI Frame
        var ui = new DesignPage { Name = "Mobile UI Kit", BackgroundHex = "#0D1117" };
        var phone = new DesignNode
        {
            Id = "frm_phone", Name = "iPhone 16 — Dashboard", Kind = DesignNodeKind.Frame,
            X = 120, Y = 56, Width = 360, Height = 640,
            FillHex = "#111827", StrokeHex = "#334155", StrokeWidth = 1.5, CornerRadius = 28,
            AutoLayout = AutoLayoutDirection.Vertical, LayoutPadding = 20, LayoutGap = 14
        };
        ui.Nodes.Add(phone);
        ui.Nodes.Add(new DesignNode
        {
            ParentId = phone.Id, Name = "Hero Card", Kind = DesignNodeKind.Rectangle,
            X = 140, Y = 76, Width = 320, Height = 140,
            FillHex = "#2563EB", GradientEndHex = "#7C3AED", StrokeWidth = 0, CornerRadius = 16,
            Text = "Folio Design v8.0\nFigma + draw.io Offline", Bold = true, FontSize = 18, HasShadow = true
        });
        ui.Nodes.Add(new DesignNode
        {
            ParentId = phone.Id, Name = "KPI Card", Kind = DesignNodeKind.Rectangle,
            X = 140, Y = 230, Width = 320, Height = 96,
            FillHex = "#1E293B", StrokeHex = "#334155", StrokeWidth = 1, CornerRadius = 12,
            Text = "Active Design Tokens: 10\nExport: SVG · PNG 2x · PDF", FontSize = 13
        });
        ui.Nodes.Add(new DesignNode
        {
            ParentId = phone.Id, Name = "Primary CTA", Kind = DesignNodeKind.Pill,
            X = 140, Y = 340, Width = 320, Height = 48,
            FillHex = "#2DD4BF", StrokeWidth = 0,
            Text = "Export Production SVG", TextColorHex = "#0F172A", Bold = true, FontSize = 14
        });
        model.Pages.Add(ui);

        return model;
    }
}

public sealed class DesignDocumentSession : IDocumentSession
{
    private string? _filePath;
    private int _mutationVersion;
    private int _cleanMutationVersion;

    public DesignDocumentSession(DesignDocumentModel model, string? filePath = null, string defaultTitle = "Untitled.fdesign")
    {
        Model = model;
        _filePath = filePath;
        DefaultTitle = defaultTitle;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    public DesignDocumentModel Model { get; private set; }
    public string DefaultTitle { get; }
    public string SessionId { get; }
    public string ModuleId => DesignDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : DefaultTitle;
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }

    public event EventHandler? StateChanged;

    public void ExecuteMutation(string description, Action<DesignDocumentModel> mutate)
    {
        var before = Model.Clone();
        mutate(Model);
        var after = Model.Clone();
        CommandHistory.Execute(new DesignSnapshotCommand(this, description, before, after));
    }

    internal void ApplySnapshot(DesignDocumentModel snapshot, int versionDelta)
    {
        Model = snapshot.Clone();
        _mutationVersion += versionDelta;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo() => CommandHistory.Undo();
    public bool Redo() => CommandHistory.Redo();

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path assigned; use SaveAsAsync.");

        await DesignSerializer.SaveAsync(Model, _filePath, cancellationToken);
        _cleanMutationVersion = _mutationVersion;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        await DesignSerializer.SaveAsync(Model, destinationPath, cancellationToken);
        _filePath = Path.GetFullPath(destinationPath);
        _cleanMutationVersion = _mutationVersion;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        await DesignSerializer.SaveAsync(Model, snapshotPath, cancellationToken);
        return true;
    }

    public Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_design_print_{Guid.NewGuid():N}.pdf");
        DesignSerializer.ExportPdf(Model, tempPdf);
        return Task.FromResult<PrintableDocument?>(new PrintableDocument(tempPdf, DeleteAfterPrint: true));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class DesignSnapshotCommand(
        DesignDocumentSession session,
        string description,
        DesignDocumentModel before,
        DesignDocumentModel after) : IUndoableCommand
    {
        private bool _initialized;
        public string Description => description;

        public void Execute()
        {
            if (!_initialized)
            {
                _initialized = true;
                session._mutationVersion++;
                session.StateChanged?.Invoke(session, EventArgs.Empty);
                return;
            }
            session.ApplySnapshot(after, +1);
        }

        public void Undo() => session.ApplySnapshot(before, -1);
    }
}

public sealed class DesignDocumentModule : IDocumentModule
{
    public const string Id = "folio.design";

    public string ModuleId => Id;
    public string DisplayName => "Design";
    public string Description => "Figma + draw.io infinite-canvas vector design & diagramming studio (.fdesign, .svg)";
    public IReadOnlyList<string> SupportedExtensions { get; } = [".fdesign", ".svg"];

    public async Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var model = await DesignSerializer.LoadAsync(filePath, cancellationToken);
        return new DesignDocumentSession(model, Path.GetFullPath(filePath));
    }

    public static DesignDocumentSession CreateNew(bool withSample = false)
        => withSample
            ? new DesignDocumentSession(SampleDesignFactory.CreateSampleWorkspace(), null, "Architecture & UI Kit.fdesign")
            : new DesignDocumentSession(new DesignDocumentModel(), null, "Untitled.fdesign");
}
