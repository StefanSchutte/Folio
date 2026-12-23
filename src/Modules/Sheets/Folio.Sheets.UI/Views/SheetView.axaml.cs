using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Sheets.Core.Models;
using Folio.Sheets.UI.ViewModels;

namespace Folio.Sheets.UI.Views;

public partial class SheetView : UserControl
{
    private CellAddress _editingCell;
    private bool _isInlineEditing;
    private SheetViewModel? _wiredVm;

    public SheetView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            WireVm(ViewModel);
            Dispatcher.UIThread.Post(() => GridControl.Focus(), DispatcherPriority.Loaded);
        };
        DetachedFromVisualTree += (_, _) => UnwireVm();
        DataContextChanged += (_, _) =>
        {
            UnwireVm();
            WireVm(ViewModel);
        };
    }

    private void WireVm(SheetViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_wiredVm, vm)) return;
        _wiredVm = vm;
        _wiredVm.FocusFindRequested += OnFocusFindRequested;
    }

    private void UnwireVm()
    {
        if (_wiredVm is null) return;
        _wiredVm.FocusFindRequested -= OnFocusFindRequested;
        _wiredVm = null;
    }

    private void OnFocusFindRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => { SheetFindBox.Focus(); SheetFindBox.SelectAll(); });
    }

    private void OnFindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ViewModel?.FindNext(); e.Handled = true; }
        else if (e.Key == Key.Escape) { ViewModel?.CloseFind(); GridControl.Focus(); e.Handled = true; }
    }

    private SheetViewModel? ViewModel => DataContext as SheetViewModel;

    private void OnGridCellSelected(object? sender, CellAddress cell)
    {
        if (_isInlineEditing)
            CommitInlineEdit();
        ViewModel?.SelectCell(cell);
    }

    private void OnGridSelectionChanged(object? sender, CellRange range)
    {
        ViewModel?.UpdateSelection(range);
    }

    private void OnGridAutoFillRequested(object? sender, (CellRange Source, CellRange Target) args)
    {
        ViewModel?.ApplyAutoFill(args.Source, args.Target);
    }

    private void OnGridFormulaReferenceClicked(object? sender, CellAddress cell)
    {
        if (ViewModel is null) return;
        ViewModel.AppendFormulaReference(cell);
        Dispatcher.UIThread.Post(() =>
        {
            FormulaBox.Focus();
            FormulaBox.CaretIndex = FormulaBox.Text?.Length ?? 0;
        });
    }

    private void OnFormulaBoxGotFocus(object? sender, GotFocusEventArgs e)
    {
        GridControl.IsFormulaReferencePickMode = FormulaBox.Text?.StartsWith('=') == true;
    }

    private void OnFormulaBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!FormulaBox.IsFocused)
                GridControl.IsFormulaReferencePickMode = false;
        }, DispatcherPriority.Background);
    }

    private async void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null || _isInlineEditing) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl) return;

        switch (e.Key)
        {
            case Key.F or Key.H:
                ViewModel.OpenFind();
                e.Handled = true;
                return;
            case Key.B:
                ViewModel.ToggleBold();
                e.Handled = true;
                return;
            case Key.I:
                ViewModel.ToggleItalic();
                e.Handled = true;
                return;
            case Key.U:
                ViewModel.ToggleUnderline();
                e.Handled = true;
                return;
            case Key.E:
                ViewModel.RunFlashFill();
                e.Handled = true;
                return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;

        if (e.Key == Key.C)
        {
            e.Handled = true;
            try { await clipboard.SetTextAsync(ViewModel.BuildCopyTsv()); } catch { /* ignore */ }
        }
        else if (e.Key == Key.X)
        {
            e.Handled = true;
            try
            {
                await clipboard.SetTextAsync(ViewModel.BuildCopyTsv());
                ViewModel.ClearSelectedCells();
            }
            catch { /* ignore */ }
        }
        else if (e.Key == Key.V)
        {
            e.Handled = true;
            try
            {
                var text = await clipboard.TryGetTextAsync();
                if (!string.IsNullOrEmpty(text))
                    ViewModel.PasteTsv(text);
            }
            catch { /* ignore */ }
        }
    }

    private void OnSheetTabClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: int idx })
            ViewModel.SelectSheetTab(idx);
    }

    private void OnDataMenuClicked(object? sender, RoutedEventArgs e)
    {
        ViewModel?.PrepareColumnFilter();
    }

    private void OnFormulaSuggestionClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string fn })
        {
            if (_isInlineEditing)
            {
                var val = InlineEditor.Text ?? "=";
                var i = val.Length - 1;
                while (i >= 1 && (char.IsLetter(val[i]) || val[i] == '.')) i--;
                InlineEditor.Text = val[..(i + 1)] + fn + "(";
                InlineEditor.Focus();
                InlineEditor.CaretIndex = InlineEditor.Text.Length;
            }
            else
            {
                ViewModel.AcceptFormulaSuggestion(fn);
                FormulaBox.Focus();
                FormulaBox.CaretIndex = FormulaBox.Text?.Length ?? 0;
            }
        }
    }

    private void OnValidationOptionClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string val })
            ViewModel.ApplyValidatedValue(val);
    }

    private void OnGridEditRequested(object? sender, (CellAddress Cell, Rect Bounds, string? InitialChar) args)
    {
        if (ViewModel is null) return;
        _editingCell = args.Cell;
        _isInlineEditing = true;

        Canvas.SetLeft(InlineEditor, args.Bounds.X);
        Canvas.SetTop(InlineEditor, args.Bounds.Y);
        InlineEditor.Width = Math.Max(args.Bounds.Width, 128);
        InlineEditor.Height = args.Bounds.Height;
        InlineEditor.Text = args.InitialChar ?? ViewModel.Model.GetRaw(args.Cell);
        InlineEditor.IsVisible = true;
        ViewModel.UpdateFormulaHintsFromLiveInput(InlineEditor.Text);

        Dispatcher.UIThread.Post(() =>
        {
            InlineEditor.Focus();
            InlineEditor.CaretIndex = InlineEditor.Text?.Length ?? 0;
        });
    }

    private void OnInlineEditorTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isInlineEditing)
            ViewModel?.UpdateFormulaHintsFromLiveInput(InlineEditor.Text);
    }

    private void OnGridClearRangeRequested(object? sender, CellRange range)
    {
        ViewModel?.ClearSelectionRange(range);
    }

    private void OnInlineEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitInlineEdit();
            var next = new CellAddress(Math.Min(GridControl.TotalRows - 1, _editingCell.Row + 1), _editingCell.Column);
            ViewModel?.SelectCell(next);
            GridControl.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            CommitInlineEdit();
            var next = new CellAddress(_editingCell.Row, Math.Min(GridControl.TotalColumns - 1, _editingCell.Column + 1));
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
        GridControl.IsFormulaReferencePickMode = FormulaBox.Text?.StartsWith('=') == true;
        if (e.Key == Key.Enter)
        {
            GridControl.IsFormulaReferencePickMode = false;
            ViewModel.CommitFormulaBar();
            GridControl.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            GridControl.IsFormulaReferencePickMode = false;
            ViewModel.CancelFormulaBar();
            GridControl.Focus();
            e.Handled = true;
        }
    }
}
