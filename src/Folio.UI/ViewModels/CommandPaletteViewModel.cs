using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;

namespace Folio.UI.ViewModels;

public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private const int MaxMruEntries = 24;
    private readonly List<string> _mruIds = [];
    private IReadOnlyList<SuiteCommand> _allCommands = Array.Empty<SuiteCommand>();

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private SuiteCommand? _selectedCommand;

    public event EventHandler<string>? CommandExecuted;

    public ObservableCollection<SuiteCommand> FilteredCommands { get; } = [];
    public IReadOnlyList<string> RecentCommandIds => _mruIds;

    public void LoadMru(IEnumerable<string>? commandIds)
    {
        _mruIds.Clear();
        if (commandIds is null) return;
        foreach (var id in commandIds)
        {
            if (!string.IsNullOrWhiteSpace(id) && !_mruIds.Any(x => string.Equals(x, id, StringComparison.Ordinal)))
            {
                _mruIds.Add(id);
                if (_mruIds.Count >= MaxMruEntries)
                    break;
            }
        }
    }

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

        await ExecuteItemAsync(command);
    }

    public async Task ExecuteItemAsync(SuiteCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        RecordMru(command.Id);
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

    /// <summary>
    /// Computes a fuzzy subsequence relevance score (higher is better; 0 means no match).
    /// Rewards exact prefix matches, contiguous runs, word-boundary hits, and compact spans.
    /// </summary>
    public static int FuzzyScore(string query, string target)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(target))
            return 0;

        var q = query.Trim();
        var t = target;

        // Direct substring fast path with strong bonus
        var directIdx = t.IndexOf(q, StringComparison.OrdinalIgnoreCase);
        if (directIdx >= 0)
        {
            var score = 200 - Math.Min(directIdx * 2, 80);
            if (directIdx == 0)
                score += 60;
            else if (IsWordBoundary(t, directIdx))
                score += 35;
            if (q.Length == t.Length)
                score += 40;
            return score;
        }

        // Subsequence fuzzy match (e.g. "epdf" -> "Export to PDF")
        var qi = 0;
        var totalScore = 0;
        var consecutive = 0;
        var firstMatch = -1;
        var lastMatch = -1;

        for (var ti = 0; ti < t.Length && qi < q.Length; ti++)
        {
            if (char.ToUpperInvariant(t[ti]) == char.ToUpperInvariant(q[qi]))
            {
                if (firstMatch < 0) firstMatch = ti;
                var charScore = 10;
                if (lastMatch == ti - 1)
                {
                    consecutive++;
                    charScore += 14 + consecutive * 4;
                }
                else
                {
                    consecutive = 0;
                }

                if (ti == 0 || IsWordBoundary(t, ti))
                    charScore += 22;

                totalScore += charScore;
                lastMatch = ti;
                qi++;
            }
        }

        if (qi < q.Length)
            return 0;

        var span = (lastMatch - firstMatch + 1) - q.Length;
        totalScore -= Math.Min(span * 2, 40);
        return Math.Max(1, totalScore);
    }

    private static bool IsWordBoundary(string text, int index)
    {
        if (index <= 0) return true;
        var prev = text[index - 1];
        var curr = text[index];
        return prev is ' ' or '-' or '_' or '/' or '.' or ':' or '('
            || (char.IsLower(prev) && char.IsUpper(curr));
    }

    private int GetMruBoost(string commandId)
    {
        var idx = _mruIds.IndexOf(commandId);
        return idx < 0 ? 0 : (MaxMruEntries - idx) * 6;
    }

    private void RecordMru(string commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return;
        _mruIds.RemoveAll(id => string.Equals(id, commandId, StringComparison.Ordinal));
        _mruIds.Insert(0, commandId);
        if (_mruIds.Count > MaxMruEntries)
            _mruIds.RemoveRange(MaxMruEntries, _mruIds.Count - MaxMruEntries);
        CommandExecuted?.Invoke(this, commandId);
    }

    partial void OnQueryChanged(string value) => RefreshFilter();

    private void RefreshFilter()
    {
        FilteredCommands.Clear();
        var term = Query.Trim();

        IEnumerable<SuiteCommand> matches;
        if (string.IsNullOrEmpty(term))
        {
            matches = _allCommands
                .Select((cmd, index) => (cmd, mru: GetMruBoost(cmd.Id), index))
                .OrderByDescending(x => x.mru)
                .ThenBy(x => x.index)
                .Select(x => x.cmd);
        }
        else
        {
            matches = _allCommands
                .Select((cmd, index) =>
                {
                    var titleScore = FuzzyScore(term, cmd.Title);
                    var combinedScore = FuzzyScore(term, $"{cmd.Category} {cmd.Title}");
                    var catScore = FuzzyScore(term, cmd.Category) / 2;
                    var shortcutScore = string.IsNullOrEmpty(cmd.Shortcut) ? 0 : FuzzyScore(term, cmd.Shortcut) / 2;
                    var best = Math.Max(Math.Max(titleScore, combinedScore), Math.Max(catScore, shortcutScore));
                    return (cmd, score: best > 0 ? best + GetMruBoost(cmd.Id) / 2 : 0, index);
                })
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.index)
                .Select(x => x.cmd);
        }

        foreach (var cmd in matches)
        {
            FilteredCommands.Add(cmd);
        }

        SelectedCommand = FilteredCommands.FirstOrDefault();
    }
}
