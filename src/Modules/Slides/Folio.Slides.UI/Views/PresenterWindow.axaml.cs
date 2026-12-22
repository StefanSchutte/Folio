using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Folio.Slides.Core.Models;

namespace Folio.Slides.UI.Views;

public partial class PresenterWindow : Window
{
    private readonly SlideDeckModel _deck;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private int _index;

    public PresenterWindow() : this(new SlideDeckModel(), 0) { }

    public PresenterWindow(SlideDeckModel deck, int startIndex)
    {
        InitializeComponent();
        _deck = deck;
        _index = Math.Clamp(startIndex, 0, Math.Max(0, deck.Slides.Count - 1));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            var e = _elapsed.Elapsed;
            TimerText.Text = string.Create(CultureInfo.InvariantCulture, $"{(int)e.TotalMinutes:D2}:{e.Seconds:D2}");
        };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (_deck.Slides.Count == 0) { Close(); return; }
        var slide = _deck.Slides[_index];
        SlideCanvas.Slide = slide;
        NotesText.Text = string.IsNullOrWhiteSpace(slide.Notes)
            ? "(No speaker notes on this slide)"
            : slide.Notes;
        CounterText.Text = string.Create(CultureInfo.InvariantCulture, $"{_index + 1} / {_deck.Slides.Count}  ·  N Notes  ·  Esc Exit");
        SlideProgress.Value = (_index + 1) * 100.0 / _deck.Slides.Count;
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
            case Key.N: NotesOverlay.IsVisible = !NotesOverlay.IsVisible; break;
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
