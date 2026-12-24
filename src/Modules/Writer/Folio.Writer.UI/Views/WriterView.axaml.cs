using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;
using Folio.Writer.UI.ViewModels;

namespace Folio.Writer.UI.Views;

public partial class WriterView : UserControl
{
    private WriterViewModel? _wiredVm;

    public WriterView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => WireVm(ViewModel);
        DetachedFromVisualTree += (_, _) => UnwireVm();
        AddHandler(KeyDownEvent, OnViewKeyDown, RoutingStrategies.Tunnel);
    }

    private WriterViewModel? ViewModel => DataContext as WriterViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnwireVm();
        WireVm(ViewModel);
    }

    private void WireVm(WriterViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_wiredVm, vm)) return;
        _wiredVm = vm;
        _wiredVm.FocusBlockRequested += OnFocusBlockRequested;
        _wiredVm.FocusFindRequested += OnFocusFindRequested;
    }

    private void UnwireVm()
    {
        if (_wiredVm is null) return;
        _wiredVm.FocusBlockRequested -= OnFocusBlockRequested;
        _wiredVm.FocusFindRequested -= OnFocusFindRequested;
        _wiredVm = null;
    }

    private void OnFocusFindRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => { WriterFindBox.Focus(); WriterFindBox.SelectAll(); });
    }

    private void OnWriterFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ViewModel?.FindPrev();
            else ViewModel?.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel?.CloseFind();
            e.Handled = true;
        }
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
            return;

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt) &&
            (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
        {
            if (e.Key is Key.F or Key.H)
            {
                ViewModel.OpenFind();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                ViewModel.InsertPageBreak();
                e.Handled = true;
                return;
            }

            // Don't hijack B/I/U shortcuts while typing in Find/Replace boxes.
            if (e.Source is Visual src && (src == WriterFindBox || src.FindAncestorOfType<TextBox>() == WriterFindBox))
                return;

            switch (e.Key)
            {
                case Key.B:
                    ViewModel.ToggleBold();
                    e.Handled = true;
                    break;
                case Key.I:
                    ViewModel.ToggleItalic();
                    e.Handled = true;
                    break;
                case Key.U:
                    ViewModel.ToggleUnderline();
                    e.Handled = true;
                    break;
            }
            return;
        }

        if (e.Key is Key.Enter or Key.Back or Key.Tab && e.Source is Visual source)
        {
            var tb = source as TextBox ?? source.FindAncestorOfType<TextBox>();
            if (tb is { DataContext: WriterBlockViewModel block } && tb.Classes.Contains("writer-block"))
            {
                HandleBlockNavigationKey(tb, block, e);
            }
        }
    }

    private void OnBlockPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: WriterBlockViewModel block })
            ViewModel?.SelectBlock(block);
    }

    private void OnBlockTextBoxGotFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is WriterBlockViewModel block)
        {
            ViewModel?.SelectBlock(block);
            SyncSelectionFromBox(tb);
        }
    }

    private void OnBlockTextBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb &&
            (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty))
        {
            SyncSelectionFromBox(tb);
        }
    }

    private void SyncSelectionFromBox(TextBox tb)
    {
        var s = Math.Min(tb.SelectionStart, tb.SelectionEnd);
        var len = Math.Abs(tb.SelectionEnd - tb.SelectionStart);
        ViewModel?.UpdateActiveSelection(s, len);
    }

    private void OnOutlineItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string blockId })
            ViewModel?.JumpToBlock(blockId);
    }

    private void OnInsertMergeFieldClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string field })
            ViewModel?.InsertMergeField(field);
    }

    private void OnDeleteFootnoteClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            ViewModel?.DeleteFootnote(id);
    }

    private void OnDeleteEndnoteClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            ViewModel?.DeleteEndnote(id);
    }

    private void OnSymbolClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string glyph })
            ViewModel?.InsertSymbol(glyph);
    }

    private void OnAddDictWordClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string word })
            ViewModel?.AddToCustomDictionary(word);
    }

    private void OnAcceptSpellSuggestionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: string suggestion } btn) return;
        foreach (var anc in btn.GetVisualAncestors())
        {
            if (anc is Control { DataContext: SpellIssue issue })
            {
                ViewModel?.ReplaceMisspelledWord(issue, suggestion);
                return;
            }
        }
    }

    private void OnJumpToCommentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string blockId })
            ViewModel?.JumpToCommentBlock(blockId);
    }

    private void OnOutlineMoveUpClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string blockId })
            ViewModel?.MoveOutlineSection(blockId, moveUp: true);
    }

    private void OnOutlineMoveDownClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string blockId })
            ViewModel?.MoveOutlineSection(blockId, moveUp: false);
    }

    private void OnResolveCommentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            ViewModel?.ToggleResolveComment(id);
    }

    private void OnDeleteCommentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            ViewModel?.DeleteComment(id);
    }

    private void OnTableCellGotFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is not Visual visual) return;
        foreach (var ancestor in visual.GetVisualAncestors())
        {
            if (ancestor is Control { DataContext: WriterBlockViewModel block })
            {
                ViewModel?.SelectBlock(block);
                break;
            }
        }
    }

    private void HandleBlockNavigationKey(TextBox tb, WriterBlockViewModel block, KeyEventArgs e)
    {
        if (ViewModel is null)
            return;

        if (e.Key == Key.Tab)
        {
            ViewModel.SelectBlock(block);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ViewModel.IndentDecrease();
            else ViewModel.IndentIncrease();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            if (block.IsListItem && string.IsNullOrEmpty(tb.Text))
            {
                ViewModel.SelectBlock(block);
                ViewModel.SelectedStyle = "Paragraph";
                e.Handled = true;
                return;
            }

            var caret = Math.Clamp(tb.CaretIndex, 0, tb.Text?.Length ?? 0);
            ViewModel.SelectBlock(block);
            if (caret < (tb.Text?.Length ?? 0))
            {
                ViewModel.SplitBlockAtCaret(block, caret);
            }
            else
            {
                var nextKind = block.Model.Kind is WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem
                    ? block.Model.Kind
                    : WriterBlockKind.Paragraph;
                ViewModel.InsertBlockAfterActive(nextKind);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Back && tb.CaretIndex == 0 && tb.SelectionStart == tb.SelectionEnd && ViewModel.Blocks.Count > 1)
        {
            ViewModel.SelectBlock(block);
            if (block.Model.IndentLevel > 0 && string.IsNullOrEmpty(tb.Text))
            {
                ViewModel.IndentDecrease();
            }
            else if (string.IsNullOrEmpty(tb.Text))
            {
                ViewModel.DeleteBlock();
            }
            else
            {
                ViewModel.MergeBlockWithPrevious(block);
            }
            e.Handled = true;
        }
    }

    private void OnFocusBlockRequested(object? sender, WriterBlockViewModel target)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var tb in BlocksHost.GetVisualDescendants().OfType<TextBox>())
            {
                if (ReferenceEquals(tb.DataContext, target))
                {
                    tb.Focus();
                    tb.CaretIndex = tb.Text?.Length ?? 0;
                    break;
                }
            }
        }, DispatcherPriority.Loaded);
    }
}
