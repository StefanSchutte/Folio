using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Sheets.UI.ViewModels;

public sealed partial class SheetViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly SheetDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAddressLabel))]
    private CellAddress _selectedCell = new(0, 0);

    [ObservableProperty]
    private string _formulaText = string.Empty;

    [ObservableProperty]
    private int _gridVersion;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private string _statusNote = string.Empty;

    public SheetViewModel(
        SheetDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;

        _session.CellsChanged += OnSessionChanged;
        _session.StateChanged += OnSessionChanged;

        // If the sheet is the sample budget, focus B8 (=SUM(B2:B6)) so formulas are immediately visible.
        if (_session.Model.GetRaw(new CellAddress(7, 1)).StartsWith('='))
            _selectedCell = new CellAddress(7, 1);

        SyncFormulaBar();
        UpdateTelemetry();
    }

    public SheetModel Model => _session.Model;
    public string SelectedAddressLabel => SelectedCell.ToA1();
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public bool IsDirty => _session.IsDirty;

    public void SelectCell(CellAddress address)
    {
        SelectedCell = address;
        SyncFormulaBar();
    }

    public void CommitCellEdit(CellAddress address, string rawInput)
    {
        _session.SetCell(address, rawInput);
        if (address == SelectedCell)
            FormulaText = _session.Model.GetRaw(address);
    }

    [RelayCommand]
    public void CommitFormulaBar()
    {
        CommitCellEdit(SelectedCell, FormulaText);
    }

    [RelayCommand]
    public void CancelFormulaBar()
    {
        SyncFormulaBar();
    }

    [RelayCommand]
    public void Undo() => _session.Undo();

    [RelayCommand]
    public void Redo() => _session.Redo();

    [RelayCommand]
    public void LoadSampleBudget()
    {
        _session.LoadSampleBudget();
        SelectCell(new CellAddress(7, 1)); // B8 =SUM(B2:B6)
        StatusNote = "Loaded Q1 Budget sample";
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.FilePath))
        {
            await SaveAsAsync();
            return;
        }
        await _session.SaveAsync();
        StatusNote = $"Saved {_session.Title}";
    }

    [RelayCommand]
    public async Task SaveAsAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".fsheet");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
        StatusNote = $"Saved {_session.Title}";
    }

    [RelayCommand]
    public async Task ExportPdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportPdfAsync(dest);
        StatusNote = $"Exported {Path.GetFileName(dest)}";
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            GridVersion++;
            SyncFormulaBar();
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(IsDirty));
            UpdateTelemetry();
        });
    }

    private void SyncFormulaBar()
    {
        FormulaText = _session.Model.GetRaw(SelectedCell);
    }

    private void UpdateTelemetry()
    {
        var ms = _session.Model.LastRecalcMilliseconds;
        var msText = ms < 0.01 ? "<0.01" : ms.ToString("0.00", CultureInfo.InvariantCulture);
        TelemetryText = string.Create(
            CultureInfo.InvariantCulture,
            $"{_session.Model.PopulatedCellCount} cells · {msText} ms recalc");
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("sheets.sample", "Load Sample Q1 Budget", "Sheets", null, _ => { LoadSampleBudget(); return Task.CompletedTask; }),
        new("sheets.exportPdf", "Export Sheet to PDF...", "Sheets", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.CellsChanged -= OnSessionChanged;
        _session.StateChanged -= OnSessionChanged;
    }
}
