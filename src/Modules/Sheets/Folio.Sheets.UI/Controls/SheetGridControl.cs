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
/// Supports dynamic grid bounds past A-Z (AA..ZZ), working drag-to-AutoFill handle, row-collapsing AutoFilter,
/// styled frozen rows &amp; columns, AutoFit column dividers, row height resizing, header full-row/col selection,
/// Shift+Arrow range extension, Ctrl+Arrow jump, and in-cell Data Validation indicators.
/// </summary>
public sealed class SheetGridControl : Control, ICustomHitTest
{
    public const double RowHeaderWidth = 50;
    public const double ColHeaderHeight = 28;
    public const double DefaultRowHeight = 28;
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

    private readonly List<double> _colWidths = [];
    private readonly Dictionary<int, double> _rowHeights = [];
    private readonly Dictionary<int, double> _autoRowHeights = [];
    private int _totalRows = 1000;
    private int _totalColumns = 52; // A..AZ default, auto-expands dynamically

    private double _scrollX;
    private double _scrollY;
    private bool _isSelectingRange;
    private bool _isAutoFilling;
    private CellRange _autoFillTarget;
    private int _resizingCol = -1;
    private int _resizingRow = -1;
    private double _resizeStartCoord;
    private double _resizeStartSize;
    private DateTime _lastClickUtc;
    private CellAddress _lastClickCell = new(-1, -1);
    private DateTime _lastColEdgeClickUtc;
    private int _lastColEdgeIndex = -1;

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
        EnsureCapacity(_totalRows, _totalColumns);
        Focusable = true;
        ClipToBounds = true;
    }

    public int TotalRows => _totalRows;
    public int TotalColumns => _totalColumns;

    public event EventHandler<CellAddress>? CellSelected;
    public event EventHandler<CellRange>? SelectionChanged;
    public event EventHandler<(CellAddress Cell, Rect Bounds, string? InitialChar)>? EditRequested;
    public event EventHandler<CellRange>? ClearRangeRequested;
    public event EventHandler<(CellRange Source, CellRange Target)>? AutoFillRequested;
    public event EventHandler<CellAddress>? FormulaReferenceClicked;
    public event EventHandler? ScrollMetricsChanged;

    public double ScrollX => _scrollX;
    public double ScrollY => _scrollY;
    public double MaxScrollX => Math.Max(0, TotalContentWidth - Math.Max(100, Bounds.Width - RowHeaderWidth) + 40);
    public double MaxScrollY => Math.Max(0, TotalContentHeight - Math.Max(100, Bounds.Height - ColHeaderHeight) + 40);
    public double ViewportWidth => Math.Max(60, Bounds.Width - RowHeaderWidth);
    public double ViewportHeight => Math.Max(60, Bounds.Height - ColHeaderHeight);

    public void SetScrollOffset(double x, double y)
    {
        var nx = Math.Clamp(x, 0, MaxScrollX);
        var ny = Math.Clamp(y, 0, MaxScrollY);
        if (Math.Abs(nx - _scrollX) < 0.25 && Math.Abs(ny - _scrollY) < 0.25) return;
        _scrollX = nx;
        _scrollY = ny;
        InvalidateVisual();
    }

    public bool IsFormulaReferencePickMode { get; set; }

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

    private void EnsureCapacity(int rows, int cols)
    {
        if (rows > _totalRows) _totalRows = rows;
        if (cols > _totalColumns) _totalColumns = cols;
        while (_colWidths.Count < _totalColumns)
            _colWidths.Add(_colWidths.Count == 0 ? FirstColWidth : DefaultColWidth);
    }

    private void SyncCapacityFromModel()
    {
        if (Model is null) return;
        var (maxR, maxC) = Model.GetUsedBounds();
        if (maxR + 100 > _totalRows || maxC + 16 > _totalColumns)
            EnsureCapacity(Math.Max(_totalRows, maxR + 100), Math.Max(_totalColumns, maxC + 16));
    }

    public double GetColumnWidth(int col) => col >= 0 && col < _colWidths.Count ? _colWidths[col] : DefaultColWidth;
    public double GetRowHeight(int row)
    {
        if (_rowHeights.TryGetValue(row, out var manual)) return manual;
        if (_autoRowHeights.TryGetValue(row, out var auto)) return auto;
        return DefaultRowHeight;
    }

    private SheetModel? _cachedWrapModel;
    private int _cachedWrapVersion = -1;
    private int _colWidthVersion;

    private void RecomputeAutoWrapRowHeights()
    {
        var model = Model;
        if (ReferenceEquals(model, _cachedWrapModel) && GridVersion == _cachedWrapVersion && _colWidthVersion == _cachedColWidthVersion)
            return;

        _cachedWrapModel = model;
        _cachedWrapVersion = GridVersion;
        _cachedColWidthVersion = _colWidthVersion;
        _autoRowHeights.Clear();
        if (model is null) return;
        var tf = new Typeface(FontFamily.Default);
        foreach (var (addr, st) in model.GetAllStyles())
        {
            if (!st.WrapText || _rowHeights.ContainsKey(addr.Row)) continue;
            var txt = model.GetFormattedValue(addr);
            if (string.IsNullOrEmpty(txt)) continue;
            var cw = Math.Max(28, GetColumnWidth(addr.Column) - 16);
            var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 12.5, Brushes.White)
            {
                MaxTextWidth = cw
            };
            var needed = Math.Clamp(Math.Ceiling(ft.Height) + 10, DefaultRowHeight, 160);
            if (needed > DefaultRowHeight && (!_autoRowHeights.TryGetValue(addr.Row, out var cur) || needed > cur))
                _autoRowHeights[addr.Row] = needed;
        }
    }

    private int _cachedColWidthVersion = -1;

    private bool IsRowHidden(int row) => HiddenRows is { Count: > 0 } h && h.Contains(row);

    public double GetColumnLeft(int col)
    {
        double sum = 0;
        var lim = Math.Min(col, _colWidths.Count);
        for (var i = 0; i < lim; i++) sum += _colWidths[i];
        return sum;
    }

    private double GetRowTop(int row)
    {
        if (HiddenRows is null or { Count: 0 } && _rowHeights.Count == 0 && _autoRowHeights.Count == 0)
            return row * DefaultRowHeight;

        double y = 0;
        for (var r = 0; r < row && r < _totalRows; r++)
        {
            if (IsRowHidden(r)) continue;
            y += GetRowHeight(r);
        }
        return y;
    }

    public double TotalContentWidth
    {
        get
        {
            double sum = 0;
            for (var i = 0; i < _colWidths.Count; i++) sum += _colWidths[i];
            return sum;
        }
    }

    public double TotalContentHeight
    {
        get
        {
            if (HiddenRows is null or { Count: 0 } && _rowHeights.Count == 0)
                return _totalRows * DefaultRowHeight;
            var hiddenCount = HiddenRows?.Count ?? 0;
            double extra = 0;
            foreach (var (r, h) in _rowHeights)
            {
                if (!IsRowHidden(r)) extra += h - DefaultRowHeight;
            }
            return Math.Max(DefaultRowHeight, (_totalRows - hiddenCount) * DefaultRowHeight + extra);
        }
    }

    private int ColumnFromScreenX(double screenX)
    {
        var freezeCols = Math.Clamp(FreezeColumns, 0, _totalColumns);
        if (freezeCols > 0 && _scrollX > 0)
        {
            var freezeW = GetColumnLeft(freezeCols);
            if (screenX - RowHeaderWidth < freezeW)
                return ColumnFromContentX(screenX - RowHeaderWidth);
        }
        return ColumnFromContentX(screenX - RowHeaderWidth + _scrollX);
    }

    private int ColumnFromContentX(double contentX)
    {
        double acc = 0;
        for (var c = 0; c < _totalColumns; c++)
        {
            acc += GetColumnWidth(c);
            if (contentX < acc) return c;
        }
        return _totalColumns - 1;
    }

    private int RowFromScreenY(double screenY)
    {
        if (FreezeTopRow && !IsRowHidden(0) && screenY < ColHeaderHeight + GetRowHeight(0))
            return 0;

        var contentY = Math.Max(0, screenY - ColHeaderHeight + _scrollY);
        if (HiddenRows is null or { Count: 0 } && _rowHeights.Count == 0)
            return Math.Clamp((int)(contentY / DefaultRowHeight), 0, _totalRows - 1);

        double acc = 0;
        for (var r = 0; r < _totalRows; r++)
        {
            if (IsRowHidden(r)) continue;
            var rh = GetRowHeight(r);
            if (contentY < acc + rh) return r;
            acc += rh;
        }
        return _totalRows - 1;
    }

    private int HitTestColumnResizeEdge(Point pos)
    {
        if (pos.Y < 0 || pos.Y > ColHeaderHeight || pos.X < RowHeaderWidth) return -1;
        var freezeCols = Math.Clamp(FreezeColumns, 0, _totalColumns);
        double acc = 0;
        for (var c = 0; c < _totalColumns; c++)
        {
            acc += GetColumnWidth(c);
            var edgeScreenX = (c < freezeCols && _scrollX > 0)
                ? RowHeaderWidth + acc
                : RowHeaderWidth + acc - _scrollX;
            if (Math.Abs(pos.X - edgeScreenX) <= 5.0)
                return c;
        }
        return -1;
    }

    private int HitTestRowResizeEdge(Point pos)
    {
        if (pos.X < 0 || pos.X > RowHeaderWidth || pos.Y < ColHeaderHeight) return -1;
        var r = RowFromScreenY(pos.Y);
        var screenBottom = ColHeaderHeight + GetRowTop(r) + GetRowHeight(r) - _scrollY;
        if (FreezeTopRow && r == 0 && _scrollY > 0) screenBottom = ColHeaderHeight + GetRowHeight(0);
        return Math.Abs(pos.Y - screenBottom) <= 4.5 ? r : -1;
    }

    private bool HitTestFillHandle(Point pos)
    {
        var rect = GetSelectionScreenRect();
        var handle = new Rect(rect.Right - 6, rect.Bottom - 6, 12, 12);
        return handle.Contains(pos);
    }

    public Rect GetCellScreenRect(CellAddress cell)
    {
        var freezeCols = Math.Clamp(FreezeColumns, 0, _totalColumns);
        var x = (cell.Column < freezeCols && _scrollX > 0)
            ? RowHeaderWidth + GetColumnLeft(cell.Column)
            : RowHeaderWidth + GetColumnLeft(cell.Column) - _scrollX;
        var y = (FreezeTopRow && cell.Row == 0)
            ? ColHeaderHeight
            : ColHeaderHeight + GetRowTop(cell.Row) - _scrollY;
        return new Rect(x, y, GetColumnWidth(cell.Column), GetRowHeight(cell.Row));
    }

    private Rect GetSelectionScreenRect()
    {
        var norm = new CellRange(SelectedCell, SelectionEnd).Normalize();
        var tl = GetCellScreenRect(norm.Start);
        var br = GetCellScreenRect(norm.End);
        return new Rect(tl.X, tl.Y, Math.Max(tl.Width, br.Right - tl.X), Math.Max(tl.Height, br.Bottom - tl.Y));
    }

    public void EnsureCellVisible(CellAddress cell)
    {
        SyncCapacityFromModel();
        var viewW = Math.Max(1, Bounds.Width - RowHeaderWidth);
        var viewH = Math.Max(1, Bounds.Height - ColHeaderHeight);
        var left = GetColumnLeft(cell.Column);
        var right = left + GetColumnWidth(cell.Column);
        var top = GetRowTop(cell.Row);
        var bottom = top + GetRowHeight(cell.Row);

        if (left < _scrollX) _scrollX = left;
        else if (right > _scrollX + viewW) _scrollX = right - viewW;

        if (top < _scrollY) _scrollY = top;
        else if (bottom > _scrollY + viewH) _scrollY = bottom - viewH;

        ClampScroll();
        InvalidateVisual();
    }

    public void AutoFitColumn(int col)
    {
        if (Model is null || col < 0 || col >= _totalColumns) return;
        var (maxR, _) = Model.GetUsedBounds();
        var tf = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
        double maxW = 64;
        var limit = Math.Min(maxR, 300);
        for (var r = 0; r <= limit; r++)
        {
            var txt = Model.GetFormattedValue(new CellAddress(r, col));
            if (string.IsNullOrEmpty(txt)) continue;
            var ft = new FormattedText(txt, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 12.5, Brushes.White);
            if (ft.Width + 26 > maxW) maxW = ft.Width + 26;
        }
        _colWidths[col] = Math.Clamp(maxW, 64, 420);
        _colWidthVersion++;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed)
            return;

        SyncCapacityFromModel();
        var pos = e.GetPosition(this);

        // 1. Column divider resize or double-click AutoFit
        var resizeCol = HitTestColumnResizeEdge(pos);
        if (resizeCol >= 0)
        {
            var nowEdge = DateTime.UtcNow;
            if (resizeCol == _lastColEdgeIndex && (nowEdge - _lastColEdgeClickUtc).TotalMilliseconds < 380)
            {
                AutoFitColumn(resizeCol);
                _lastColEdgeIndex = -1;
                e.Handled = true;
                return;
            }
            _lastColEdgeIndex = resizeCol;
            _lastColEdgeClickUtc = nowEdge;
            _resizingCol = resizeCol;
            _resizeStartCoord = pos.X;
            _resizeStartSize = GetColumnWidth(resizeCol);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // 2. Row divider resize
        var resizeRow = HitTestRowResizeEdge(pos);
        if (resizeRow >= 0)
        {
            _resizingRow = resizeRow;
            _resizeStartCoord = pos.Y;
            _resizeStartSize = GetRowHeight(resizeRow);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // 3. Column header click -> select whole used column
        if (pos.Y < ColHeaderHeight && pos.X >= RowHeaderWidth)
        {
            var c = Math.Clamp(ColumnFromScreenX(pos.X), 0, _totalColumns - 1);
            var maxR = Math.Max(15, Model?.GetUsedBounds().MaxRow ?? 15);
            SelectedCell = new CellAddress(0, c);
            SelectionEnd = new CellAddress(maxR, c);
            CellSelected?.Invoke(this, SelectedCell);
            SelectionChanged?.Invoke(this, new CellRange(SelectedCell, SelectionEnd));
            e.Handled = true;
            return;
        }

        // 4. Row header click -> select whole used row
        if (pos.X < RowHeaderWidth && pos.Y >= ColHeaderHeight)
        {
            var r = Math.Clamp(RowFromScreenY(pos.Y), 0, _totalRows - 1);
            var maxC = Math.Max(8, Model?.GetUsedBounds().MaxCol ?? 8);
            SelectedCell = new CellAddress(r, 0);
            SelectionEnd = new CellAddress(r, maxC);
            CellSelected?.Invoke(this, SelectedCell);
            SelectionChanged?.Invoke(this, new CellRange(SelectedCell, SelectionEnd));
            e.Handled = true;
            return;
        }

        if (pos.X < RowHeaderWidth || pos.Y < ColHeaderHeight)
            return;

        // 5. Drag-to-AutoFill handle hit test
        if (!IsFormulaReferencePickMode && HitTestFillHandle(pos))
        {
            _isAutoFilling = true;
            _autoFillTarget = new CellRange(SelectedCell, SelectionEnd).Normalize();
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        var col = Math.Clamp(ColumnFromScreenX(pos.X), 0, _totalColumns - 1);
        var row = Math.Clamp(RowFromScreenY(pos.Y), 0, _totalRows - 1);
        var hit = new CellAddress(row, col);

        // Point-and-click formula cell reference insertion!
        if (IsFormulaReferencePickMode)
        {
            FormulaReferenceClicked?.Invoke(this, hit);
            e.Handled = true;
            return;
        }

        var now = DateTime.UtcNow;
        var isDouble = hit == _lastClickCell && (now - _lastClickUtc).TotalMilliseconds < 380;
        _lastClickCell = hit;
        _lastClickUtc = now;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            SelectionEnd = hit;
            SelectionChanged?.Invoke(this, new CellRange(SelectedCell, hit));
            e.Handled = true;
            return;
        }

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
            _colWidths[_resizingCol] = Math.Clamp(_resizeStartSize + (pos.X - _resizeStartCoord), 44, 480);
            _colWidthVersion++;
            InvalidateVisual();
            return;
        }

        if (_resizingRow >= 0)
        {
            _rowHeights[_resizingRow] = Math.Clamp(_resizeStartSize + (pos.Y - _resizeStartCoord), 20, 180);
            InvalidateVisual();
            return;
        }

        if (_isAutoFilling)
        {
            var col = Math.Clamp(ColumnFromScreenX(pos.X), 0, _totalColumns - 1);
            var row = Math.Clamp(RowFromScreenY(pos.Y), 0, _totalRows - 1);
            var src = new CellRange(SelectedCell, SelectionEnd).Normalize();
            var dRow = row > src.End.Row ? row - src.End.Row : (row < src.Start.Row ? src.Start.Row - row : 0);
            var dCol = col > src.End.Column ? col - src.End.Column : (col < src.Start.Column ? src.Start.Column - col : 0);

            _autoFillTarget = dRow >= dCol
                ? new CellRange(new CellAddress(Math.Min(src.Start.Row, row), src.Start.Column), new CellAddress(Math.Max(src.End.Row, row), src.End.Column))
                : new CellRange(new CellAddress(src.Start.Row, Math.Min(src.Start.Column, col)), new CellAddress(src.End.Row, Math.Max(src.End.Column, col)));
            InvalidateVisual();
            return;
        }

        if (!_isSelectingRange)
        {
            if (HitTestColumnResizeEdge(pos) >= 0)
                Cursor = new Cursor(StandardCursorType.SizeWestEast);
            else if (HitTestRowResizeEdge(pos) >= 0)
                Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
            else if (HitTestFillHandle(pos))
                Cursor = new Cursor(StandardCursorType.Cross);
            else
                Cursor = Cursor.Default;
            return;
        }

        var sc = Math.Clamp(ColumnFromScreenX(pos.X), 0, _totalColumns - 1);
        var sr = Math.Clamp(RowFromScreenY(pos.Y), 0, _totalRows - 1);
        var end = new CellAddress(sr, sc);
        if (end != SelectionEnd)
        {
            SelectionEnd = end;
            SelectionChanged?.Invoke(this, new CellRange(SelectedCell, end));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_resizingCol >= 0) { _resizingCol = -1; e.Pointer.Capture(null); return; }
        if (_resizingRow >= 0) { _resizingRow = -1; e.Pointer.Capture(null); return; }
        if (_isAutoFilling)
        {
            _isAutoFilling = false;
            e.Pointer.Capture(null);
            var src = new CellRange(SelectedCell, SelectionEnd).Normalize();
            var dst = _autoFillTarget.Normalize();
            if (dst != src)
            {
                AutoFillRequested?.Invoke(this, (src, dst));
                SelectedCell = dst.Start;
                SelectionEnd = dst.End;
                SelectionChanged?.Invoke(this, dst);
            }
            InvalidateVisual();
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

    private CellAddress JumpEdge(CellAddress start, int dr, int dc)
    {
        if (Model is null) return start;
        var r = start.Row;
        var c = start.Column;
        var hasVal = !string.IsNullOrEmpty(Model.GetRaw(start));
        var (maxR, maxC) = Model.GetUsedBounds();
        var limR = Math.Max(maxR, r);
        var limC = Math.Max(maxC, c);

        int nr = r + dr, nc = c + dc;
        if (nr < 0 || nr >= _totalRows || nc < 0 || nc >= _totalColumns) return start;
        var nextHasVal = !string.IsNullOrEmpty(Model.GetRaw(new CellAddress(nr, nc)));

        if (hasVal && nextHasVal)
        {
            while (nr + dr >= 0 && nr + dr <= limR && nc + dc >= 0 && nc + dc <= limC &&
                   !string.IsNullOrEmpty(Model.GetRaw(new CellAddress(nr + dr, nc + dc))))
            {
                nr += dr;
                nc += dc;
            }
            return new CellAddress(nr, nc);
        }
        else
        {
            while (nr >= 0 && nr <= limR && nc >= 0 && nc <= limC &&
                   string.IsNullOrEmpty(Model.GetRaw(new CellAddress(nr, nc))))
            {
                nr += dr;
                nc += dc;
            }
            return new CellAddress(Math.Clamp(nr, 0, Math.Max(0, limR)), Math.Clamp(nc, 0, Math.Max(0, limC)));
        }
    }

    private int NextVisibleRow(int fromRow, int dir)
    {
        var r = fromRow + dir;
        while (r >= 0 && r < _totalRows && IsRowHidden(r)) r += dir;
        return Math.Clamp(r, 0, _totalRows - 1);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            var anchor = shift ? SelectionEnd : SelectedCell;
            var jumped = e.Key switch
            {
                Key.Up => JumpEdge(anchor, -1, 0),
                Key.Down => JumpEdge(anchor, 1, 0),
                Key.Left => JumpEdge(anchor, 0, -1),
                Key.Right => JumpEdge(anchor, 0, 1),
                _ => anchor
            };
            if (shift)
            {
                SelectionEnd = jumped;
                EnsureCellVisible(jumped);
                SelectionChanged?.Invoke(this, new CellRange(SelectedCell, jumped));
            }
            else
            {
                SelectedCell = jumped;
                SelectionEnd = jumped;
                EnsureCellVisible(jumped);
                CellSelected?.Invoke(this, jumped);
                SelectionChanged?.Invoke(this, new CellRange(jumped, jumped));
            }
            e.Handled = true;
            return;
        }

        if (ctrl) return;

        var cur = shift ? SelectionEnd : SelectedCell;
        CellAddress? next = e.Key switch
        {
            Key.Up => new CellAddress(NextVisibleRow(cur.Row, -1), cur.Column),
            Key.Down => new CellAddress(NextVisibleRow(cur.Row, +1), cur.Column),
            Key.Left => new CellAddress(cur.Row, Math.Max(0, cur.Column - 1)),
            Key.Right => new CellAddress(cur.Row, Math.Min(_totalColumns - 1, cur.Column + 1)),
            Key.Tab when shift => new CellAddress(SelectedCell.Row, Math.Max(0, SelectedCell.Column - 1)),
            Key.Tab => new CellAddress(SelectedCell.Row, Math.Min(_totalColumns - 1, SelectedCell.Column + 1)),
            Key.Enter => new CellAddress(NextVisibleRow(SelectedCell.Row, +1), SelectedCell.Column),
            _ => null
        };

        if (next is { } target)
        {
            if (shift && e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
            {
                SelectionEnd = target;
                EnsureCellVisible(target);
                SelectionChanged?.Invoke(this, new CellRange(SelectedCell, target));
            }
            else
            {
                SelectedCell = target;
                SelectionEnd = target;
                EnsureCellVisible(target);
                CellSelected?.Invoke(this, target);
                SelectionChanged?.Invoke(this, new CellRange(target, target));
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2)
        {
            EditRequested?.Invoke(this, (SelectedCell, GetCellScreenRect(SelectedCell), null));
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Delete or Key.Back)
        {
            ClearRangeRequested?.Invoke(this, new CellRange(SelectedCell, SelectionEnd).Normalize());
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

    private bool _scrollMetricsPostPending;
    private double _lastMaxX = -1, _lastMaxY = -1, _lastVw = -1, _lastVh = -1, _lastSx = -1, _lastSy = -1;

    private void NotifyScrollMetricsDeferred()
    {
        var maxX = MaxScrollX;
        var maxY = MaxScrollY;
        var vw = ViewportWidth;
        var vh = ViewportHeight;
        if (Math.Abs(maxX - _lastMaxX) < 0.5 && Math.Abs(maxY - _lastMaxY) < 0.5 &&
            Math.Abs(vw - _lastVw) < 0.5 && Math.Abs(vh - _lastVh) < 0.5 &&
            Math.Abs(_scrollX - _lastSx) < 0.5 && Math.Abs(_scrollY - _lastSy) < 0.5)
            return;

        _lastMaxX = maxX; _lastMaxY = maxY; _lastVw = vw; _lastVh = vh; _lastSx = _scrollX; _lastSy = _scrollY;
        if (_scrollMetricsPostPending) return;
        _scrollMetricsPostPending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _scrollMetricsPostPending = false;
            ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void ClampScroll()
    {
        var maxX = Math.Max(0, TotalContentWidth - (Bounds.Width - RowHeaderWidth) + 40);
        var maxY = Math.Max(0, TotalContentHeight - (Bounds.Height - ColHeaderHeight) + 40);
        _scrollX = Math.Clamp(_scrollX, 0, maxX);
        _scrollY = Math.Clamp(_scrollY, 0, maxY);
        NotifyScrollMetricsDeferred();
    }

    public override void Render(DrawingContext context)
    {
        SyncCapacityFromModel();
        RecomputeAutoWrapRowHeights();
        NotifyScrollMetricsDeferred();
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

        // Build list of visible rows on screen (collapsing hidden AutoFilter rows!)
        var visibleScreenRows = new List<(int Row, double Y, double Height, bool HasHiddenGapAbove)>();
        {
            double accY = 0;
            var prevRow = -1;
            for (var r = 0; r < _totalRows; r++)
            {
                if (IsRowHidden(r)) continue;
                var rh = GetRowHeight(r);
                var sy = ColHeaderHeight + accY - _scrollY;
                if (sy + rh >= ColHeaderHeight && sy <= h)
                    visibleScreenRows.Add((r, sy, rh, prevRow >= 0 && r > prevRow + 1));
                accY += rh;
                prevRow = r;
                if (sy > h) break;
            }
        }

        var firstCol = Math.Clamp(ColumnFromContentX(_scrollX), 0, _totalColumns - 1);
        var lastCol = firstCol;
        while (lastCol + 1 < _totalColumns && RowHeaderWidth + GetColumnLeft(lastCol) - _scrollX < w)
            lastCol++;

        var freezeCols = Math.Clamp(FreezeColumns, 0, _totalColumns);
        var typeface = new Typeface(FontFamily.Default);
        var boldTypeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
        var model = Model;

        // Precompute ColorScale / DataBar / IconSet min/max
        var scaleBounds = new Dictionary<ConditionalFormatRule, (double Min, double Max)>();
        if (model is not null)
        {
            foreach (var rule in model.ConditionalFormats)
            {
                if (rule.Kind is not (ConditionalFormatKind.ColorScale or ConditionalFormatKind.DataBar or ConditionalFormatKind.IconSet)) continue;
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
        }

        void DrawSingleCell(int r, int c, double x, double y, double rowH)
        {
            if (model is null) return;
            var addr = new CellAddress(r, c);
            double mergeW = GetColumnWidth(c);
            double mergeH = rowH;
            var isMergedAnchor = false;
            if (model.TryGetMergedRange(addr, out var mr))
            {
                if (mr.Start != addr) return;
                isMergedAnchor = true;
                mergeW = 0;
                for (var mc = mr.Start.Column; mc <= mr.End.Column && mc < _totalColumns; mc++)
                    mergeW += GetColumnWidth(mc);
                mergeH = 0;
                for (var mrRow = mr.Start.Row; mrRow <= mr.End.Row && mrRow < _totalRows; mrRow++)
                    if (!IsRowHidden(mrRow)) mergeH += GetRowHeight(mrRow);
            }

            var val = model.GetValue(addr);
            var style = model.GetStyle(addr);
            var hasValidation = model.GetValidationOptions(addr) is { Count: > 0 };
            var hasNote = !string.IsNullOrEmpty(model.GetNote(addr));
            var sparkline = model.GetSparkline(addr);

            IBrush? condFill = null;
            IBrush? condText = null;
            (double Fraction, Color BarColor)? dataBar = null;
            (string Glyph, Color GlyphColor)? iconGlyph = null;
            if (model.ConditionalFormats.Count > 0)
            {
                var disp = val.FormatDisplay(style.NumberFormat, style.DecimalPlaces);
                foreach (var rule in model.ConditionalFormats)
                {
                    if (!rule.Contains(addr)) continue;
                    if (rule.Kind == ConditionalFormatKind.LessThan && val.IsNumber && val.Number < rule.Threshold)
                    {
                        if (Color.TryParse(rule.FillHex, out var cf)) condFill = new SolidColorBrush(Color.FromArgb(78, cf.R, cf.G, cf.B));
                        if (rule.TextHex is not null && Color.TryParse(rule.TextHex, out var ct)) condText = new SolidColorBrush(ct);
                    }
                    else if (rule.Kind == ConditionalFormatKind.GreaterThan && val.IsNumber && val.Number > rule.Threshold)
                    {
                        if (Color.TryParse(rule.FillHex, out var cf)) condFill = new SolidColorBrush(Color.FromArgb(78, cf.R, cf.G, cf.B));
                        if (rule.TextHex is not null && Color.TryParse(rule.TextHex, out var ct)) condText = new SolidColorBrush(ct);
                    }
                    else if (rule.Kind == ConditionalFormatKind.Equal && val.IsNumber && Math.Abs(val.Number - rule.Threshold) < 1e-9)
                    {
                        if (Color.TryParse(rule.FillHex, out var cf)) condFill = new SolidColorBrush(Color.FromArgb(78, cf.R, cf.G, cf.B));
                        if (rule.TextHex is not null && Color.TryParse(rule.TextHex, out var ct)) condText = new SolidColorBrush(ct);
                    }
                    else if (rule.Kind == ConditionalFormatKind.TextContains && !string.IsNullOrEmpty(rule.TextCriteria) &&
                             disp.Contains(rule.TextCriteria, StringComparison.OrdinalIgnoreCase))
                    {
                        if (Color.TryParse(rule.FillHex, out var cf)) condFill = new SolidColorBrush(Color.FromArgb(78, cf.R, cf.G, cf.B));
                        if (rule.TextHex is not null && Color.TryParse(rule.TextHex, out var ct)) condText = new SolidColorBrush(ct);
                    }
                    else if (rule.Kind == ConditionalFormatKind.ColorScale && val.IsNumber && scaleBounds.TryGetValue(rule, out var mm))
                    {
                        var t = Math.Abs(mm.Max - mm.Min) < 1e-9 ? 0.5 : Math.Clamp((val.Number - mm.Min) / (mm.Max - mm.Min), 0, 1);
                        var rr = (byte)(239 + (16 - 239) * t);
                        var gg = (byte)(68 + (185 - 68) * t);
                        var bb = (byte)(68 + (129 - 68) * t);
                        condFill = new SolidColorBrush(Color.FromArgb(68, rr, gg, bb));
                    }
                    else if (rule.Kind == ConditionalFormatKind.DataBar && val.IsNumber && scaleBounds.TryGetValue(rule, out var dbMm))
                    {
                        var denom = Math.Max(1e-9, dbMm.Max - Math.Min(0, dbMm.Min));
                        var frac = Math.Clamp((val.Number - Math.Min(0, dbMm.Min)) / denom, 0.04, 1.0);
                        var bc = Color.TryParse(rule.FillHex, out var parsed) ? parsed : Color.Parse("#4F8CFF");
                        dataBar = (frac, bc);
                    }
                    else if (rule.Kind == ConditionalFormatKind.IconSet && val.IsNumber && scaleBounds.TryGetValue(rule, out var icMm))
                    {
                        var t = Math.Abs(icMm.Max - icMm.Min) < 1e-9 ? 0.5 : Math.Clamp((val.Number - icMm.Min) / (icMm.Max - icMm.Min), 0, 1);
                        iconGlyph = t >= 0.66
                            ? ("▲", Color.Parse("#10B981"))
                            : t >= 0.33
                                ? ("▶", Color.Parse("#F59E0B"))
                                : ("▼", Color.Parse("#EF4444"));
                    }
                }
            }

            if (val.Kind == CellValueKind.Empty && style.FillColorHex is null && condFill is null && !style.HasAnyBorder && !isMergedAnchor && !hasValidation && !hasNote && sparkline is null)
                return;

            var cw = mergeW;
            if (isMergedAnchor)
                context.DrawRectangle(bg, gridPen, new Rect(x, y, cw, mergeH));
            if (condFill is not null)
                context.DrawRectangle(condFill, null, new Rect(x, y, cw, mergeH));
            else if (style.FillColorHex is not null && Color.TryParse(style.FillColorHex, out var fillCol))
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, fillCol.R, fillCol.G, fillCol.B)), null, new Rect(x, y, cw, mergeH));

            // In-Cell Data Bar
            if (dataBar is { } db)
            {
                var barW = Math.Max(4, (cw - 6) * db.Fraction);
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(105, db.BarColor.R, db.BarColor.G, db.BarColor.B)), null,
                    new Rect(x + 3, y + 3, barW, Math.Max(4, mergeH - 6)), 2, 2);
            }

            // In-Cell Icon Set (▲ / ▶ / ▼)
            if (iconGlyph is { } ig)
            {
                var ift = new FormattedText(ig.Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10, new SolidColorBrush(ig.GlyphColor));
                context.DrawText(ift, new Point(x + 5, y + (mergeH - ift.Height) / 2.0));
            }

            // In-Cell Sparkline (Line / Column / WinLoss)
            if (sparkline is not null)
            {
                var pts = model.EvaluateSparklineValues(sparkline);
                if (pts.Count >= 2)
                {
                    var spCol = Color.TryParse(sparkline.ColorHex, out var sc) ? sc : Color.Parse("#4F8CFF");
                    var spRect = new Rect(x + 5, y + 4, Math.Max(10, cw - 10), Math.Max(6, mergeH - 8));
                    var mn = pts.Min();
                    var mx = pts.Max();
                    var span = Math.Max(1e-6, mx - mn);

                    if (sparkline.Kind == SparklineKind.Column || sparkline.Kind == SparklineKind.WinLoss)
                    {
                        var bw = Math.Max(2, (spRect.Width - pts.Count) / pts.Count);
                        var midY = spRect.Y + spRect.Height / 2.0;
                        for (var si = 0; si < pts.Count; si++)
                        {
                            var bx = spRect.X + si * (bw + 1);
                            if (sparkline.Kind == SparklineKind.WinLoss)
                            {
                                var pos = pts[si] >= 0;
                                var bh = spRect.Height * 0.42;
                                context.DrawRectangle(new SolidColorBrush(pos ? Color.Parse("#10B981") : Color.Parse("#EF4444")), null,
                                    new Rect(bx, pos ? midY - bh : midY + 1, bw, bh));
                            }
                            else
                            {
                                var frac = Math.Clamp((pts[si] - Math.Min(0, mn)) / Math.Max(1e-6, mx - Math.Min(0, mn)), 0.08, 1.0);
                                var bh = Math.Max(2, spRect.Height * frac);
                                context.DrawRectangle(new SolidColorBrush(spCol), null, new Rect(bx, spRect.Bottom - bh, bw, bh));
                            }
                        }
                    }
                    else
                    {
                        var spPen = new Pen(new SolidColorBrush(spCol), 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                        Point? prev = null;
                        for (var si = 0; si < pts.Count; si++)
                        {
                            var px = spRect.X + (si / (double)(pts.Count - 1)) * spRect.Width;
                            var py = spRect.Bottom - ((pts[si] - mn) / span) * spRect.Height;
                            var pt = new Point(px, py);
                            if (prev is { } pp) context.DrawLine(spPen, pp, pt);
                            prev = pt;
                        }
                    }
                }
            }

            // Per-Edge Cell Borders (Top/Right/Bottom/Left) + Legacy BorderStyle
            if (style.HasAnyBorder)
            {
                var bBrush = !string.IsNullOrWhiteSpace(style.BorderColorHex) && Color.TryParse(style.BorderColorHex, out var bCol)
                    ? new SolidColorBrush(bCol)
                    : textMuted;
                void DrawEdge(string? edgeKind, Point a, Point b, bool isHorizontal)
                {
                    if (string.IsNullOrEmpty(edgeKind)) return;
                    var thick = edgeKind == "medium" ? 2.2 : 1.2;
                    var p = new Pen(bBrush, thick);
                    if (edgeKind == "double")
                    {
                        var off = isHorizontal ? new Vector(0, -2.5) : new Vector(-2.5, 0);
                        context.DrawLine(p, a + off, b + off);
                        context.DrawLine(p, a, b);
                    }
                    else
                    {
                        context.DrawLine(p, a, b);
                    }
                }

                if (style.BorderTop is not null || style.BorderRight is not null || style.BorderBottom is not null || style.BorderLeft is not null)
                {
                    DrawEdge(style.BorderTop, new Point(x, y + 0.5), new Point(x + cw, y + 0.5), true);
                    DrawEdge(style.BorderBottom, new Point(x, y + mergeH - 1), new Point(x + cw, y + mergeH - 1), true);
                    DrawEdge(style.BorderLeft, new Point(x + 0.5, y), new Point(x + 0.5, y + mergeH), false);
                    DrawEdge(style.BorderRight, new Point(x + cw - 1, y), new Point(x + cw - 1, y + mergeH), false);
                }
                else if (style.BorderStyle == "box")
                {
                    context.DrawRectangle(null, new Pen(bBrush, 1.2), new Rect(x + 0.5, y + 0.5, cw - 1, mergeH - 1));
                }
                else if (style.BorderStyle == "bottom")
                {
                    context.DrawLine(new Pen(bBrush, 1.2), new Point(x, y + mergeH - 1), new Point(x + cw, y + mergeH - 1));
                }
                else if (style.BorderStyle == "double")
                {
                    DrawEdge("double", new Point(x, y + mergeH - 1), new Point(x + cw, y + mergeH - 1), true);
                }
            }

            // Validation dropdown indicator
            if (hasValidation)
            {
                var chev = new FormattedText("▾", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10, accent);
                context.DrawText(chev, new Point(x + cw - 14, y + (mergeH - chev.Height) / 2.0));
            }

            // Excel-style red Note corner triangle indicator
            if (hasNote)
            {
                var tri = new StreamGeometry();
                using (var gc = tri.Open())
                {
                    gc.BeginFigure(new Point(x + cw - 7, y + 1), true);
                    gc.LineTo(new Point(x + cw - 1, y + 1));
                    gc.LineTo(new Point(x + cw - 1, y + 7));
                    gc.EndFigure(true);
                }
                context.DrawGeometry(new SolidColorBrush(Color.FromRgb(239, 68, 68)), null, tri);
            }

            if (val.Kind == CellValueKind.Empty) return;

            var isHeaderRow = r == 0;
            var isTotalRow = model.GetValue(new CellAddress(r, 0)).Text == "Total";
            var brush = val.IsError
                ? errorBrush
                : condText ?? (style.TextColorHex is not null && Color.TryParse(style.TextColorHex, out var tc) ? new SolidColorBrush(tc) : textPrimary);
            var weight = (isHeaderRow || isTotalRow || val.IsError || style.Bold) ? FontWeight.SemiBold : FontWeight.Normal;
            var fStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal;
            var tf = new Typeface(FontFamily.Default, fStyle, weight);

            var ft = new FormattedText(
                val.FormatDisplay(style.NumberFormat, style.DecimalPlaces),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                tf,
                12.5,
                brush);
            if (style.WrapText) ft.MaxTextWidth = Math.Max(20, cw - 16);

            var textY = y + (mergeH - ft.Height) / 2.0;
            var align = style.Alignment ?? (val.IsNumber ? "right" : val.Kind == CellValueKind.Boolean ? "center" : "left");
            var rightPad = hasValidation ? 18 : 10;
            var textX = align == "right"
                ? x + cw - ft.Width - rightPad
                : align == "center"
                    ? x + (cw - ft.Width) / 2.0
                    : x + 10;

            var clipWidth = val.Kind == CellValueKind.Text && !style.WrapText && c + 1 < _totalColumns && model.GetValue(new CellAddress(r, c + 1)).Kind == CellValueKind.Empty
                ? w - x
                : cw - 4;

            using (context.PushClip(new Rect(x + 2, y, Math.Max(0, clipWidth), mergeH)))
            {
                context.DrawText(ft, new Point(textX, textY));
                if (style.Underline)
                    context.DrawLine(new Pen(brush, 1.0), new Point(textX, textY + ft.Height - 1), new Point(textX + ft.Width, textY + ft.Height - 1));
            }
        }

        // 1. Cells area
        using (context.PushClip(new Rect(RowHeaderWidth, ColHeaderHeight, w - RowHeaderWidth, h - ColHeaderHeight)))
        {
            var row0H = GetRowHeight(0);
            var row0Y = ColHeaderHeight - _scrollY;
            if (!IsRowHidden(0) && row0Y + row0H > ColHeaderHeight)
                context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, row0Y, w - RowHeaderWidth, row0H));

            // Horizontal gridlines along visible collapsed rows
            foreach (var (r, sy, rh, hasGap) in visibleScreenRows)
            {
                var lineY = Math.Floor(sy + rh) + 0.5;
                context.DrawLine(gridPen, new Point(RowHeaderWidth, lineY), new Point(w, lineY));
                if (hasGap)
                    context.DrawLine(new Pen(accent, 1.5), new Point(RowHeaderWidth, Math.Floor(sy) + 0.5), new Point(w, Math.Floor(sy) + 0.5));
            }

            // Vertical gridlines
            for (var c = firstCol; c <= lastCol + 1 && c <= _totalColumns; c++)
            {
                var x = Math.Floor(RowHeaderWidth + (c == _totalColumns ? TotalContentWidth : GetColumnLeft(c)) - _scrollX) + 0.5;
                context.DrawLine(gridPen, new Point(x, ColHeaderHeight), new Point(x, h));
            }

            // Main scrollable cells
            if (model is not null)
            {
                foreach (var (r, sy, rh, _) in visibleScreenRows)
                {
                    if (FreezeTopRow && r == 0 && _scrollY > 0) continue;
                    for (var c = firstCol; c <= lastCol; c++)
                    {
                        var x = RowHeaderWidth + GetColumnLeft(c) - _scrollX;
                        DrawSingleCell(r, c, x, sy, rh);
                    }
                }

                // Styled Frozen Columns
                if (freezeCols > 0 && _scrollX > 0)
                {
                    var freezeW = GetColumnLeft(freezeCols);
                    context.DrawRectangle(bg, null, new Rect(RowHeaderWidth, ColHeaderHeight, freezeW, h - ColHeaderHeight));
                    using (context.PushClip(new Rect(RowHeaderWidth, ColHeaderHeight, freezeW, h - ColHeaderHeight)))
                    {
                        foreach (var (r, sy, rh, _) in visibleScreenRows)
                        {
                            if (FreezeTopRow && r == 0 && _scrollY > 0) continue;
                            if (r == 0)
                                context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, sy, freezeW, rh));
                            context.DrawLine(gridPen, new Point(RowHeaderWidth, Math.Floor(sy + rh) + 0.5), new Point(RowHeaderWidth + freezeW, Math.Floor(sy + rh) + 0.5));
                            for (var c = 0; c < freezeCols; c++)
                            {
                                var fx = RowHeaderWidth + GetColumnLeft(c);
                                DrawSingleCell(r, c, fx, sy, rh);
                            }
                        }
                        for (var c = 0; c < freezeCols; c++)
                        {
                            var fx = Math.Floor(RowHeaderWidth + GetColumnLeft(c + 1)) + 0.5;
                            context.DrawLine(gridPen, new Point(fx, ColHeaderHeight), new Point(fx, h));
                        }
                    }
                    context.DrawLine(new Pen(accent, 1.6), new Point(RowHeaderWidth + freezeW, ColHeaderHeight), new Point(RowHeaderWidth + freezeW, h));
                }

                // Frozen Top Row
                if (FreezeTopRow && _scrollY > 0 && !IsRowHidden(0))
                {
                    context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, ColHeaderHeight, w - RowHeaderWidth, row0H));
                    for (var c = firstCol; c <= lastCol; c++)
                    {
                        var x = RowHeaderWidth + GetColumnLeft(c) - _scrollX;
                        context.DrawLine(gridPen, new Point(Math.Floor(x + GetColumnWidth(c)) + 0.5, ColHeaderHeight), new Point(Math.Floor(x + GetColumnWidth(c)) + 0.5, ColHeaderHeight + row0H));
                        DrawSingleCell(0, c, x, ColHeaderHeight, row0H);
                    }
                    if (freezeCols > 0 && _scrollX > 0)
                    {
                        var freezeW = GetColumnLeft(freezeCols);
                        context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, ColHeaderHeight, freezeW, row0H));
                        for (var c = 0; c < freezeCols; c++)
                            DrawSingleCell(0, c, RowHeaderWidth + GetColumnLeft(c), ColHeaderHeight, row0H);
                        context.DrawLine(new Pen(accent, 1.6), new Point(RowHeaderWidth + freezeW, ColHeaderHeight), new Point(RowHeaderWidth + freezeW, ColHeaderHeight + row0H));
                    }
                    context.DrawLine(new Pen(accent, 1.6), new Point(RowHeaderWidth, ColHeaderHeight + row0H), new Point(w, ColHeaderHeight + row0H));
                }
            }

            // Multi-cell selection shading
            var selectionRect = GetSelectionScreenRect();
            if (SelectedCell != SelectionEnd)
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(34, 79, 140, 255)), new Pen(accent, 1.4), selectionRect);
            }

            // Active cell highlight + interactive AutoFill handle
            var selRect = GetCellScreenRect(SelectedCell);
            if (selRect.Right >= RowHeaderWidth && selRect.Bottom >= ColHeaderHeight && selRect.X <= w && selRect.Y <= h)
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(24, 79, 140, 255)), new Pen(accent, 2.0), selRect);
                context.DrawRectangle(accent, null, new Rect(selectionRect.Right - 4, selectionRect.Bottom - 4, 8, 8));
            }

            // Dashed AutoFill drag target preview
            if (_isAutoFilling)
            {
                var norm = _autoFillTarget.Normalize();
                var tl = GetCellScreenRect(norm.Start);
                var br = GetCellScreenRect(norm.End);
                var fillRect = new Rect(tl.X, tl.Y, Math.Max(tl.Width, br.Right - tl.X), Math.Max(tl.Height, br.Bottom - tl.Y));
                var dashPen = new Pen(accent, 1.8, new DashStyle([4, 3], 0));
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(22, 79, 140, 255)), dashPen, fillRect);
            }
        }

        // 2. Column headers (A..Z, AA..AZ...)
        context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, 0, w - RowHeaderWidth, ColHeaderHeight));
        using (context.PushClip(new Rect(RowHeaderWidth, 0, w - RowHeaderWidth, ColHeaderHeight)))
        {
            var cMin = Math.Min(SelectedCell.Column, SelectionEnd.Column);
            var cMax = Math.Max(SelectedCell.Column, SelectionEnd.Column);
            void DrawColHdr(int c, double x)
            {
                var cw = GetColumnWidth(c);
                var isSelected = c >= cMin && c <= cMax;
                if (isSelected) context.DrawRectangle(hdrActive, null, new Rect(x, 0, cw, ColHeaderHeight));
                var lineX = Math.Floor(x + cw) + 0.5;
                context.DrawLine(gridPen, new Point(lineX, 0), new Point(lineX, ColHeaderHeight));
                var ft = new FormattedText(CellAddress.ColumnToLetters(c), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    isSelected ? boldTypeface : typeface, 11.5, isSelected ? accent : textMuted);
                context.DrawText(ft, new Point(x + (cw - ft.Width) / 2.0, (ColHeaderHeight - ft.Height) / 2.0));
            }
            for (var c = firstCol; c <= lastCol; c++)
                DrawColHdr(c, RowHeaderWidth + GetColumnLeft(c) - _scrollX);
            if (freezeCols > 0 && _scrollX > 0)
            {
                context.DrawRectangle(hdrBg, null, new Rect(RowHeaderWidth, 0, GetColumnLeft(freezeCols), ColHeaderHeight));
                for (var c = 0; c < freezeCols; c++) DrawColHdr(c, RowHeaderWidth + GetColumnLeft(c));
                context.DrawLine(new Pen(accent, 1.6), new Point(RowHeaderWidth + GetColumnLeft(freezeCols), 0), new Point(RowHeaderWidth + GetColumnLeft(freezeCols), ColHeaderHeight));
            }
        }
        context.DrawLine(gridPen, new Point(0, ColHeaderHeight - 0.5), new Point(w, ColHeaderHeight - 0.5));

        // 3. Row headers (matching collapsed visible rows!)
        context.DrawRectangle(hdrBg, null, new Rect(0, ColHeaderHeight, RowHeaderWidth, h - ColHeaderHeight));
        using (context.PushClip(new Rect(0, ColHeaderHeight, RowHeaderWidth, h - ColHeaderHeight)))
        {
            var rMin = Math.Min(SelectedCell.Row, SelectionEnd.Row);
            var rMax = Math.Max(SelectedCell.Row, SelectionEnd.Row);
            foreach (var (r, sy, rh, hasGap) in visibleScreenRows)
            {
                if (FreezeTopRow && r == 0 && _scrollY > 0) continue;
                var isSelected = r >= rMin && r <= rMax;
                if (isSelected) context.DrawRectangle(hdrActive, null, new Rect(0, sy, RowHeaderWidth, rh));
                context.DrawLine(gridPen, new Point(0, Math.Floor(sy + rh) + 0.5), new Point(RowHeaderWidth, Math.Floor(sy + rh) + 0.5));
                if (hasGap) context.DrawLine(new Pen(accent, 1.5), new Point(0, Math.Floor(sy) + 0.5), new Point(RowHeaderWidth, Math.Floor(sy) + 0.5));
                var ft = new FormattedText((r + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    isSelected ? boldTypeface : typeface, 11, isSelected ? accent : textMuted);
                context.DrawText(ft, new Point((RowHeaderWidth - ft.Width) / 2.0, sy + (rh - ft.Height) / 2.0));
            }
            if (FreezeTopRow && _scrollY > 0 && !IsRowHidden(0))
            {
                var r0H = GetRowHeight(0);
                context.DrawRectangle(hdrBg, null, new Rect(0, ColHeaderHeight, RowHeaderWidth, r0H));
                var ft = new FormattedText("1", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, boldTypeface, 11, accent);
                context.DrawText(ft, new Point((RowHeaderWidth - ft.Width) / 2.0, ColHeaderHeight + (r0H - ft.Height) / 2.0));
                context.DrawLine(new Pen(accent, 1.6), new Point(0, ColHeaderHeight + r0H), new Point(RowHeaderWidth, ColHeaderHeight + r0H));
            }
        }
        context.DrawLine(gridPen, new Point(RowHeaderWidth - 0.5, 0), new Point(RowHeaderWidth - 0.5, h));

        // 4. Top-left corner square
        context.DrawRectangle(hdrBg, gridPen, new Rect(0, 0, RowHeaderWidth, ColHeaderHeight));
    }
}
