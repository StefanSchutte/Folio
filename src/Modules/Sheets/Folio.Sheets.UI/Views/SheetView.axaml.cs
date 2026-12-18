using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Sheets.Core.Models;
using Folio.Sheets.UI.ViewModels;

namespace Folio.Sheets.UI.Views;

public partial class SheetView : UserControl
{
    private CellAddress _editingCell;
    private bool _isInlineEditing;

    public SheetView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => GridControl.Focus(), DispatcherPriority.Loaded);
    }

    private SheetViewModel? ViewModel => DataContext as SheetViewModel;

    private void OnGridCellSelected(object? sender, CellAddress cell)
    {
        if (_isInlineEditing)
            CommitInlineEdit();
        ViewModel?.SelectCell(cell);
    }

    private void OnGridEditRequested(object? sender, (CellAddress Cell, Rect Bounds, string? InitialChar) args)
    {
        if (ViewModel is null) return;
        _editingCell = args.Cell;
        _isInlineEditing = true;

        Canvas.SetLeft(InlineEditor, args.Bounds.X);
        Canvas.SetTop(InlineEditor, args.Bounds.Y);
        InlineEditor.Width = Math.Max(args.Bounds.Width, 120);
        InlineEditor.Height = args.Bounds.Height;
        InlineEditor.Text = args.InitialChar ?? ViewModel.Model.GetRaw(args.Cell);
        InlineEditor.IsVisible = true;

        Dispatcher.UIThread.Post(() =>
        {
            InlineEditor.Focus();
            InlineEditor.CaretIndex = InlineEditor.Text?.Length ?? 0;
        });
    }

    private void OnGridClearCellRequested(object? sender, CellAddress cell)
    {
        ViewModel?.CommitCellEdit(cell, string.Empty);
    }

    private void OnInlineEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitInlineEdit();
            var next = new CellAddress(Math.Min(499, _editingCell.Row + 1), _editingCell.Column);
            ViewModel?.SelectCell(next);
            GridControl.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            CommitInlineEdit();
            var next = new CellAddress(_editingCell.Row, Math.Min(25, _editingCell.Column + 1));
            ViewModel?.SelectCell(next);
            GridControl.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelInlineEdit();
            GridControl.Focus();
            e.Handled = true;
        }
    }

    private void OnInlineEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_isInlineEditing)
            CommitInlineEdit();
    }

    private void CommitInlineEdit()
    {
        if (!_isInlineEditing) return;
        _isInlineEditing = false;
        var text = InlineEditor.Text ?? string.Empty;
        InlineEditor.IsVisible = false;
        ViewModel?.CommitCellEdit(_editingCell, text);
    }

    private void CancelInlineEdit()
    {
        _isInlineEditing = false;
        InlineEditor.IsVisible = false;
    }

    private void OnFormulaBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.Key == Key.Enter)
        {
            ViewModel.CommitFormulaBar();
            GridControl.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CancelFormulaBar();
            GridControl.Focus();
            e.Handled = true;
        }
    }
}
