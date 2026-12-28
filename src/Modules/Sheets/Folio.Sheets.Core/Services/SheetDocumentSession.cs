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
    private readonly List<SheetModel> _sheets;
    private int _activeSheetIndex;
    private string? _filePath;
    private int _mutationVersion;
    private int _cleanMutationVersion;

    public SheetDocumentSession(SheetModel model, string? filePath = null)
        : this([model], filePath) { }

    public SheetDocumentSession(IReadOnlyList<SheetModel> sheets, string? filePath = null)
    {
        _sheets = sheets.Count > 0 ? sheets.ToList() : [new SheetModel { Name = "Sheet1" }];
        foreach (var s in _sheets)
            s.ExternalSheetLookup = ResolveExternalCell;
        foreach (var s in _sheets)
            s.RecalculateAll();
        _filePath = filePath;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    private CellValue ResolveExternalCell(string sheetName, CellAddress address)
    {
        var target = _sheets.FirstOrDefault(s => string.Equals(s.Name, sheetName, StringComparison.OrdinalIgnoreCase));
        return target is not null ? target.GetValue(address) : CellValue.FromError("#REF!");
    }

    public IReadOnlyList<SheetModel> Sheets => _sheets;
    public int ActiveSheetIndex => _activeSheetIndex;
    public SheetModel Model => _sheets[_activeSheetIndex];
    public string SessionId { get; }
    public string ModuleId => SheetDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : $"{Model.Name}.fsheet";
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public bool CanPrint => true;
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
        RecalculateSiblingSheets();
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCellsBatch(string description, IReadOnlyDictionary<CellAddress, string> updates)
    {
        if (updates.Count == 0) return;
        var model = Model;
        var before = updates.Keys.ToDictionary(a => a, model.GetRaw);
        var after = new Dictionary<CellAddress, string>(updates);
        ExecuteSheetCommand(description,
            () => { model.SetCellsBatch(after); RecalculateSiblingSheets(); },
            () => { model.SetCellsBatch(before); RecalculateSiblingSheets(); });
    }

    public void ClearRange(CellRange range)
    {
        var updates = new Dictionary<CellAddress, string>();
        foreach (var addr in range.Expand())
        {
            if (!string.IsNullOrEmpty(Model.GetRaw(addr)))
                updates[addr] = string.Empty;
        }
        if (updates.Count > 0)
            SetCellsBatch("Clear Cells", updates);
    }

    public int RemoveDuplicates(int keyColumn, bool hasHeader = true)
    {
        var removed = 0;
        ExecuteSnapshotCommand("Remove Duplicates", m => removed = SheetDataTools.RemoveDuplicates(m, keyColumn, hasHeader));
        return removed;
    }

    public void RenameActiveSheet(string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        var trimmed = newName.Trim();
        if (string.Equals(Model.Name, trimmed, StringComparison.Ordinal)) return;
        Model.Name = trimmed;
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void DuplicateActiveSheet()
    {
        var snap = Model.CreateSnapshot();
        var copy = new SheetModel { Name = $"{Model.Name} (Copy)", ExternalSheetLookup = ResolveExternalCell };
        copy.LoadBulk(snap.Cells, snap.Styles);
        copy.MergedRanges.AddRange(Model.MergedRanges);
        copy.DataValidations.AddRange(Model.DataValidations);
        copy.ConditionalFormats.AddRange(Model.ConditionalFormats);
        foreach (var (addr, note) in Model.GetAllNotes()) copy.SetNote(addr, note);
        foreach (var (name, refA1) in Model.NamedRanges) copy.SetNamedRange(name, refA1);
        copy.TabColorHex = Model.TabColorHex;
        foreach (var (addr, sp) in Model.Sparklines) copy.SetSparkline(addr, sp);
        foreach (var ch in Model.EmbeddedCharts)
            copy.EmbeddedCharts.Add(new EmbeddedSheetChart { Title = ch.Title, Kind = ch.Kind, SourceRangeA1 = ch.SourceRangeA1, X = ch.X, Y = ch.Y, Width = ch.Width, Height = ch.Height });
        _sheets.Insert(_activeSheetIndex + 1, copy);
        _activeSheetIndex++;
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MoveActiveSheet(int delta)
    {
        var target = _activeSheetIndex + delta;
        if (target < 0 || target >= _sheets.Count) return;
        var sheet = _sheets[_activeSheetIndex];
        _sheets.RemoveAt(_activeSheetIndex);
        _sheets.Insert(target, sheet);
        _activeSheetIndex = target;
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RecalculateSiblingSheets()
    {
        if (_sheets.Count <= 1) return;
        var active = Model;
        foreach (var s in _sheets)
        {
            if (!ReferenceEquals(s, active))
                s.RecalculateAll();
        }
    }

    public void SetActiveSheet(int index)
    {
        if (index < 0 || index >= _sheets.Count || index == _activeSheetIndex) return;
        _activeSheetIndex = index;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddSheet()
    {
        var nextNum = _sheets.Count + 1;
        while (_sheets.Any(s => string.Equals(s.Name, $"Sheet{nextNum}", StringComparison.OrdinalIgnoreCase)))
            nextNum++;
        var added = new SheetModel { Name = $"Sheet{nextNum}", ExternalSheetLookup = ResolveExternalCell };
        _sheets.Add(added);
        _activeSheetIndex = _sheets.Count - 1;
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddConditionalFormat(ConditionalFormatRule rule)
    {
        var model = Model;
        ExecuteSheetCommand("Add Conditional Format",
            () => model.ConditionalFormats.Add(rule),
            () => model.ConditionalFormats.Remove(rule));
    }

    public void ClearConditionalFormats()
    {
        if (Model.ConditionalFormats.Count == 0) return;
        var model = Model;
        var prev = model.ConditionalFormats.ToList();
        ExecuteSheetCommand("Clear Conditional Formats",
            () => model.ConditionalFormats.Clear(),
            () => { model.ConditionalFormats.Clear(); model.ConditionalFormats.AddRange(prev); });
    }

    public bool DeleteActiveSheet()
    {
        if (_sheets.Count <= 1) return false;
        _sheets.RemoveAt(_activeSheetIndex);
        _activeSheetIndex = Math.Min(_activeSheetIndex, _sheets.Count - 1);
        CommandHistory.Clear();
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void UpdateStyle(IEnumerable<CellAddress> addresses, Func<CellStyle, CellStyle> transform)
    {
        var model = Model;
        var list = addresses.Distinct().ToList();
        var before = list.ToDictionary(a => a, model.GetStyle);
        var after = list.ToDictionary(a => a, a => transform(before[a]));
        ExecuteSheetCommand("Format Cells",
            () => { foreach (var (a, s) in after) model.SetStyle(a, s); },
            () => { foreach (var (a, s) in before) model.SetStyle(a, s); });
    }

    public void SortColumn(int column, bool ascending)
        => ExecuteSnapshotCommand(ascending ? "Sort Ascending" : "Sort Descending", m => m.SortByColumn(column, ascending));

    public void SortMultiColumn(int primaryCol, bool primaryAsc, int? secondaryCol, bool secondaryAsc)
        => ExecuteSnapshotCommand("Multi-Column Sort", m => m.SortByColumns(primaryCol, primaryAsc, secondaryCol, secondaryAsc));

    public int FormatAsTable(CellRange range, bool addTotalRow = true)
    {
        var styled = 0;
        ExecuteSnapshotCommand("Format as Table", m => styled = SheetDataTools.FormatAsTable(m, range, addTotalRow));
        return styled;
    }

    public (bool Converged, double Solution, double FinalValue, int Iterations) RunGoalSeek(CellAddress formulaCell, double target, CellAddress changingCell)
    {
        (bool Converged, double Solution, double FinalValue, int Iterations) res = default;
        var beforeRaw = Model.GetRaw(changingCell);
        res = SheetDataTools.GoalSeek(Model, formulaCell, target, changingCell);
        if (res.Converged)
        {
            var afterRaw = Model.GetRaw(changingCell);
            Model.SetCell(changingCell, beforeRaw);
            SetCell(changingCell, afterRaw);
        }
        return res;
    }

    public void SetNamedRange(string name, string referenceA1)
    {
        var model = Model;
        var hadPrev = model.NamedRanges.TryGetValue(name, out var prev);
        ExecuteSheetCommand($"Name Range '{name}'",
            () => model.SetNamedRange(name, referenceA1),
            () => { if (hadPrev && prev is not null) model.SetNamedRange(name, prev); else model.RemoveNamedRange(name); });
    }

    public void SetCellNote(CellAddress address, string? note)
    {
        var model = Model;
        var prev = model.GetNote(address);
        ExecuteSheetCommand($"Edit Note {address.ToA1()}",
            () => model.SetNote(address, note),
            () => model.SetNote(address, prev));
    }

    public void InsertRow(int atRow) => ExecuteSnapshotCommand("Insert Row", m => m.InsertRow(atRow));
    public void DeleteRow(int atRow) => ExecuteSnapshotCommand("Delete Row", m => m.DeleteRow(atRow));
    public void InsertColumn(int atCol) => ExecuteSnapshotCommand("Insert Column", m => m.InsertColumn(atCol));
    public void DeleteColumn(int atCol) => ExecuteSnapshotCommand("Delete Column", m => m.DeleteColumn(atCol));

    public void MergeRange(CellRange range)
    {
        var model = Model;
        var prev = model.MergedRanges.ToList();
        ExecuteSheetCommand("Merge Cells",
            () => model.MergeRange(range),
            () => { model.MergedRanges.Clear(); model.MergedRanges.AddRange(prev); });
    }

    public void UnmergeRange(CellRange range)
    {
        var model = Model;
        var prev = model.MergedRanges.ToList();
        ExecuteSheetCommand("Unmerge Cells",
            () => model.UnmergeRange(range),
            () => { model.MergedRanges.Clear(); model.MergedRanges.AddRange(prev); });
    }

    public void SetDataValidation(CellRange range, IReadOnlyList<string> allowedValues)
    {
        var model = Model;
        var prev = model.DataValidations.ToList();
        ExecuteSheetCommand("Set Data Validation",
            () => model.SetDataValidation(range, allowedValues),
            () => { model.DataValidations.Clear(); model.DataValidations.AddRange(prev); });
    }

    public void SetSheetTabColor(string? hex)
    {
        var model = Model;
        var prev = model.TabColorHex;
        var next = string.IsNullOrWhiteSpace(hex) || hex == "clear" ? null : hex;
        if (string.Equals(prev, next, StringComparison.Ordinal)) return;
        ExecuteSheetCommand("Set Sheet Tab Color",
            () => model.TabColorHex = next,
            () => model.TabColorHex = prev);
    }

    public void SetSparkline(CellAddress address, CellSparkline? sparkline)
    {
        var model = Model;
        var prev = model.GetSparkline(address);
        ExecuteSheetCommand(sparkline is null ? "Remove Sparkline" : "Insert Sparkline",
            () => model.SetSparkline(address, sparkline),
            () => model.SetSparkline(address, prev));
    }

    public void AddEmbeddedChart(EmbeddedSheetChart chart)
    {
        var model = Model;
        ExecuteSheetCommand("Pin Embedded Chart",
            () => model.EmbeddedCharts.Add(chart),
            () => model.EmbeddedCharts.RemoveAll(c => string.Equals(c.Id, chart.Id, StringComparison.Ordinal)));
    }

    public void RemoveEmbeddedChart(string chartId)
    {
        var model = Model;
        var idx = model.EmbeddedCharts.FindIndex(c => string.Equals(c.Id, chartId, StringComparison.Ordinal));
        if (idx < 0) return;
        var removed = model.EmbeddedCharts[idx];
        ExecuteSheetCommand("Remove Embedded Chart",
            () => model.EmbeddedCharts.RemoveAll(c => string.Equals(c.Id, chartId, StringComparison.Ordinal)),
            () => model.EmbeddedCharts.Insert(Math.Min(idx, model.EmbeddedCharts.Count), removed));
    }

    public void UpdateEmbeddedChartGeometry(string chartId, double x, double y, double width, double height)
    {
        var model = Model;
        var chart = model.EmbeddedCharts.FirstOrDefault(c => string.Equals(c.Id, chartId, StringComparison.Ordinal));
        if (chart is null) return;
        double oldX = chart.X, oldY = chart.Y, oldW = chart.Width, oldH = chart.Height;
        if (Math.Abs(oldX - x) < 0.5 && Math.Abs(oldY - y) < 0.5 && Math.Abs(oldW - width) < 0.5 && Math.Abs(oldH - height) < 0.5)
            return;
        ExecuteSheetCommand("Move / Resize Chart",
            () => { chart.X = x; chart.Y = y; chart.Width = width; chart.Height = height; },
            () => { chart.X = oldX; chart.Y = oldY; chart.Width = oldW; chart.Height = oldH; });
    }

    public int AddSheetModel(SheetModel sheet)
    {
        sheet.ExternalSheetLookup = ResolveExternalCell;
        sheet.RecalculateAll();
        _sheets.Add(sheet);
        _activeSheetIndex = _sheets.Count - 1;
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return _activeSheetIndex;
    }

    private void ExecuteSnapshotCommand(string desc, Action<SheetModel> mutate)
    {
        var model = Model;
        var before = model.CreateSnapshot();
        ExecuteSheetCommand(desc,
            () => mutate(model),
            () => model.LoadBulk(before.Cells, before.Styles));
    }

    private void ExecuteSheetCommand(string desc, Action exec, Action undo)
    {
        if (_mutationVersion < _cleanMutationVersion)
            _cleanMutationVersion = int.MinValue;
        CommandHistory.Execute(new DelegateSheetCommand(desc, exec, undo));
        _mutationVersion++;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class DelegateSheetCommand(string description, Action exec, Action undo) : IUndoableCommand
    {
        public string Description { get; } = description;
        public void Execute() => exec();
        public void Undo() => undo();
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
        RecalculateSiblingSheets();
        _mutationVersion--;
        CellsChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CommandHistory.Redo()) return false;
        RecalculateSiblingSheets();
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

    private List<SheetModel> CloneWorkbookSnapshot() => _sheets.Select(s =>
    {
        var snap = s.CreateSnapshot();
        var copy = new SheetModel { Name = s.Name, TabColorHex = s.TabColorHex };
        copy.LoadBulk(snap.Cells, snap.Styles);
        copy.MergedRanges.AddRange(s.MergedRanges);
        copy.DataValidations.AddRange(s.DataValidations);
        copy.ConditionalFormats.AddRange(s.ConditionalFormats);
        foreach (var (addr, note) in s.GetAllNotes()) copy.SetNote(addr, note);
        foreach (var (name, refA1) in s.NamedRanges) copy.SetNamedRange(name, refA1);
        foreach (var (addr, sp) in s.Sparklines) copy.SetSparkline(addr, sp);
        foreach (var ch in s.EmbeddedCharts)
            copy.EmbeddedCharts.Add(new EmbeddedSheetChart
            {
                Id = ch.Id, Title = ch.Title, Kind = ch.Kind, SourceRangeA1 = ch.SourceRangeA1,
                X = ch.X, Y = ch.Y, Width = ch.Width, Height = ch.Height
            });
        return copy;
    }).ToList();

    public Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        var snapshots = CloneWorkbookSnapshot();
        return Task.Run(() =>
        {
            SheetSerializer.SaveWorkbook(snapshots, Path.GetFullPath(snapshotPath));
            return true;
        }, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var savedVersion = _mutationVersion;
        var snapshots = CloneWorkbookSnapshot();

        return Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            SheetSerializer.SaveWorkbook(snapshots, fullDest);
            _filePath = fullDest;
            _cleanMutationVersion = savedVersion;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    public Task ExportPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        var allCopies = _sheets.Select(s =>
        {
            var sn = s.CreateSnapshot();
            var c = new SheetModel { Name = s.Name };
            c.LoadBulk(sn.Cells, sn.Styles);
            c.MergedRanges.AddRange(s.MergedRanges);
            c.ConditionalFormats.AddRange(s.ConditionalFormats);
            foreach (var (addr, note) in s.GetAllNotes()) c.SetNote(addr, note);
            foreach (var (name, refA1) in s.NamedRanges) c.SetNamedRange(name, refA1);
            return c;
        }).ToList();

        foreach (var c in allCopies)
        {
            c.ExternalSheetLookup = (sheetName, addr) =>
            {
                var target = allCopies.FirstOrDefault(x => string.Equals(x.Name, sheetName, StringComparison.OrdinalIgnoreCase));
                return target is not null ? target.GetValue(addr) : CellValue.FromError("#REF!");
            };
        }
        var activeCopy = allCopies[_activeSheetIndex];
        activeCopy.RecalculateAll();
        return Task.Run(() => SheetToPdfConverter.ExportModelToPdf(activeCopy, destinationPath, cancellationToken), cancellationToken);
    }

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_print_{Guid.NewGuid():N}.pdf");
        await ExportPdfAsync(tempPdf, cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class SheetDocumentModule : IDocumentModule
{
    public const string Id = "folio.sheets";

    private static readonly string[] Extensions = [".xlsx", ".csv", ".fsheet"];

    public string ModuleId => Id;
    public string DisplayName => "Sheets";
    public string Description => "From-scratch spreadsheet engine with 40+ formulas, DAG dependency graph, multi-sheet workbooks, and .xlsx/.csv/.fsheet support.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var sheets = SheetSerializer.LoadWorkbook(filePath);
            return new SheetDocumentSession(sheets, Path.GetFullPath(filePath));
        }, cancellationToken);
    }

    public static SheetDocumentSession CreateNew(bool withSampleBudget = false)
    {
        var model = withSampleBudget ? SampleBudgetFactory.Create() : new SheetModel { Name = "Untitled" };
        return new SheetDocumentSession(model);
    }
}
