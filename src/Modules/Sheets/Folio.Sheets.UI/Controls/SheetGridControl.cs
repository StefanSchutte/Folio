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

    public static readonly StyledProperty<bool> FreezeTopRowProperty =
        AvaloniaProperty.Register<SheetGridControl, bool>(nameof(FreezeTopRow));

    public static readonly StyledProperty<int> FreezeColumnsProperty =
        AvaloniaProperty.Register<SheetGridControl, int>(nameof(FreezeColumns));

    public static readonly StyledProperty<IReadOnlySet<int>?> HiddenRowsProperty =
        AvaloniaProperty.Register<SheetGridControl, IReadOnlySet<int>?>(nameof(HiddenRows));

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

    private readonly double[] _colWidths;
    private double _scrollX;
    private double _scrollY;
    private bool _isSelectingRange;
    private int _resizingCol = -1;
    private double _resizeStartX;
    private double _resizeStartWidth;
    private DateTime _lastClickUtc;
    private CellAddress _lastClickCell = new(-1, -1);

    static SheetGridControl()
    {
        AffectsRender<SheetGridControl>(
            ModelProperty,
            SelectedCellProperty,
            SelectionEndProperty,
            GridVersionProperty,
            FreezeTopRowProperty,
            FreezeColumnsProperty,
            HiddenRowsProperty,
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
        _colWidths = new double[TotalColumns];
        _colWidths[0] = FirstColWidth;
        for (var i = 1; i < TotalColumns; i++) _colWidths[i] = DefaultColWidth;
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
    public bool FreezeTopRow { get => GetValue(FreezeTopRowProperty); set => SetValue(FreezeTopRowProperty, value); }
    public int FreezeColumns { get => GetValue(FreezeColumnsProperty); set => SetValue(FreezeColumnsProperty, value); }
    public IReadOnlySet<int>? HiddenRows { get => GetValue(HiddenRowsProperty); set => SetValue(HiddenRowsProperty, value); }
    public IBrush? CanvasBackground { get => GetValue(CanvasBackgroundProperty); set => SetValue(CanvasBackgroundProperty, value); }
    public IBrush? HeaderBackground { get => GetValue(HeaderBackgroundProperty); set => SetValue(HeaderBackgroundProperty, value); }
    public IBrush? HeaderActiveBackground { get => GetValue(HeaderActiveBackgroundProperty); set => SetValue(HeaderActiveBackgroundProperty, value); }
    public IBrush? GridLineBrush { get => GetValue(GridLineBrushProperty); set => SetValue(GridLineBrushProperty, value); }
    public IBrush? TextPrimaryBrush { get => GetValue(TextPrimaryBrushProperty); set => SetValue(TextPrimaryBrushProperty, value); }
    public IBrush? TextMutedBrush { get => GetValue(TextMutedBrushProperty); set => SetValue(TextMutedBrushProperty, value); }
    public IBrush? AccentBrush { get => GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public IBrush? ErrorBrush { get => GetValue(ErrorBrushProperty); set => SetValue(ErrorBrushProperty, value); }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public double GetColumnWidth(int col) => col >= 0 && col < TotalColumns ? _colWidths[col] : DefaultColWidth;

    public double GetColumnLeft(int col)
    {
        double sum = 0;
        var lim = Math.Min(col, TotalColumns);
        for (var i = 0; i < lim; i++) sum += _colWidths[i];
        return sum;
    }

    public double TotalContentWidth
    {
        get
        {
            double sum = 0;
            for (var i = 0; i < TotalColumns; i++) sum += _colWidths[i];
            return sum;
        }
    }

    public static double TotalContentHeight => TotalRows * RowHeight;

    private int ColumnFromContentX(double contentX)
    {
        double acc = 0;
        for (var c = 0; c < TotalColumns; c++)
        {
            acc += _colWidths[c];
            if (contentX < acc) return c;
        }
        return TotalColumns - 1;
    }

    private int HitTestColumnResizeEdge(Point pos)
    {
        if (pos.Y < 0 || pos.Y > ColHeaderHeight || pos.X < RowHeaderWidth) return -1;
        var contentX = pos.X - RowHeaderWidth + _scrollX;
        double acc = 0;
        for (var c = 0; c < TotalColumns; c++)
        {
            acc += _colWidths[c];
            if (Math.Abs(contentX - acc) <= 5.0)
                return c;
        }
        return -1;
    }

    public Rect GetCellScreenRect(CellAddress cell)
    {
        var x = RowHeaderWidth + GetColumnLeft(cell.Column) - _scrollX;
        var y = (FreezeTopRow && cell.Row == 0)
            ? ColHeaderHeight
            : ColHeaderHeight + cell.Row * RowHeight - _scrollY;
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
        var resizeCol = HitTestColumnResizeEdge(pos);
        if (resizeCol >= 0)
        {
            _resizingCol = resizeCol;
            _resizeStartX = pos.X;
            _resizeStartWidth = _colWidths[resizeCol];
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (pos.X < RowHeaderWidth || pos.Y < ColHeaderHeight)
            return;

        var contentX = pos.X - RowHeaderWidth + _scrollX;
        var col = ColumnFromContentX(contentX);
        var row = (FreezeTopRow && pos.Y < ColHeaderHeight + RowHeight)
            ? 0
            : (int)((pos.Y - ColHeaderHeight + _scrollY) / RowHeight);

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
        var pos = e.GetPosition(this);
        if (_resizingCol >= 0)
        {
            _colWidths[_resizingCol] = Math.Clamp(_resizeStartWidth + (pos.X - _resizeStartX), 44, 480);
            InvalidateVisual();
            return;
        }

        if (!_isSelectingRange)
        {
            Cursor = HitTestColumnResizeEdge(pos) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
            return;
        }

        var contentX = Math.Max(0, pos.X - RowHeaderWidth + _scrollX);
        var contentY = Math.Max(0, pos.Y - ColHeaderHeight + _scrollY);
        var col = Math.Clamp(ColumnFromContentX(contentX), 0, TotalColumns - 1);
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
        if (_resizingCol >= 0)
        {
            _resizingCol = -1;
            e.Pointer.Capture(null);
            return;
        }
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
        var firstCol = Math.Clamp(ColumnFromContentX(_scrollX), 0, TotalColumns - 1);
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
                // Precompute min/max for any ColorScale conditional formatting rules
                var scaleBounds = new Dictionary<ConditionalFormatRule, (double Min, double Max)>();
                foreach (var rule in model.ConditionalFormats)
                {
                    if (rule.Kind != ConditionalFormatKind.ColorScale) continue;
                    double mn = double.MaxValue, mx = double.MinValue;
                    foreach (var cell in rule.Range.Expand())
                    {
                        var cv = model.GetValue(cell);
                        if (cv.IsNumber)
                        {
                            if (cv.Number < mn) mn = cv.Number;
                            if (cv.Number > mx) mx = cv.Number;
                        }
                    }
                    if (mn <= mx) scaleBounds[rule] = (mn, mx);
                }

                void DrawCellRow(int r, double y)
                {
                    for (var c = firstCol; c <= lastCol; c++)
                    {
                        var addr = new CellAddress(r, c);
                        double mergeW = GetColumnWidth(c);
                        double mergeH = RowHeight;
                        var isMergedAnchor = false;
                        if (model.TryGetMergedRange(addr, out var mr))
                        {
                            if (mr.Start != addr) continue; // Interior covered cell
                            isMergedAnchor = true;
                            mergeW = 0;
                            for (var mc = mr.Start.Column; mc <= mr.End.Column && mc < TotalColumns; mc++)
                                mergeW += GetColumnWidth(mc);
                            mergeH = (mr.End.Row - mr.Start.Row + 1) * RowHeight;
                        }

                        var val = model.GetValue(addr);
                        var style = model.GetStyle(addr);

                        IBrush? condFill = null;
                        IBrush? condText = null;
                        if (val.IsNumber && model.ConditionalFormats.Count > 0)
                        {
                            foreach (var rule in model.ConditionalFormats)
                            {
                                if (!rule.Contains(addr)) continue;
                                if (rule.Kind == ConditionalFormatKind.LessThan && val.Number < rule.Threshold)
                                {
                                    if (Color.TryParse(rule.FillHex, out var cf)) condFill = new SolidColorBrush(Color.FromArgb(78, cf.R, cf.G, cf.B));
                                    if (rule.TextHex is not null && Color.TryParse(rule.TextHex, out var ct)) condText = new SolidColorBrush(ct);
                                }
                                else if (rule.Kind == ConditionalFormatKind.GreaterThan && val.Number > rule.Threshold)
                                {
                                    if (Color.TryParse(rule.FillHex, out var cf)) condFill = new SolidColorBrush(Color.FromArgb(78, cf.R, cf.G, cf.B));
                                    if (rule.TextHex is not null && Color.TryParse(rule.TextHex, out var ct)) condText = new SolidColorBrush(ct);
                                }
                                else if (rule.Kind == ConditionalFormatKind.ColorScale && scaleBounds.TryGetValue(rule, out var mm))
                                {
                                    var t = Math.Abs(mm.Max - mm.Min) < 1e-9 ? 0.5 : Math.Clamp((val.Number - mm.Min) / (mm.Max - mm.Min), 0, 1);
                                    var rr = (byte)(239 + (16 - 239) * t);
                                    var gg = (byte)(68 + (185 - 68) * t);
                                    var bb = (byte)(68 + (129 - 68) * t);
                                    condFill = new SolidColorBrush(Color.FromArgb(68, rr, gg, bb));
                                }
                            }
                        }

                        if (val.Kind == CellValueKind.Empty && style.FillColorHex is null && condFill is null && style.BorderStyle is null && !isMergedAnchor) continue;

                        var x = RowHeaderWidth + GetColumnLeft(c) - _scrollX;
                        var cw = mergeW;
                        if (isMergedAnchor)
                            context.DrawRectangle(bg, gridPen, new Rect(x, y, cw, mergeH));
                        if (condFill is not null)
                            context.DrawRectangle(condFill, null, new Rect(x, y, cw, mergeH));
                        else if (style.FillColorHex is not null && Color.TryParse(style.FillColorHex, out var fillCol))
                            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, fillCol.R, fillCol.G, fillCol.B)), null, new Rect(x, y, cw, mergeH));

                        if (style.BorderStyle is not null)
                        {
                            var bPen = new Pen(textMuted, 1.2);
                            if (style.BorderStyle == "box")
                                context.DrawRectangle(null, bPen, new Rect(x + 0.5, y + 0.5, cw - 1, mergeH - 1));
                            else if (style.BorderStyle == "bottom")
                                context.DrawLine(bPen, new Point(x, y + mergeH - 1), new Point(x + cw, y + mergeH - 1));
                            else if (style.BorderStyle == "double")
                            {
                                context.DrawLine(bPen, new Point(x, y + mergeH - 3.5), new Point(x + cw, y + mergeH - 3.5));
                                context.DrawLine(bPen, new Point(x, y + mergeH - 1), new Point(x + cw, y + mergeH - 1));
                            }
                        }

                        if (val.Kind == CellValueKind.Empty) continue;

                        var isHeaderRow = r == 0;
                        var isTotalRow = model.GetValue(new CellAddress(r, 0)).Text == "Total";
                        var brush = val.IsError
                            ? errorBrush
                            : condText ?? (style.TextColorHex is not null && Color.TryParse(style.TextColorHex, out var tc) ? new SolidColorBrush(tc) : textPrimary);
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

                        var clipWidth = val.Kind == CellValueKind.Text && c + 1 < TotalColumns && model.GetValue(new CellAddress(r, c + 1)).Kind == CellValueKind.Empty
                            ? w - x
                            : cw - 4;

                        using (context.PushClip(new Rect(x + 2, y, Math.Max(0, clipWidth), RowHeight)))
                        {
                            context.DrawText(ft, new Point(textX, textY));
                        }
                    }
                }

                var hidden = HiddenRows;
                for (var r = firstRow; r <= lastRow; r++)
                {
                    if (FreezeTopRow && r == 0 && _scrollY > 0) continue;
                    var y = ColHeaderHeight + r * RowHeight - _scrollY;
                    if (hidden is not null && hidden.Contains(r))
                    {
                        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(20, 148, 163, 184)), null, new Rect(RowHeaderWidth, y, w - RowHeaderWidth, RowHeight));
                        continue;
                    }
                    DrawCellRow(r, y);
                }

                if (FreezeColumns > 0 && _scrollX > 0)
                {
                    var freezeW = GetColumnLeft(Math.Min(FreezeColumns, TotalColumns));
                    context.DrawRectangle(bg, null, new Rect(RowHeaderWidth, ColHeaderHeight, freezeW, h - ColHeaderHeight));
                    for (var c = 0; c < Math.Min(FreezeColumns, TotalColumns); c++)
                    {
                        var fx = RowHeaderWidth + GetColumnLeft(c);
                        var fcw = GetColumnWidth(c);
                        context.DrawLine(gridPen, new Point(fx + fcw, ColHeaderHeight), new Point(fx + fcw, h));
                        for (var r = firstRow; r <= lastRow; r++)
                        {
                            if (hidden is not null && hidden.Contains(r)) continue;
                            var fy = (FreezeTopRow && r == 0 && _scrollY > 0) ? ColHeaderHeight : ColHeaderHeight + r * RowHeight - _scrollY;
                            var fv = model.GetValue(new CellAddress(r, c));
                            if (fv.Kind == CellValueKind.Empty) continue;
                            var ft = new FormattedText(fv.FormatDisplay(model.GetStyle(new CellAddress(r, c)).NumberFormat), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, r == 0 ? boldTypeface : typeface, 12.5, textPrimary);
                            using (context.PushClip(new Rect(fx + 2, fy, Math.Max(0, fcw - 4), RowHeight)))
                                context.DrawText(ft, new Point(fx + 10, fy + (RowHeight - ft.Height) / 2.0));
                        }
                    }
                    context.DrawLine(new Pen(accent, 1.5), new Point(RowHeaderWidth + freezeW, ColHeaderHeight), new Point(RowHeaderWidth + freezeW, h));
                }

                if (FreezeTopRow && _scrollY > 0)
                {
                    context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, ColHeaderHeight, w - RowHeaderWidth, RowHeight));
                    for (var c = firstCol; c <= lastCol + 1 && c <= TotalColumns; c++)
                    {
                        var x = Math.Floor(RowHeaderWidth + (c == TotalColumns ? TotalContentWidth : GetColumnLeft(c)) - _scrollX) + 0.5;
                        context.DrawLine(gridPen, new Point(x, ColHeaderHeight), new Point(x, ColHeaderHeight + RowHeight));
                    }
                    DrawCellRow(0, ColHeaderHeight);
                    context.DrawLine(new Pen(accent, 1.5), new Point(RowHeaderWidth, ColHeaderHeight + RowHeight), new Point(w, ColHeaderHeight + RowHeight));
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
