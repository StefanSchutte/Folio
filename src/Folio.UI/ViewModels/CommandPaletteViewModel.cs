using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;

namespace Folio.UI.ViewModels;

public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private IReadOnlyList<SuiteCommand> _allCommands = Array.Empty<SuiteCommand>();

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private SuiteCommand? _selectedCommand;

    public ObservableCollection<SuiteCommand> FilteredCommands { get; } = [];

    public void Open(IReadOnlyList<SuiteCommand> commands)
    {
        _allCommands = commands.Where(c => c.CanExecute?.Invoke() ?? true).ToList();
        Query = string.Empty;
        RefreshFilter();
        IsOpen = true;
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        Query = string.Empty;
    }

    [RelayCommand]
    public async Task ExecuteSelectedAsync()
    {
        var command = SelectedCommand ?? FilteredCommands.FirstOrDefault();
        if (command is null)
            return;

        Close();
        await command.ExecuteAsync(CancellationToken.None);
    }

    public async Task ExecuteItemAsync(SuiteCommand command)
    {
        Close();
        await command.ExecuteAsync(CancellationToken.None);
    }

    public void MoveSelection(int delta)
    {
        if (FilteredCommands.Count == 0)
            return;

        var currentIndex = SelectedCommand is null ? -1 : FilteredCommands.IndexOf(SelectedCommand);
        var nextIndex = (currentIndex + delta + FilteredCommands.Count) % FilteredCommands.Count;
        SelectedCommand = FilteredCommands[nextIndex];
    }

    partial void OnQueryChanged(string value) => RefreshFilter();

    private void RefreshFilter()
    {
        FilteredCommands.Clear();
        var term = Query.Trim();

        IEnumerable<SuiteCommand> matches = string.IsNullOrEmpty(term)
            ? _allCommands
            : _allCommands.Where(c =>
                c.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                c.Category.Contains(term, StringComparison.OrdinalIgnoreCase));

        foreach (var cmd in matches)
        {
            FilteredCommands.Add(cmd);
        }

        SelectedCommand = FilteredCommands.FirstOrDefault();
    }
}
