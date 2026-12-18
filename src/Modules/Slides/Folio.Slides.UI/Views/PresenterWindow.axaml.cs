using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Folio.Slides.Core.Models;

namespace Folio.Slides.UI.Views;

public partial class PresenterWindow : Window
{
    private readonly SlideDeckModel _deck;
    private int _index;

    public PresenterWindow() : this(new SlideDeckModel(), 0) { }

    public PresenterWindow(SlideDeckModel deck, int startIndex)
    {
        InitializeComponent();
        _deck = deck;
        _index = Math.Clamp(startIndex, 0, Math.Max(0, deck.Slides.Count - 1));
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (_deck.Slides.Count == 0) { Close(); return; }
        SlideCanvas.Slide = _deck.Slides[_index];
        CounterText.Text = string.Create(CultureInfo.InvariantCulture, $"{_index + 1} / {_deck.Slides.Count}  ·  Esc to exit");
    }

    private void Next()
    {
        if (_index < _deck.Slides.Count - 1) { _index++; ShowCurrent(); }
    }

    private void Prev()
    {
        if (_index > 0) { _index--; ShowCurrent(); }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Right or Key.Down or Key.Space or Key.Enter or Key.PageDown: Next(); break;
            case Key.Left or Key.Up or Key.Back or Key.PageUp: Prev(); break;
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Next();
        else if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) Prev();
    }
}
