using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Slides.Core.Models;
using Folio.Slides.UI.ViewModels;

namespace Folio.Slides.UI.Views;

public partial class SlidesView : UserControl
{
    private SlideElement? _editingElement;

    public SlidesView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        StageCanvas.ElementSelected += (_, el) => ViewModel?.SelectElement(el);
        StageCanvas.ElementTransformCommitted += (_, t) => ViewModel?.CommitElementTransform(t.Element, t.X, t.Y, t.W, t.H);
        StageCanvas.ElementEditRequested += OnElementEditRequested;
    }

    private SlidesViewModel? ViewModel => DataContext as SlidesViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.PresentRequested -= OnPresentRequested;
            ViewModel.PresentRequested += OnPresentRequested;
        }
    }

    private void OnThumbnailClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int idx })
            ViewModel?.SelectSlide(idx);
    }

    private void OnElementEditRequested(object? sender, (SlideElement Element, Rect ScreenRect) args)
    {
        _editingElement = args.Element;
        Canvas.SetLeft(InlineTextBox, args.ScreenRect.X);
        Canvas.SetTop(InlineTextBox, args.ScreenRect.Y);
        InlineTextBox.Width = Math.Max(140, args.ScreenRect.Width);
        InlineTextBox.Height = Math.Max(42, args.ScreenRect.Height);
        InlineTextBox.FontSize = Math.Clamp(args.Element.FontSize, 12, 48);
        InlineTextBox.Text = args.Element.Text;
        InlineTextBox.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            InlineTextBox.Focus();
            InlineTextBox.SelectAll();
        });
    }

    private void CommitInlineText()
    {
        if (_editingElement is null) return;
        var el = _editingElement;
        var text = InlineTextBox.Text ?? string.Empty;
        _editingElement = null;
        InlineTextBox.IsVisible = false;
        ViewModel?.CommitElementText(el, text);
    }

    private void OnInlineTextLostFocus(object? sender, RoutedEventArgs e) => CommitInlineText();

    private void OnInlineTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _editingElement = null;
            InlineTextBox.IsVisible = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            CommitInlineText();
            e.Handled = true;
        }
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null || e.Source is TextBox) return;

        if (e.Key == Key.F5)
        {
            ViewModel.Present();
            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.Back && ViewModel.HasSelectedElement)
        {
            ViewModel.DeleteSelectedElement();
            e.Handled = true;
        }
    }

    private void OnPresentRequested(object? sender, EventArgs e)
    {
        if (ViewModel is null) return;
        var presenter = new PresenterWindow(ViewModel.Deck, ViewModel.ActiveSlideIndex);
        presenter.Show();
    }
}
