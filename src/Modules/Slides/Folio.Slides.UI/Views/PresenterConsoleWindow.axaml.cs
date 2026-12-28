using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Slides.Core.Models;

namespace Folio.Slides.UI.Views;

public partial class PresenterConsoleWindow : Window
{
    private readonly PresenterWindow? _audienceWindow;
    private readonly DispatcherTimer _clockTimer;
    private double _notesFontSize = 16;

    public PresenterConsoleWindow() : this(null) { }

    public PresenterConsoleWindow(PresenterWindow? audienceWindow)
    {
        InitializeComponent();
        _audienceWindow = audienceWindow;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _clockTimer.Tick += (_, _) => UpdateTimers();
        _clockTimer.Start();

        if (_audienceWindow is not null)
        {
            _audienceWindow.PresenterStateChanged += OnAudienceStateChanged;
            _audienceWindow.Closed += OnAudienceClosed;
            SyncFromAudience();
        }

        Closed += (_, _) =>
        {
            _clockTimer.Stop();
            if (_audienceWindow is not null)
            {
                _audienceWindow.PresenterStateChanged -= OnAudienceStateChanged;
                _audienceWindow.Closed -= OnAudienceClosed;
                if (_audienceWindow.IsVisible)
                    _audienceWindow.Close();
            }
        };
    }

    private void OnAudienceClosed(object? sender, EventArgs e)
    {
        if (IsVisible) Close();
    }

    private void OnAudienceStateChanged(object? sender, EventArgs e) => SyncFromAudience();

    private void SyncFromAudience()
    {
        if (_audienceWindow is null) return;
        var deck = _audienceWindow.Deck;
        var idx = _audienceWindow.CurrentIndex;
        var total = Math.Max(1, deck.Slides.Count);
        var current = idx >= 0 && idx < deck.Slides.Count ? deck.Slides[idx] : null;
        var next = idx + 1 < deck.Slides.Count ? deck.Slides[idx + 1] : null;

        CurrentPreview.Slide = current;
        CurrentPreview.FooterText = deck.FooterText;
        CurrentPreview.SlideNumberLabel = deck.ShowSlideNumbers
            ? string.Create(CultureInfo.InvariantCulture, $"{idx + 1} / {total}")
            : null;
        CurrentPreview.MaxRevealStep = _audienceWindow.CurrentRevealStep;
        CurrentPreview.RenderVersion++;

        NextPreview.Slide = next;
        NextPreview.FooterText = deck.FooterText;
        NextPreview.RenderVersion++;

        SlideIndexLabel.Text = string.Create(CultureInfo.InvariantCulture, $"Slide {idx + 1} / {total}");
        RevealStepLabel.Text = _audienceWindow.MaxCurrentRevealStep > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Reveal {_audienceWindow.CurrentRevealStep} / {_audienceWindow.MaxCurrentRevealStep}")
            : string.Empty;
        SpeakerNotesText.Text = string.IsNullOrWhiteSpace(current?.Notes)
            ? "(No speaker notes on this slide)"
            : current.Notes;
        UpdateTimers();
    }

    private void UpdateTimers()
    {
        ClockLabel.Text = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (_audienceWindow is null) return;
        var total = _audienceWindow.TotalElapsed;
        var slide = _audienceWindow.SlideElapsed;
        ElapsedLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{(int)total.TotalMinutes:D2}:{total.Seconds:D2}");
        SlideTimerLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{(int)slide.TotalMinutes:D2}:{slide.Seconds:D2}");
    }

    private void OnPrevClick(object? sender, RoutedEventArgs e) => _audienceWindow?.GoPrevious();
    private void OnNextClick(object? sender, RoutedEventArgs e) => _audienceWindow?.AdvanceNext();
    private void OnLaserClick(object? sender, RoutedEventArgs e) => _audienceWindow?.ToggleLaserMode();
    private void OnBlackoutClick(object? sender, RoutedEventArgs e) => _audienceWindow?.ToggleBlackout();
    private void OnEndShowClick(object? sender, RoutedEventArgs e) => Close();

    private void OnDecreaseNotesFont(object? sender, RoutedEventArgs e)
    {
        _notesFontSize = Math.Max(11, _notesFontSize - 2);
        SpeakerNotesText.FontSize = _notesFontSize;
        SpeakerNotesText.LineHeight = _notesFontSize * 1.48;
    }

    private void OnIncreaseNotesFont(object? sender, RoutedEventArgs e)
    {
        _notesFontSize = Math.Min(34, _notesFontSize + 2);
        SpeakerNotesText.FontSize = _notesFontSize;
        SpeakerNotesText.LineHeight = _notesFontSize * 1.48;
    }

    private void OnConsoleKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Right or Key.Down or Key.Space or Key.Enter or Key.PageDown: _audienceWindow?.AdvanceNext(); break;
            case Key.Left or Key.Up or Key.Back or Key.PageUp: _audienceWindow?.GoPrevious(); break;
            case Key.B: _audienceWindow?.ToggleBlackout(); break;
            case Key.L: _audienceWindow?.ToggleLaserMode(); break;
        }
    }
}
