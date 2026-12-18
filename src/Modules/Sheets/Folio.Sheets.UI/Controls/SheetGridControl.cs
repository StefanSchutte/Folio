using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.UI.Controls;

/// <summary>
/// High-performance, virtualized spreadsheet grid drawn directly with Avalonia's DrawingContext.
/// Renders only visible cells with frozen A-Z column headers and 1-N row headers.
/// </summary>
public sealed class SheetGridControl : Control, ICustomHitTest
{
    public const int TotalRows = 500;
    public const int TotalColumns = 26;
    public const double RowHeaderWidth = 48;
    public const double ColHeaderHeight = 28;
    public const double RowHeight = 28;
    private const double FirstColWidth = 176;
    private const double DefaultColWidth = 120;

    public static readonly StyledProperty<SheetModel?> ModelProperty =
        AvaloniaProperty.Register<SheetGridControl, SheetModel?>(nameof(Model));

    public static readonly StyledProperty<CellAddress> SelectedCellProperty =
        AvaloniaProperty.Register<SheetGridControl, CellAddress>(nameof(SelectedCell), new CellAddress(0, 0));

    public static readonly StyledProperty<CellAddress> SelectionEndProperty =
        AvaloniaProperty.Register<SheetGridControl, CellAddress>(nameof(SelectionEnd), new CellAddress(0, 0));

    public static readonly StyledProperty<int> GridVersionProperty =
        AvaloniaProperty.Register<SheetGridControl, int>(nameof(GridVersion));

