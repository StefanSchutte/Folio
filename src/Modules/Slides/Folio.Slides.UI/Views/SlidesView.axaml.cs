using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Folio.Slides.Core.Models;
using Folio.Slides.UI.Controls;
using Folio.Slides.UI.ViewModels;

namespace Folio.Slides.UI.Views;

public partial class SlidesView : UserControl
{
    private SlideElement? _editingElement;
    private (int Row, int Col)? _editingTableCell;
    private SlidesViewModel? _wiredVm;

    public SlidesView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => WireVm(ViewModel);
        DetachedFromVisualTree += (_, _) => UnwireVm();
        StageCanvas.ElementSelected += (_, sel) => ViewModel?.SelectElement(sel.Element, sel.Additive);
        StageCanvas.ElementTransformCommitted += (_, t) => ViewModel?.CommitElementTransform(t.Element, t.X, t.Y, t.W, t.H, t.Rotation);
        StageCanvas.MultiElementsMoved += (_, moves) => ViewModel?.CommitMultiElementMove(moves);
        StageCanvas.ElementEditRequested += OnElementEditRequested;
        StageCanvas.TableCellEditRequested += OnTableCellEditRequested;
    }

    private SlidesViewModel? ViewModel => DataContext as SlidesViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnwireVm();
        WireVm(ViewModel);
    }

    private void WireVm(SlidesViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_wiredVm, vm)) return;
        _wiredVm = vm;
        _wiredVm.PresentRequested += OnPresentRequested;
        _wiredVm.ExportSlidesPngRequested += OnExportSlidesPngRequested;
    }

    private void UnwireVm()
    {
        if (_wiredVm is null) return;
        _wiredVm.PresentRequested -= OnPresentRequested;
        _wiredVm.ExportSlidesPngRequested -= OnExportSlidesPngRequested;
        _wiredVm = null;
    }

    private void OnThumbnailClicked(object? sender, RoutedEventArgs e)
    {
        CommitInlineText();
        if (sender is Button { Tag: int idx })
            ViewModel?.SelectSlide(idx);
    }

    private void OnSorterCardClicked(object? sender, RoutedEventArgs e)
    {
        CommitInlineText();
        if (sender is Button { Tag: int idx })
            ViewModel?.SelectSlideFromSorter(idx);
    }

    private void OnInspectorTextLostFocus(object? sender, RoutedEventArgs e)
        => ViewModel?.CommitInspectorText();

    private void OnSliderCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        => ViewModel?.CommitSliderEdits();

    private void OnSliderLostFocus(object? sender, RoutedEventArgs e)
        => ViewModel?.CommitSliderEdits();

    private void StyleInlineTextBoxForActiveSlide()
    {
        var isLight = false;
        var bgHex = ViewModel?.ActiveSlide?.BackgroundHex;
        if (!string.IsNullOrWhiteSpace(bgHex) && Color.TryParse(bgHex, out var c))
        {
            var luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            isLight = luma > 165;
        }
        InlineTextBox.Background = new SolidColorBrush(Color.Parse(isLight ? "#F2F8FAFC" : "#EE0F172A"));
        InlineTextBox.Foreground = new SolidColorBrush(Color.Parse(isLight ? "#0F172A" : "#F8FAFC"));
    }

    private void OnElementEditRequested(object? sender, (SlideElement Element, Rect ScreenRect) args)
    {
        _editingElement = args.Element;
        _editingTableCell = null;
        StyleInlineTextBoxForActiveSlide();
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

    private void OnTableCellEditRequested(object? sender, (SlideElement Element, int Row, int Col, Rect CellRect) args)
    {
        _editingElement = args.Element;
        _editingTableCell = (args.Row, args.Col);
        StyleInlineTextBoxForActiveSlide();
        Canvas.SetLeft(InlineTextBox, args.CellRect.X);
        Canvas.SetTop(InlineTextBox, args.CellRect.Y);
        InlineTextBox.Width = Math.Max(90, args.CellRect.Width);
        InlineTextBox.Height = Math.Max(32, args.CellRect.Height);
        InlineTextBox.FontSize = Math.Clamp(args.Element.FontSize, 11, 24);
        var val = args.Row < args.Element.TableRows.Count && args.Col < args.Element.TableRows[args.Row].Count
            ? args.Element.TableRows[args.Row][args.Col]
            : string.Empty;
        InlineTextBox.Text = val;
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
        var cell = _editingTableCell;
        var text = InlineTextBox.Text ?? string.Empty;
        _editingElement = null;
        _editingTableCell = null;
        InlineTextBox.IsVisible = false;
        if (cell is { } rc)
            ViewModel?.CommitTableCell(el, rc.Row, rc.Col, text);
        else
            ViewModel?.CommitElementText(el, text);
    }

    private void OnInlineTextLostFocus(object? sender, RoutedEventArgs e) => CommitInlineText();

    private void OnInlineTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _editingElement = null;
            _editingTableCell = null;
            InlineTextBox.IsVisible = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (_editingTableCell is not null || e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta))
        {
            CommitInlineText();
            e.Handled = true;
        }
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null || e.Source is TextBox) return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.F:
                    ViewModel.OpenFind();
                    e.Handled = true;
                    return;
                case Key.C:
                    ViewModel.CopySelectedElements();
                    e.Handled = true;
                    return;
                case Key.V:
                    ViewModel.PasteElements();
                    e.Handled = true;
                    return;
                case Key.D:
                    ViewModel.DuplicateSelectedElements();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.F5)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                ViewModel.PresentWithConsole();
            else
                ViewModel.Present();
            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.Back && ViewModel.HasSelectedElement)
        {
            ViewModel.DeleteSelectedElement();
            e.Handled = true;
        }
        else if (ViewModel.HasSelectedElement)
        {
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.025 : 0.005;
            switch (e.Key)
            {
                case Key.Left: ViewModel.NudgeSelected(-step, 0); e.Handled = true; break;
                case Key.Right: ViewModel.NudgeSelected(step, 0); e.Handled = true; break;
                case Key.Up: ViewModel.NudgeSelected(0, -step); e.Handled = true; break;
                case Key.Down: ViewModel.NudgeSelected(0, step); e.Handled = true; break;
            }
        }
    }

    private void OnPresentRequested(object? sender, bool openConsole)
    {
        if (ViewModel is null) return;
        var snapshot = new SlideDeckModel
        {
            Title = ViewModel.Deck.Title,
            ThemeName = ViewModel.Deck.ThemeName,
            Transition = ViewModel.Deck.Transition,
            ShowSlideNumbers = ViewModel.Deck.ShowSlideNumbers,
            FooterText = ViewModel.Deck.FooterText
        };
        snapshot.Slides.AddRange(ViewModel.Deck.Slides.Select(s => s.Clone()));
        var presenter = new PresenterWindow(snapshot, ViewModel.ActiveSlideIndex);
        var vmRef = ViewModel;
        presenter.RehearsalTimingsRecorded += timings => Dispatcher.UIThread.Post(() => vmRef.ApplyRehearsalTimings(timings));

        // Detect secondary display for true dual-monitor presentation
        var hostWin = TopLevel.GetTopLevel(this) as Window;
        var screens = hostWin?.Screens?.All;
        var secondary = screens?.FirstOrDefault(s => !s.IsPrimary);
        var primary = screens?.FirstOrDefault(s => s.IsPrimary);

        if (secondary is not null)
        {
            presenter.WindowStartupLocation = WindowStartupLocation.Manual;
            presenter.Position = secondary.Bounds.Position;
            presenter.Opened += (_, _) =>
            {
                presenter.Position = secondary.Bounds.Position;
                presenter.WindowState = WindowState.FullScreen;
            };
            presenter.Show();
            var console = new PresenterConsoleWindow(presenter);
            if (primary is not null)
                console.Position = new PixelPoint(primary.WorkingArea.X + 40, primary.WorkingArea.Y + 40);
            console.Show();
        }
        else if (openConsole)
        {
            presenter.WindowState = WindowState.Normal;
            presenter.SystemDecorations = SystemDecorations.Full;
            presenter.Width = 960;
            presenter.Height = 540;
            presenter.Title = "Folio Slides — Audience Display";
            presenter.Show();
            var console = new PresenterConsoleWindow(presenter);
            console.Show();
        }
        else
        {
            presenter.Opened += (_, _) => presenter.WindowState = WindowState.FullScreen;
            presenter.Show();
        }
    }

    private void OnExportSlidesPngRequested(object? sender, string basePngPath)
    {
        if (ViewModel is null) return;
        var deck = ViewModel.Deck;
        var dir = Path.GetDirectoryName(basePngPath) ?? ".";
        Directory.CreateDirectory(dir);
        var stem = Path.GetFileNameWithoutExtension(basePngPath);

        for (var i = 0; i < deck.Slides.Count; i++)
        {
            var canvas = new SlideCanvasControl
            {
                Width = 1920,
                Height = 1080,
                Slide = deck.Slides[i],
                FooterText = deck.FooterText,
                SlideNumberLabel = deck.ShowSlideNumbers
                    ? string.Create(CultureInfo.InvariantCulture, $"{i + 1} / {deck.Slides.Count}")
                    : null,
                IsInteractive = false
            };
            canvas.Measure(new Size(1920, 1080));
            canvas.Arrange(new Rect(0, 0, 1920, 1080));
            using var rtb = new RenderTargetBitmap(new PixelSize(1920, 1080), new Vector(96, 96));
            rtb.Render(canvas);
            var outPath = deck.Slides.Count == 1
                ? basePngPath
                : Path.Combine(dir, string.Create(CultureInfo.InvariantCulture, $"{stem}_{i + 1:D2}.png"));
            rtb.Save(outPath);
        }
    }
}
