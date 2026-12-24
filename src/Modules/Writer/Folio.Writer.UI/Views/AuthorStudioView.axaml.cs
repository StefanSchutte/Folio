using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Folio.Writer.Core.AuthorStudio;
using Folio.Writer.UI.ViewModels;

namespace Folio.Writer.UI.Views;

public partial class AuthorStudioView : UserControl
{
    private AuthorStudioViewModel? _wiredVm;

    public AuthorStudioView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private AuthorStudioViewModel? ViewModel => DataContext as AuthorStudioViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_wiredVm is not null)
            _wiredVm.SelectDraftSpanRequested -= OnSelectDraftSpanRequested;
        _wiredVm = ViewModel;
        if (_wiredVm is not null)
            _wiredVm.SelectDraftSpanRequested += OnSelectDraftSpanRequested;
    }

    private void OnSelectDraftSpanRequested(int start, int length)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var text = DraftProseBox.Text ?? string.Empty;
            var s = Math.Clamp(start, 0, text.Length);
            var end = Math.Clamp(s + Math.Max(0, length), s, text.Length);
            DraftProseBox.Focus();
            DraftProseBox.SelectionStart = s;
            DraftProseBox.SelectionEnd = end;
        }, Avalonia.Threading.DispatcherPriority.Input);
    }

    private void OnFormatProseClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string fmt }) return;
        var text = DraftProseBox.Text ?? string.Empty;
        var selStart = Math.Min(DraftProseBox.SelectionStart, DraftProseBox.SelectionEnd);
        var selEnd = Math.Max(DraftProseBox.SelectionStart, DraftProseBox.SelectionEnd);
        selStart = Math.Clamp(selStart, 0, text.Length);
        selEnd = Math.Clamp(selEnd, selStart, text.Length);
        var selected = text[selStart..selEnd];

        var replacement = fmt switch
        {
            "Bold" => string.IsNullOrEmpty(selected) ? "**bold**" : $"**{selected}**",
            "Italic" => string.IsNullOrEmpty(selected) ? "*italic*" : $"*{selected}*",
            "Underline" => string.IsNullOrEmpty(selected) ? "__underline__" : $"__{selected}__",
            "Quote" => string.IsNullOrEmpty(selected) ? "\n> Quoted passage" : $"> {selected}",
            "Subhead" => string.IsNullOrEmpty(selected) ? "\n## Section Heading\n" : $"## {selected}",
            _ => selected
        };

        var updated = string.Concat(text.AsSpan(0, selStart), replacement, text.AsSpan(selEnd));
        if (ViewModel is not null)
            ViewModel.EditorContent = updated;
        DraftProseBox.Focus();
        DraftProseBox.SelectionStart = selStart;
        DraftProseBox.SelectionEnd = selStart + replacement.Length;
    }

    private void OnCompareSnapshotClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string snapId })
            ViewModel?.CompareSnapshot(snapId);
    }

    private void OnCorkboardInlineEdited(object? sender, RoutedEventArgs e)
        => ViewModel?.NotifyInlineCardEdited();

    private void OnBeatInlineEdited(object? sender, RoutedEventArgs e)
        => ViewModel?.NotifyInlineBeatEdited();

    private void OnCorkboardCardClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BookSceneNode card })
            ViewModel?.OpenCardInDraft(card);
    }

    private void OnCorkboardStatusCycleClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BookSceneNode card })
            ViewModel?.CycleCardStatus(card);
    }

    private void OnCorkboardMoveLeftClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BookSceneNode card })
            ViewModel?.MoveCard(card, moveUp: true);
    }

    private void OnCorkboardMoveRightClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BookSceneNode card })
            ViewModel?.MoveCard(card, moveUp: false);
    }

    private void OnRestoreSnapshotClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string snapId })
            ViewModel?.RestoreSnapshot(snapId);
    }

    private void OnDeleteSnapshotClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string snapId })
            ViewModel?.DeleteSnapshot(snapId);
    }

    private void OnRestoreTrashClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string nodeId })
            ViewModel?.RestoreTrashedNode(nodeId);
    }

    private async void OnOpenResearchLinkClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BookSceneNode link } && ViewModel is not null)
            await ViewModel.OpenResearchLinkAsync(link);
    }

    private void OnRemoveResearchLinkClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string linkId })
            ViewModel?.RemoveResearchLink(linkId);
    }

    private void OnMentionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sceneId })
            ViewModel?.JumpToSceneById(sceneId);
    }

    private void OnSearchHitClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sceneId })
            ViewModel?.JumpToSceneById(sceneId);
    }

    private void OnManuscriptFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.RunManuscriptSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel?.CloseManuscriptFind();
            e.Handled = true;
        }
    }

    private void OnDeletePlotBeatClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string beatId })
            ViewModel?.DeletePlotBeat(beatId);
    }

    private void OnDeleteRelationClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string relId })
            ViewModel?.DeleteRelationship(relId);
    }

    private void OnStoryWebEntitySelected(object? sender, string entityId)
    {
        ViewModel?.SelectEntityById(entityId);
    }

    private void OnProseIssueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ProseIssue issue } && !string.IsNullOrEmpty(issue.SceneId))
            ViewModel?.JumpToProseIssue(issue);
        else if (sender is Button { Tag: string sceneId } && !string.IsNullOrEmpty(sceneId))
            ViewModel?.JumpToSceneById(sceneId);
    }

    private void OnPacingPointClicked(object? sender, SentenceLengthPoint pt)
    {
        if (!string.IsNullOrEmpty(pt.SceneId))
            ViewModel?.JumpToSceneById(pt.SceneId);
    }

    private void OnSceneColorSwatchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
            ViewModel?.SetSceneLabelColor(hex);
    }

    private void OnEntityColorSwatchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
            ViewModel?.SetEntityColor(hex);
    }
}
