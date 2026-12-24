using Avalonia.Controls;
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

    private void OnRestoreSnapshotClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string snapId })
            ViewModel?.RestoreSnapshot(snapId);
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

    private void OnMentionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sceneId })
            ViewModel?.JumpToMentionScene(sceneId);
    }
}
