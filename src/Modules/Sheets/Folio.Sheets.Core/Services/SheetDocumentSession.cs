using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Sheets.Core.Commands;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Services;

public static class SampleBudgetFactory
{
    public static SheetModel Create()
    {
        var model = new SheetModel { Name = "Q1 Budget" };
        var entries = new (string Ref, string Val)[]
        {
            ("A1", "Category"), ("B1", "Planned"), ("C1", "Actual"), ("D1", "Variance"), ("E1", "Status"),
            ("A2", "Cloud Hosting"), ("B2", "1200"), ("C2", "1080"), ("D2", "=B2-C2"), ("E2", "=IF(D2>=0,\"Under\",\"Over\")"),
            ("A3", "Developer Tools"), ("B3", "450"), ("C3", "520"), ("D3", "=B3-C3"), ("E3", "=IF(D3>=0,\"Under\",\"Over\")"),
            ("A4", "Design & Assets"), ("B4", "300"), ("C4", "240"), ("D4", "=B4-C4"), ("E4", "=IF(D4>=0,\"Under\",\"Over\")"),
            ("A5", "CI / CD Runners"), ("B5", "280"), ("C5", "265"), ("D5", "=B5-C5"), ("E5", "=IF(D5>=0,\"Under\",\"Over\")"),
            ("A6", "Domains & TLS"), ("B6", "90"), ("C6", "90"), ("D6", "=B6-C6"), ("E6", "=IF(D6>=0,\"Under\",\"Over\")"),
            ("A8", "Total"), ("B8", "=SUM(B2:B6)"), ("C8", "=SUM(C2:C6)"), ("D8", "=SUM(D2:D6)"), ("E8", "=IF(D8>=0,\"On Track\",\"Review\")"),
            ("A9", "Average"), ("B9", "=ROUND(AVERAGE(B2:B6),2)"), ("C9", "=ROUND(AVERAGE(C2:C6),2)"), ("D9", "=ROUND(AVERAGE(D2:D6),2)"),
            ("A10", "Highest"), ("B10", "=MAX(B2:B6)"), ("C10", "=MAX(C2:C6)"),
            ("A11", "Lowest"), ("B11", "=MIN(B2:B6)"), ("C11", "=MIN(C2:C6)"),
            ("A13", "Tip: Edit any cell above or try =A13 to see cycle detection (#CYCLE!).")
        };

        var pairs = entries.Select(e =>
        {
            if (!CellAddress.TryParse(e.Ref, out var addr))
                throw new FormatException($"Invalid sample cell '{e.Ref}'.");
            return new KeyValuePair<CellAddress, string>(addr, e.Val);
        });
        model.LoadBulk(pairs);
        return model;
    }
}

public sealed class SheetDocumentSession : IDocumentSession
{
    private string? _filePath;
    private int _mutationVersion;
    private int _cleanMutationVersion;

    public SheetDocumentSession(SheetModel model, string? filePath = null)
    {
        Model = model;
        _filePath = filePath;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    public SheetModel Model { get; }
    public string SessionId { get; }
    public string ModuleId => SheetDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : $"{Model.Name}.fsheet";
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public ICommandHistory CommandHistory { get; }

    public event EventHandler? StateChanged;
    public event EventHandler? CellsChanged;

    public void SetCell(CellAddress address, string rawInput)
    {
        if (string.Equals(Model.GetRaw(address), rawInput, StringComparison.Ordinal))
            return;

        if (_mutationVersion < _cleanMutationVersion)
            _cleanMutationVersion = int.MinValue;

        CommandHistory.Execute(new SetCellCommand(Model, address, rawInput));
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void LoadSampleBudget()
    {
        var sample = SampleBudgetFactory.Create();
        Model.Name = sample.Name;
        Model.LoadBulk(sample.GetAllRawCells());
        CommandHistory.Clear();
        _mutationVersion = 1;
        _cleanMutationVersion = 0;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (!CommandHistory.Undo()) return false;
        _mutationVersion--;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CommandHistory.Redo()) return false;
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path set. Use Save As first.");
        return SaveAsAsync(_filePath, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            SheetSerializer.Save(Model, fullDest);
            _filePath = fullDest;
            Model.Name = Path.GetFileNameWithoutExtension(fullDest);
            _cleanMutationVersion = _mutationVersion;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    public Task ExportPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
        => Task.Run(() => SheetToPdfConverter.ExportModelToPdf(Model, destinationPath, cancellationToken), cancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class SheetDocumentModule : IDocumentModule
{
    public const string Id = "folio.sheets";

    private static readonly string[] Extensions = [".csv", ".fsheet"];

    public string ModuleId => Id;
    public string DisplayName => "Folio Sheets";
    public string Description => "From-scratch spreadsheet engine with formula AST, DAG dependency graph, and CSV/.fsheet support.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var model = SheetSerializer.Load(filePath);
            return new SheetDocumentSession(model, Path.GetFullPath(filePath));
        }, cancellationToken);
    }

    public static SheetDocumentSession CreateNew(bool withSampleBudget = false)
    {
        var model = withSampleBudget ? SampleBudgetFactory.Create() : new SheetModel { Name = "Untitled" };
        return new SheetDocumentSession(model);
    }
}
