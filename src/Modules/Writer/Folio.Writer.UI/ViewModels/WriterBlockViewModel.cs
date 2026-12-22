using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Writer.Core.Models;

namespace Folio.Writer.UI.ViewModels;

public sealed partial class WriterTableCellViewModel : ObservableObject
{
    private readonly Action<int, int, string> _onValueChanged;
    private static readonly IBrush HeaderBg = new SolidColorBrush(Color.Parse("#F1F5F9"));
    private static readonly IBrush BodyBg = Brushes.Transparent;

    [ObservableProperty]
    private string _value;

    public WriterTableCellViewModel(int row, int column, string value, bool isHeader, Action<int, int, string> onValueChanged)
    {
        Row = row;
        Column = column;
        _value = value;
        IsHeader = isHeader;
        _onValueChanged = onValueChanged;
    }

    public int Row { get; }
    public int Column { get; }
    public bool IsHeader { get; }
    public FontWeight CellFontWeight => IsHeader ? FontWeight.SemiBold : FontWeight.Normal;
    public IBrush CellBackground => IsHeader ? HeaderBg : BodyBg;

    partial void OnValueChanged(string value) => _onValueChanged(Row, Column, value ?? string.Empty);
}

public sealed partial class WriterBlockViewModel : ObservableObject, IDisposable
{
    private readonly Action _onChanged;
    private bool _suppressNotify;

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRichPreview))]
    [NotifyPropertyChangedFor(nameof(ShowPlainEditor))]
    private bool _isActive;

    [ObservableProperty]
    private int _runsVersion;

    [ObservableProperty]
    private string _listMarker = string.Empty;

    [ObservableProperty]
    private double _lineSpacing = 1.45;

    public WriterBlockViewModel(WriterBlock model, double lineSpacing, Action onChanged)
    {
        Model = model;
        _text = model.Text;
        _lineSpacing = lineSpacing;
        _onChanged = onChanged;
        RebuildTableCells();
    }

    public WriterBlock Model { get; }
    public ObservableCollection<WriterTableCellViewModel> TableCells { get; } = [];

    public int ColumnCount => Model.TableRows.Count == 0 ? 1 : Math.Max(1, Model.TableRows.Max(r => r.Count));

    public bool IsDivider => Model.Kind == WriterBlockKind.Divider;
    public bool IsTable => Model.Kind == WriterBlockKind.Table;
    public bool IsImage => Model.Kind == WriterBlockKind.Image;
    public bool IsTextBlock => !IsDivider && !IsTable && !IsImage;
    public bool HasRichRuns => Model.HasRichRuns;
    public IReadOnlyList<WriterInlineRun> RichRuns => Model.Runs;
    public bool ShowRichPreview => IsTextBlock && HasRichRuns && !IsActive;
    public bool ShowPlainEditor => IsTextBlock && !ShowRichPreview;
    public bool IsListItem => Model.Kind is WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem;
    public bool IsQuote => Model.Kind == WriterBlockKind.Quote;
    public bool IsUnderlined => Model.Underline;
    public bool IsStruck => Model.Strikethrough;

    private Avalonia.Media.Imaging.Bitmap? _cachedBitmap;
    public Avalonia.Media.Imaging.Bitmap? ImageBitmap
    {
        get
        {
            if (!IsImage || Model.ImageBytes is not { Length: > 0 }) return null;
            if (_cachedBitmap is null)
            {
                try
                {
                    using var ms = new MemoryStream(Model.ImageBytes);
                    _cachedBitmap = new Avalonia.Media.Imaging.Bitmap(ms);
                }
                catch { return null; }
            }
            return _cachedBitmap;
        }
    }

    public FontFamily AvaloniaFontFamily => Model.FontFamily switch
    {
        "Georgia" => new FontFamily("Georgia, Times New Roman, serif"),
        "Times New Roman" => new FontFamily("Times New Roman, Georgia, serif"),
        "Consolas" => new FontFamily("Cascadia Code, Consolas, Menlo, monospace"),
        "Inter" => new FontFamily("Inter, Segoe UI, sans-serif"),
        _ => new FontFamily("Segoe UI, Inter, Arial, sans-serif")
    };

    public double DisplayFontSize => Math.Round(Model.FontSize * 1.24, 1);
    public double DisplayLineHeight => Math.Round(DisplayFontSize * LineSpacing, 1);
    public FontWeight AvaloniaFontWeight => Model.Bold ? FontWeight.Bold : FontWeight.Normal;
    public FontStyle AvaloniaFontStyle => Model.Italic ? FontStyle.Italic : FontStyle.Normal;

    public TextDecorationCollection? AvaloniaTextDecorations
    {
        get
        {
            if (!Model.Underline && !Model.Strikethrough) return null;
            var decs = new TextDecorationCollection();
            if (Model.Underline) decs.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
            if (Model.Strikethrough) decs.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
            return decs;
        }
    }

    public IBrush AvaloniaForeground
    {
        get
        {
            try { return new SolidColorBrush(Color.Parse(Model.TextColorHex)); }
            catch { return new SolidColorBrush(Color.Parse("#111827")); }
        }
    }

    public TextAlignment AvaloniaTextAlignment => Model.Alignment switch
    {
        WriterAlignment.Center => TextAlignment.Center,
        WriterAlignment.Right => TextAlignment.Right,
        _ => TextAlignment.Left
    };

    public Thickness BlockMargin => Model.Kind switch
    {
        WriterBlockKind.Title => new Thickness(0, 0, 0, 4),
        WriterBlockKind.Subtitle => new Thickness(0, 0, 0, 12),
        WriterBlockKind.Heading1 => new Thickness(0, 18, 0, 6),
        WriterBlockKind.Heading2 => new Thickness(0, 14, 0, 4),
        WriterBlockKind.Heading3 => new Thickness(0, 10, 0, 3),
        WriterBlockKind.Quote => new Thickness(0, 8, 0, 10),
        WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem => new Thickness(14, 1, 0, 3),
        WriterBlockKind.Divider => new Thickness(0, 10, 0, 12),
        WriterBlockKind.Table => new Thickness(0, 10, 0, 14),
        _ => new Thickness(0, 2, 0, 8)
    };

    public Thickness QuoteBorderThickness => IsQuote ? new Thickness(3, 0, 0, 0) : new Thickness(0);
    public Thickness QuotePadding => IsQuote ? new Thickness(14, 4, 4, 4) : new Thickness(0);

    public string Watermark => Model.Kind switch
    {
        WriterBlockKind.Title => "Document Title",
        WriterBlockKind.Subtitle => "Subtitle",
        WriterBlockKind.Heading1 => "Heading 1",
        WriterBlockKind.Heading2 => "Heading 2",
        WriterBlockKind.Heading3 => "Heading 3",
        WriterBlockKind.Quote => "Quote...",
        WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem => "List item",
        _ => "Start writing..."
    };

    partial void OnTextChanged(string value)
    {
        if (_suppressNotify) return;
        Model.Text = value ?? string.Empty;
        if (Model.HasRichRuns && string.Concat(Model.Runs.Select(r => r.Text)) != Model.Text)
        {
            Model.Runs.Clear();
            RunsVersion++;
            OnPropertyChanged(nameof(HasRichRuns));
            OnPropertyChanged(nameof(ShowRichPreview));
            OnPropertyChanged(nameof(ShowPlainEditor));
        }
        _onChanged();
    }

    partial void OnLineSpacingChanged(double value) => OnPropertyChanged(nameof(DisplayLineHeight));

    public void SetTextSilently(string value)
    {
        _suppressNotify = true;
        Text = value;
        Model.Text = value;
        _suppressNotify = false;
    }

    public void RebuildTableCells()
    {
        TableCells.Clear();
        if (Model.Kind != WriterBlockKind.Table)
        {
            OnPropertyChanged(nameof(ColumnCount));
            return;
        }

        var cols = Math.Max(1, Model.TableRows.Count > 0 ? Model.TableRows.Max(r => r.Count) : 3);
        foreach (var row in Model.TableRows)
        {
            while (row.Count < cols) row.Add(string.Empty);
        }

        for (var r = 0; r < Model.TableRows.Count; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                TableCells.Add(new WriterTableCellViewModel(r, c, Model.TableRows[r][c], r == 0, OnTableCellChanged));
            }
        }
        OnPropertyChanged(nameof(ColumnCount));
    }

    private void OnTableCellChanged(int row, int col, string val)
    {
        if (row < Model.TableRows.Count && col < Model.TableRows[row].Count)
        {
            Model.TableRows[row][col] = val;
            _onChanged();
        }
    }

    public void RefreshVisuals()
    {
        OnPropertyChanged(nameof(IsDivider));
        OnPropertyChanged(nameof(IsTable));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(IsTextBlock));
        OnPropertyChanged(nameof(IsListItem));
        OnPropertyChanged(nameof(IsQuote));
        OnPropertyChanged(nameof(IsUnderlined));
        OnPropertyChanged(nameof(IsStruck));
        RunsVersion++;
        OnPropertyChanged(nameof(HasRichRuns));
        OnPropertyChanged(nameof(RichRuns));
        OnPropertyChanged(nameof(ShowRichPreview));
        OnPropertyChanged(nameof(ShowPlainEditor));
        OnPropertyChanged(nameof(AvaloniaFontFamily));
        OnPropertyChanged(nameof(DisplayFontSize));
        OnPropertyChanged(nameof(DisplayLineHeight));
        OnPropertyChanged(nameof(AvaloniaFontWeight));
        OnPropertyChanged(nameof(AvaloniaFontStyle));
        OnPropertyChanged(nameof(AvaloniaTextDecorations));
        OnPropertyChanged(nameof(AvaloniaForeground));
        OnPropertyChanged(nameof(AvaloniaTextAlignment));
        OnPropertyChanged(nameof(BlockMargin));
        OnPropertyChanged(nameof(QuoteBorderThickness));
        OnPropertyChanged(nameof(QuotePadding));
        OnPropertyChanged(nameof(Watermark));
        OnPropertyChanged(nameof(ColumnCount));
    }

    public void Dispose()
    {
        _cachedBitmap?.Dispose();
        _cachedBitmap = null;
    }
}