    public static readonly StyledProperty<IBrush?> CanvasBackgroundProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(CanvasBackground));

    public static readonly StyledProperty<IBrush?> HeaderBackgroundProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(HeaderBackground));

    public static readonly StyledProperty<IBrush?> HeaderActiveBackgroundProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(HeaderActiveBackground));

    public static readonly StyledProperty<IBrush?> GridLineBrushProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(GridLineBrush));

    public static readonly StyledProperty<IBrush?> TextPrimaryBrushProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(TextPrimaryBrush));

    public static readonly StyledProperty<IBrush?> TextMutedBrushProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(TextMutedBrush));

    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(AccentBrush));

    public static readonly StyledProperty<IBrush?> ErrorBrushProperty =
        AvaloniaProperty.Register<SheetGridControl, IBrush?>(nameof(ErrorBrush));

    private double _scrollX;
    private double _scrollY;
    private bool _isSelectingRange;
    private DateTime _lastClickUtc;
    private CellAddress _lastClickCell = new(-1, -1);

    static SheetGridControl()
    {
        AffectsRender<SheetGridControl>(
            ModelProperty,
            SelectedCellProperty,
            SelectionEndProperty,
            GridVersionProperty,
            CanvasBackgroundProperty,
            HeaderBackgroundProperty,
            HeaderActiveBackgroundProperty,
            GridLineBrushProperty,
            TextPrimaryBrushProperty,
            TextMutedBrushProperty,
            AccentBrushProperty,
            ErrorBrushProperty);
    }

    public SheetGridControl()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public event EventHandler<CellAddress>? CellSelected;
    public event EventHandler<CellRange>? SelectionChanged;
    public event EventHandler<(CellAddress Cell, Rect Bounds, string? InitialChar)>? EditRequested;
    public event EventHandler<CellAddress>? ClearCellRequested;

    public SheetModel? Model { get => GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    public CellAddress SelectedCell { get => GetValue(SelectedCellProperty); set => SetValue(SelectedCellProperty, value); }
    public CellAddress SelectionEnd { get => GetValue(SelectionEndProperty); set => SetValue(SelectionEndProperty, value); }
    public int GridVersion { get => GetValue(GridVersionProperty); set => SetValue(GridVersionProperty, value); }
    public IBrush? CanvasBackground { get => GetValue(CanvasBackgroundProperty); set => SetValue(CanvasBackgroundProperty, value); }
    public IBrush? HeaderBackground { get => GetValue(HeaderBackgroundProperty); set => SetValue(HeaderBackgroundProperty, value); }
    public IBrush? HeaderActiveBackground { get => GetValue(HeaderActiveBackgroundProperty); set => SetValue(HeaderActiveBackgroundProperty, value); }
    public IBrush? GridLineBrush { get => GetValue(GridLineBrushProperty); set => SetValue(GridLineBrushProperty, value); }
    public IBrush? TextPrimaryBrush { get => GetValue(TextPrimaryBrushProperty); set => SetValue(TextPrimaryBrushProperty, value); }
    public IBrush? TextMutedBrush { get => GetValue(TextMutedBrushProperty); set => SetValue(TextMutedBrushProperty, value); }
    public IBrush? AccentBrush { get => GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public IBrush? ErrorBrush { get => GetValue(ErrorBrushProperty); set => SetValue(ErrorBrushProperty, value); }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public static double GetColumnWidth(int col) => col == 0 ? FirstColWidth : DefaultColWidth;

    public static double GetColumnLeft(int col) => col == 0 ? 0 : FirstColWidth + (col - 1) * DefaultColWidth;

    public static double TotalContentWidth => FirstColWidth + (TotalColumns - 1) * DefaultColWidth;
    public static double TotalContentHeight => TotalRows * RowHeight;

    public Rect GetCellScreenRect(CellAddress cell)
    {
        var x = RowHeaderWidth + GetColumnLeft(cell.Column) - _scrollX;
        var y = ColHeaderHeight + cell.Row * RowHeight - _scrollY;
        return new Rect(x, y, GetColumnWidth(cell.Column), RowHeight);
    }

    public void EnsureCellVisible(CellAddress cell)
    {
        var viewW = Math.Max(1, Bounds.Width - RowHeaderWidth);
        var viewH = Math.Max(1, Bounds.Height - ColHeaderHeight);
        var left = GetColumnLeft(cell.Column);
        var right = left + GetColumnWidth(cell.Column);
        var top = cell.Row * RowHeight;
        var bottom = top + RowHeight;

        if (left < _scrollX) _scrollX = left;
        else if (right > _scrollX + viewW) _scrollX = right - viewW;

        if (top < _scrollY) _scrollY = top;
        else if (bottom > _scrollY + viewH) _scrollY = bottom - viewH;

        ClampScroll();
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var pos = e.GetPosition(this);
        if (pos.X < RowHeaderWidth || pos.Y < ColHeaderHeight)
            return;

        var contentX = pos.X - RowHeaderWidth + _scrollX;
        var contentY = pos.Y - ColHeaderHeight + _scrollY;

        var col = contentX < FirstColWidth
            ? 0
            : 1 + (int)((contentX - FirstColWidth) / DefaultColWidth);
        var row = (int)(contentY / RowHeight);

        if (col < 0 || col >= TotalColumns || row < 0 || row >= TotalRows)
            return;

        var hit = new CellAddress(row, col);
        var now = DateTime.UtcNow;
        var isDouble = hit == _lastClickCell && (now - _lastClickUtc).TotalMilliseconds < 380;
        _lastClickCell = hit;
        _lastClickUtc = now;

        SelectedCell = hit;
        SelectionEnd = hit;
        _isSelectingRange = !isDouble;
        if (_isSelectingRange) e.Pointer.Capture(this);
        CellSelected?.Invoke(this, hit);
        SelectionChanged?.Invoke(this, new CellRange(hit, hit));
        e.Handled = true;

        if (isDouble)
            EditRequested?.Invoke(this, (hit, GetCellScreenRect(hit), null));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isSelectingRange) return;
        var pos = e.GetPosition(this);
        var contentX = Math.Max(0, pos.X - RowHeaderWidth + _scrollX);
        var contentY = Math.Max(0, pos.Y - ColHeaderHeight + _scrollY);
        var col = Math.Clamp(contentX < FirstColWidth ? 0 : 1 + (int)((contentX - FirstColWidth) / DefaultColWidth), 0, TotalColumns - 1);
        var row = Math.Clamp((int)(contentY / RowHeight), 0, TotalRows - 1);
        var end = new CellAddress(row, col);
        if (end != SelectionEnd)
        {
            SelectionEnd = end;
            SelectionChanged?.Invoke(this, new CellRange(SelectedCell, end));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isSelectingRange)
        {
            _isSelectingRange = false;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        const double step = 48;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            _scrollX -= e.Delta.Y * step;
        else
            _scrollY -= e.Delta.Y * step;

        _scrollX -= e.Delta.X * step;
        ClampScroll();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (ctrl) return;

        var cur = SelectedCell;
        CellAddress? next = e.Key switch
        {
            Key.Up => new CellAddress(Math.Max(0, cur.Row - 1), cur.Column),
            Key.Down => new CellAddress(Math.Min(TotalRows - 1, cur.Row + 1), cur.Column),
            Key.Left => new CellAddress(cur.Row, Math.Max(0, cur.Column - 1)),
            Key.Right => new CellAddress(cur.Row, Math.Min(TotalColumns - 1, cur.Column + 1)),
            Key.Tab when e.KeyModifiers.HasFlag(KeyModifiers.Shift) => new CellAddress(cur.Row, Math.Max(0, cur.Column - 1)),
            Key.Tab => new CellAddress(cur.Row, Math.Min(TotalColumns - 1, cur.Column + 1)),
            Key.Enter => new CellAddress(Math.Min(TotalRows - 1, cur.Row + 1), cur.Column),
            _ => null
        };

        if (next is { } target)
        {
            SelectedCell = target;
            SelectionEnd = target;
            EnsureCellVisible(target);
            CellSelected?.Invoke(this, target);
            SelectionChanged?.Invoke(this, new CellRange(target, target));
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2)
        {
            EditRequested?.Invoke(this, (cur, GetCellScreenRect(cur), null));
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Delete or Key.Back)
        {
            ClearCellRequested?.Invoke(this, cur);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
        {
            EditRequested?.Invoke(this, (SelectedCell, GetCellScreenRect(SelectedCell), e.Text));
            e.Handled = true;
        }
    }

    private void ClampScroll()
    {
        var maxX = Math.Max(0, TotalContentWidth - (Bounds.Width - RowHeaderWidth) + 40);
        var maxY = Math.Max(0, TotalContentHeight - (Bounds.Height - ColHeaderHeight) + 40);
        _scrollX = Math.Clamp(_scrollX, 0, maxX);
        _scrollY = Math.Clamp(_scrollY, 0, maxY);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= RowHeaderWidth || h <= ColHeaderHeight)
            return;

        var bg = CanvasBackground ?? Brushes.Black;
        var hdrBg = HeaderBackground ?? Brushes.DimGray;
        var hdrActive = HeaderActiveBackground ?? Brushes.DarkSlateBlue;
        var gridBrush = GridLineBrush ?? Brushes.Gray;
        var textPrimary = TextPrimaryBrush ?? Brushes.White;
        var textMuted = TextMutedBrush ?? Brushes.LightGray;
        var accent = AccentBrush ?? Brushes.DodgerBlue;
        var errorBrush = ErrorBrush ?? Brushes.Crimson;
        var gridPen = new Pen(gridBrush, 1.0);

        context.DrawRectangle(bg, null, new Rect(0, 0, w, h));

        var firstRow = Math.Max(0, (int)(_scrollY / RowHeight));
        var lastRow = Math.Min(TotalRows - 1, (int)((_scrollY + h - ColHeaderHeight) / RowHeight) + 1);
        var firstCol = _scrollX < FirstColWidth ? 0 : Math.Min(TotalColumns - 1, 1 + (int)((_scrollX - FirstColWidth) / DefaultColWidth));
        var lastCol = firstCol;
        while (lastCol + 1 < TotalColumns && RowHeaderWidth + GetColumnLeft(lastCol) - _scrollX < w)
            lastCol++;

        var typeface = new Typeface(FontFamily.Default);
        var boldTypeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

        // 1. Cells area (clipped below headers)
        using (context.PushClip(new Rect(RowHeaderWidth, ColHeaderHeight, w - RowHeaderWidth, h - ColHeaderHeight)))
        {
            // Subtle band for row 0 header row
            var row0Y = ColHeaderHeight - _scrollY;
            if (row0Y + RowHeight > ColHeaderHeight)
                context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, row0Y, w - RowHeaderWidth, RowHeight));

            // Horizontal gridlines
            for (var r = firstRow; r <= lastRow + 1; r++)
            {
                var y = Math.Floor(ColHeaderHeight + r * RowHeight - _scrollY) + 0.5;
                context.DrawLine(gridPen, new Point(RowHeaderWidth, y), new Point(w, y));
            }

            // Vertical gridlines
            for (var c = firstCol; c <= lastCol + 1 && c <= TotalColumns; c++)
            {
                var x = Math.Floor(RowHeaderWidth + (c == TotalColumns ? TotalContentWidth : GetColumnLeft(c)) - _scrollX) + 0.5;
                context.DrawLine(gridPen, new Point(x, ColHeaderHeight), new Point(x, h));
            }

            // Cell contents
            var model = Model;
            if (model is not null)
            {
                for (var r = firstRow; r <= lastRow; r++)
                {
                    var y = ColHeaderHeight + r * RowHeight - _scrollY;
                    for (var c = firstCol; c <= lastCol; c++)
                    {
                        var addr = new CellAddress(r, c);
                        var val = model.GetValue(addr);
                        var style = model.GetStyle(addr);
                        if (val.Kind == CellValueKind.Empty && style.FillColorHex is null) continue;

                        var x = RowHeaderWidth + GetColumnLeft(c) - _scrollX;
                        var cw = GetColumnWidth(c);
                        if (style.FillColorHex is not null && Color.TryParse(style.FillColorHex, out var fillCol))
                            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, fillCol.R, fillCol.G, fillCol.B)), null, new Rect(x, y, cw, RowHeight));
                        if (val.Kind == CellValueKind.Empty) continue;

                        var isHeaderRow = r == 0;
                        var isTotalRow = model.GetValue(new CellAddress(r, 0)).Text == "Total";
                        var brush = val.IsError
                            ? errorBrush
                            : (style.TextColorHex is not null && Color.TryParse(style.TextColorHex, out var tc) ? new SolidColorBrush(tc) : textPrimary);
                        var weight = (isHeaderRow || isTotalRow || val.IsError || style.Bold) ? FontWeight.SemiBold : FontWeight.Normal;
                        var fStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal;
                        var tf = new Typeface(FontFamily.Default, fStyle, weight);

                        var ft = new FormattedText(
                            val.FormatDisplay(style.NumberFormat),
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            tf,
                            12.5,
                            brush);

                        var textY = y + (RowHeight - ft.Height) / 2.0;
                        var align = style.Alignment ?? (val.IsNumber ? "right" : val.Kind == CellValueKind.Boolean ? "center" : "left");
                        var textX = align == "right"
                            ? x + cw - ft.Width - 10
                            : align == "center"
                                ? x + (cw - ft.Width) / 2.0
                                : x + 10;

                        // Allow long tip text in column A to overflow empty adjacent cells (Excel behavior)
                        var clipWidth = val.Kind == CellValueKind.Text && c + 1 < TotalColumns && model.GetValue(new CellAddress(r, c + 1)).Kind == CellValueKind.Empty
                            ? w - x
                            : cw - 4;

                        using (context.PushClip(new Rect(x + 2, y, Math.Max(0, clipWidth), RowHeight)))
                        {
                            context.DrawText(ft, new Point(textX, textY));
                        }
                    }
                }
            }

            // Multi-cell selection shading
            if (SelectedCell != SelectionEnd)
            {
                var r0 = Math.Min(SelectedCell.Row, SelectionEnd.Row);
                var r1 = Math.Max(SelectedCell.Row, SelectionEnd.Row);
                var c0 = Math.Min(SelectedCell.Column, SelectionEnd.Column);
                var c1 = Math.Max(SelectedCell.Column, SelectionEnd.Column);
                var topLeft = GetCellScreenRect(new CellAddress(r0, c0));
                var botRight = GetCellScreenRect(new CellAddress(r1, c1));
                var rangeRect = new Rect(topLeft.X, topLeft.Y, botRight.Right - topLeft.X, botRight.Bottom - topLeft.Y);
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(34, 79, 140, 255)), new Pen(accent, 1.2), rangeRect);
            }

            // Active cell selection highlight
            var selRect = GetCellScreenRect(SelectedCell);
            if (selRect.Right >= RowHeaderWidth && selRect.Bottom >= ColHeaderHeight && selRect.X <= w && selRect.Y <= h)
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(26, 79, 140, 255)), new Pen(accent, 2.0), selRect);
                // Corner fill handle
                context.DrawRectangle(accent, null, new Rect(selRect.Right - 4, selRect.Bottom - 4, 7, 7));
            }
        }

        // 2. Column headers (A, B, C...)
        context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, 0, w - RowHeaderWidth, ColHeaderHeight));
        using (context.PushClip(new Rect(RowHeaderWidth, 0, w - RowHeaderWidth, ColHeaderHeight)))
        {
            for (var c = firstCol; c <= lastCol; c++)
            {
                var x = RowHeaderWidth + GetColumnLeft(c) - _scrollX;
                var cw = GetColumnWidth(c);
                var isSelected = c == SelectedCell.Column;
                if (isSelected)
                    context.DrawRectangle(hdrActive, null, new Rect(x, 0, cw, ColHeaderHeight));

                var lineX = Math.Floor(x + cw) + 0.5;
                context.DrawLine(gridPen, new Point(lineX, 0), new Point(lineX, ColHeaderHeight));

                var ft = new FormattedText(
                    CellAddress.ColumnToLetters(c),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    isSelected ? boldTypeface : typeface,
                    11.5,
                    isSelected ? accent : textMuted);
                context.DrawText(ft, new Point(x + (cw - ft.Width) / 2.0, (ColHeaderHeight - ft.Height) / 2.0));
            }
        }
        context.DrawLine(gridPen, new Point(0, ColHeaderHeight - 0.5), new Point(w, ColHeaderHeight - 0.5));

        // 3. Row headers (1, 2, 3...)
        context.DrawRectangle(hdrBg, null, new Rect(0, ColHeaderHeight, RowHeaderWidth, h - ColHeaderHeight));
        using (context.PushClip(new Rect(0, ColHeaderHeight, RowHeaderWidth, h - ColHeaderHeight)))
        {
            for (var r = firstRow; r <= lastRow; r++)
            {
                var y = ColHeaderHeight + r * RowHeight - _scrollY;
                var isSelected = r == SelectedCell.Row;
                if (isSelected)
                    context.DrawRectangle(hdrActive, null, new Rect(0, y, RowHeaderWidth, RowHeight));

                var lineY = Math.Floor(y + RowHeight) + 0.5;
                context.DrawLine(gridPen, new Point(0, lineY), new Point(RowHeaderWidth, lineY));

                var ft = new FormattedText(
                    (r + 1).ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    isSelected ? boldTypeface : typeface,
                    11,
                    isSelected ? accent : textMuted);
                context.DrawText(ft, new Point((RowHeaderWidth - ft.Width) / 2.0, y + (RowHeight - ft.Height) / 2.0));
            }
        }
        context.DrawLine(gridPen, new Point(RowHeaderWidth - 0.5, 0), new Point(RowHeaderWidth - 0.5, h));

        // 4. Top-left corner square
        context.DrawRectangle(hdrBg, gridPen, new Rect(0, 0, RowHeaderWidth, ColHeaderHeight));
    }
}
