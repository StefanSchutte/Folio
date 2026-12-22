using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Folio.Slides.Core.Models;

namespace Folio.Slides.UI.Views;

public partial class PresenterWindow : Window
{
    private readonly SlideDeckModel _deck;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private int _index;
    private bool _laserMode;
    private bool _penMode;
    private Polyline? _activeInk;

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
        ShowCurrent(animate: false);
    }

    private void ClearInk()
    {
        for (var i = PresenterOverlay.Children.Count - 1; i >= 0; i--)
        {
            if (PresenterOverlay.Children[i] is Polyline)
                PresenterOverlay.Children.RemoveAt(i);
        }
        _activeInk = null;
    }

    private void ShowCurrent(bool animate = true)
    {
        if (_deck.Slides.Count == 0) { Close(); return; }
        ClearInk();
        var slide = _deck.Slides[_index];

        if (animate && _deck.Transition != SlideTransitionKind.None)
        {
            SlideHost.Opacity = 0.0;
            SlideCanvas.Slide = slide;
            Dispatcher.UIThread.Post(() => SlideHost.Opacity = 1.0, DispatcherPriority.Render);
        }
        else
        {
            SlideHost.Opacity = 1.0;
            SlideCanvas.Slide = slide;
        }

        NotesText.Text = string.IsNullOrWhiteSpace(slide.Notes)
            ? "(No speaker notes on this slide)"
            : slide.Notes;
        var modeTag = _penMode ? "  ·  PEN (C Clear)" : _laserMode ? "  ·  LASER" : string.Empty;
        CounterText.Text = string.Create(CultureInfo.InvariantCulture, $"{_index + 1} / {_deck.Slides.Count}{modeTag}  ·  L Laser · P Pen · N Notes · Esc");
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
            case Key.L:
                _laserMode = !_laserMode;
                if (_laserMode) _penMode = false;
                LaserDot.IsVisible = _laserMode;
                ShowCurrent(animate: false);
                break;
            case Key.P:
                _penMode = !_penMode;
                if (_penMode) { _laserMode = false; LaserDot.IsVisible = false; }
                ShowCurrent(animate: false);
                break;
            case Key.C: ClearInk(); break;
            case Key.Right or Key.Down or Key.Space or Key.Enter or Key.PageDown: Next(); break;
            case Key.Left or Key.Up or Key.Back or Key.PageUp: Prev(); break;
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (_penMode && props.IsLeftButtonPressed)
        {
            var pt = e.GetPosition(PresenterOverlay);
            _activeInk = new Polyline
            {
                Stroke = new SolidColorBrush(Color.Parse("#F59E0B")),
                StrokeThickness = 3.5,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Points = [pt]
            };
            PresenterOverlay.Children.Add(_activeInk);
            e.Pointer.Capture(this);
            return;
        }

        if (props.IsLeftButtonPressed) Next();
        else if (props.IsRightButtonPressed) Prev();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var pt = e.GetPosition(PresenterOverlay);
        if (_laserMode)
        {
            LaserDot.IsVisible = true;
            Canvas.SetLeft(LaserDot, pt.X - 8);
            Canvas.SetTop(LaserDot, pt.Y - 8);
        }
        if (_penMode && _activeInk is not null)
        {
            _activeInk.Points.Add(pt);
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_activeInk is not null)
        {
            _activeInk = null;
            e.Pointer.Capture(null);
        }
    }
}
