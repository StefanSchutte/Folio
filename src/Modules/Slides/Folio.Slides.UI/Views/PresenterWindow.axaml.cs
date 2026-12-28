using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Folio.Slides.Core.Models;

namespace Folio.Slides.UI.Views;

public partial class PresenterWindow : Window
{
    private readonly SlideDeckModel _deck;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly Stopwatch _slideStopwatch = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private DispatcherTimer? _morphTimer;
    private SlidePage? _previousSlide;
    private int _index;
    private int _revealStep;
    private bool _laserMode;
    private bool _penMode;
    private string _jumpBuffer = string.Empty;
    private Polyline? _activeInk;

    public event Action<double[]>? RehearsalTimingsRecorded;
    public event EventHandler? PresenterStateChanged;

    public SlideDeckModel Deck => _deck;
    public int CurrentIndex => _index;
    public int CurrentRevealStep => _revealStep;
    public int MaxCurrentRevealStep => _index >= 0 && _index < _deck.Slides.Count ? MaxAnimationOrder(_deck.Slides[_index]) : 0;
    public TimeSpan TotalElapsed => _elapsed.Elapsed;
    public TimeSpan SlideElapsed => _slideStopwatch.Elapsed;

    public void AdvanceNext() => Next();
    public void GoPrevious() => Prev();
    public void ToggleBlackout() => ToggleCurtain("#000000");
    public void ToggleLaserMode()
    {
        _laserMode = !_laserMode;
        if (_laserMode) _penMode = false;
        LaserDot.IsVisible = _laserMode;
        ShowCurrent(animate: false, resetReveal: false);
    }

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
        Closed += (_, _) =>
        {
            StopMorph();
            _timer.Stop();
            RecordCurrentSlideElapsed();
            RehearsalTimingsRecorded?.Invoke(_deck.Slides.Select(s => s.RehearsedSeconds).ToArray());
        };
        ShowCurrent(animate: false, direction: 1);
    }

    private void RecordCurrentSlideElapsed()
    {
        if (_index >= 0 && _index < _deck.Slides.Count)
        {
            _deck.Slides[_index].RehearsedSeconds += _slideStopwatch.Elapsed.TotalSeconds;
        }
        _slideStopwatch.Restart();
    }

    private void StopMorph()
    {
        if (_morphTimer is not null)
        {
            _morphTimer.Stop();
            _morphTimer = null;
        }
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

    private static int MaxAnimationOrder(SlidePage slide)
        => slide.Elements.Count == 0 ? 0 : slide.Elements.Max(e => e.AnimationOrder);

    private void ShowCurrent(bool animate = true, int direction = 1, bool resetReveal = true)
    {
        if (_deck.Slides.Count == 0) { Close(); return; }
        StopMorph();
        ClearInk();
        var slide = _deck.Slides[_index];
        var fromSlide = _previousSlide;
        if (resetReveal)
            _revealStep = 0;

        SlideCanvas.FooterText = _deck.FooterText;
        SlideCanvas.SlideNumberLabel = _deck.ShowSlideNumbers
            ? string.Create(CultureInfo.InvariantCulture, $"{_index + 1} / {_deck.Slides.Count}")
            : null;
        SlideCanvas.MaxRevealStep = _revealStep;

        if (animate && _deck.Transition == SlideTransitionKind.Morph && fromSlide is not null && !ReferenceEquals(fromSlide, slide))
        {
            SlideHost.Opacity = 1.0;
            SlideHost.RenderTransform = TransformOperations.Identity;
            var sw = Stopwatch.StartNew();
            const double morphDurationMs = 340.0;
            SlideCanvas.Slide = SlideMorphInterpolator.Interpolate(fromSlide, slide, 0.0);
            SlideCanvas.RenderVersion++;
            _morphTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _morphTimer.Tick += (_, _) =>
            {
                var t = Math.Clamp(sw.Elapsed.TotalMilliseconds / morphDurationMs, 0.0, 1.0);
                if (t >= 1.0)
                {
                    StopMorph();
                    SlideCanvas.Slide = slide;
                    SlideCanvas.RenderVersion++;
                }
                else
                {
                    SlideCanvas.Slide = SlideMorphInterpolator.Interpolate(fromSlide, slide, t);
                    SlideCanvas.RenderVersion++;
                }
            };
            _morphTimer.Start();
        }
        else if (animate && _deck.Transition != SlideTransitionKind.None)
        {
            SlideHost.Opacity = 0.0;
            SlideHost.RenderTransform = _deck.Transition switch
            {
                SlideTransitionKind.Slide => TransformOperations.Parse($"translateX({(direction >= 0 ? 90 : -90)}px)"),
                SlideTransitionKind.Zoom => TransformOperations.Parse("scale(0.92)"),
                _ => TransformOperations.Identity
            };
            SlideCanvas.Slide = slide;
            Dispatcher.UIThread.Post(() =>
            {
                SlideHost.Opacity = 1.0;
                SlideHost.RenderTransform = TransformOperations.Identity;
            }, DispatcherPriority.Render);
        }
        else
        {
            SlideHost.Opacity = 1.0;
            SlideHost.RenderTransform = TransformOperations.Identity;
            SlideCanvas.Slide = slide;
        }
        _previousSlide = slide;

        NextSlidePreview.Slide = _index + 1 < _deck.Slides.Count ? _deck.Slides[_index + 1] : null;
        NotesText.Text = string.IsNullOrWhiteSpace(slide.Notes)
            ? "(No speaker notes on this slide)"
            : slide.Notes;
        var modeTag = _penMode ? "  ·  PEN (C Clear)" : _laserMode ? "  ·  LASER" : string.Empty;
        var maxStep = MaxAnimationOrder(slide);
        var stepTag = maxStep > 0 ? string.Create(CultureInfo.InvariantCulture, $" [Step {_revealStep}/{maxStep}]") : string.Empty;
        CounterText.Text = string.Create(CultureInfo.InvariantCulture, $"{_index + 1} / {_deck.Slides.Count}{stepTag}{modeTag}  ·  L Laser · P Pen · B/W Screen · N Notes · Esc");
        SlideProgress.Value = (_index + 1) * 100.0 / _deck.Slides.Count;
        PresenterStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Next()
    {
        if (CurtainOverlay.IsVisible) { CurtainOverlay.IsVisible = false; return; }
        var maxStep = MaxAnimationOrder(_deck.Slides[_index]);
        if (_revealStep < maxStep)
        {
            _revealStep++;
            ShowCurrent(animate: false, direction: 1, resetReveal: false);
            return;
        }
        if (_index < _deck.Slides.Count - 1)
        {
            RecordCurrentSlideElapsed();
            _index++;
            ShowCurrent(animate: true, direction: 1, resetReveal: true);
        }
    }

    private void Prev()
    {
        if (CurtainOverlay.IsVisible) { CurtainOverlay.IsVisible = false; return; }
        if (_revealStep > 0)
        {
            _revealStep--;
            ShowCurrent(animate: false, direction: -1, resetReveal: false);
            return;
        }
        if (_index > 0)
        {
            RecordCurrentSlideElapsed();
            _index--;
            _revealStep = MaxAnimationOrder(_deck.Slides[_index]);
            ShowCurrent(animate: true, direction: -1, resetReveal: false);
        }
    }

    private void ToggleCurtain(string colorHex)
    {
        if (CurtainOverlay.IsVisible && CurtainOverlay.Background is SolidColorBrush scb && scb.Color == Color.Parse(colorHex))
        {
            CurtainOverlay.IsVisible = false;
        }
        else
        {
            CurtainOverlay.Background = new SolidColorBrush(Color.Parse(colorHex));
            CurtainOverlay.IsVisible = true;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is >= Key.D0 and <= Key.D9)
        {
            _jumpBuffer += ((int)(e.Key - Key.D0)).ToString(CultureInfo.InvariantCulture);
            return;
        }
        if (e.Key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            _jumpBuffer += ((int)(e.Key - Key.NumPad0)).ToString(CultureInfo.InvariantCulture);
            return;
        }
        if (e.Key == Key.Enter && _jumpBuffer.Length > 0)
        {
            if (int.TryParse(_jumpBuffer, NumberStyles.Integer, CultureInfo.InvariantCulture, out var target) && target >= 1)
            {
                RecordCurrentSlideElapsed();
                _index = Math.Clamp(target - 1, 0, _deck.Slides.Count - 1);
                ShowCurrent(animate: true, direction: 1, resetReveal: true);
            }
            _jumpBuffer = string.Empty;
            return;
        }
        _jumpBuffer = string.Empty;

        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.N: NotesOverlay.IsVisible = !NotesOverlay.IsVisible; break;
            case Key.B: ToggleCurtain("#000000"); break;
            case Key.W: ToggleCurtain("#FFFFFF"); break;
            case Key.L:
                _laserMode = !_laserMode;
                if (_laserMode) _penMode = false;
                LaserDot.IsVisible = _laserMode;
                ShowCurrent(animate: false, resetReveal: false);
                break;
            case Key.P:
                _penMode = !_penMode;
                if (_penMode) { _laserMode = false; LaserDot.IsVisible = false; }
                ShowCurrent(animate: false, resetReveal: false);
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
