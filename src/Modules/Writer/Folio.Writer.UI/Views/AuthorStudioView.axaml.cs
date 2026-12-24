using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Folio.Writer.Core.AuthorStudio;
using Folio.Writer.UI.ViewModels;

namespace Folio.Writer.UI.Views;

public partial class AuthorStudioView : UserControl
{
    public AuthorStudioView()
    {
        InitializeComponent();
    }

    private AuthorStudioViewModel? ViewModel => DataContext as AuthorStudioViewModel;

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
        if (sender is Button { Tag: string sceneId } && !string.IsNullOrEmpty(sceneId))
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
