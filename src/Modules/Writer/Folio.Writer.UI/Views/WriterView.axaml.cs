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
        _wiredVm.SelectRangeRequested += OnSelectRangeRequested;
        _wiredVm.FocusFindRequested += OnFocusFindRequested;
        _wiredVm.FocusReplaceRequested += OnFocusReplaceRequested;
    }

    private void UnwireVm()
    {
        if (_wiredVm is null) return;
        _wiredVm.FocusBlockRequested -= OnFocusBlockRequested;
        _wiredVm.SelectRangeRequested -= OnSelectRangeRequested;
        _wiredVm.FocusFindRequested -= OnFocusFindRequested;
        _wiredVm.FocusReplaceRequested -= OnFocusReplaceRequested;
        _wiredVm = null;
    }

    private void OnFocusFindRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => { WriterFindBox.Focus(); WriterFindBox.SelectAll(); });
    }

    private void OnFocusReplaceRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => { WriterReplaceBox.Focus(); WriterReplaceBox.SelectAll(); });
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

    private void OnWriterReplaceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.ReplaceCurrent();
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

        // Isolate Author Studio: route Author Studio shortcuts (Find/Replace + Undo/Redo) without leaking Document shortcuts!
        if (ViewModel.IsAuthorStudioMode)
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt) &&
                (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
            {
                if (e.Key is Key.F or Key.H)
                {
                    ViewModel.AuthorStudio?.OpenManuscriptFind();
                    e.Handled = true;
                }
                else if (e.Key == Key.Z && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
                {
                    ViewModel.AuthorStudio?.Undo();
                    e.Handled = true;
                }
                else if (e.Key == Key.Y && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
                {
                    ViewModel.AuthorStudio?.Redo();
                    e.Handled = true;
                }
            }
            return;
        }

        // Function-key Word shortcuts
        if (e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.F7)
            {
                ViewModel.RunSpellCheck();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F9)
            {
                ViewModel.RefreshCrossRefs();
                e.Handled = true;
                return;
            }
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && alt)
        {
            if (e.Key is Key.D1 or Key.NumPad1) { ViewModel.SelectedStyle = "Heading 1"; e.Handled = true; return; }
            if (e.Key is Key.D2 or Key.NumPad2) { ViewModel.SelectedStyle = "Heading 2"; e.Handled = true; return; }
            if (e.Key is Key.D3 or Key.NumPad3) { ViewModel.SelectedStyle = "Heading 3"; e.Handled = true; return; }
            return;
        }

        if (ctrl && !alt)
        {
            if (e.Key == Key.F) { ViewModel.OpenFind(); e.Handled = true; return; }
            if (e.Key == Key.H) { ViewModel.OpenReplace(); e.Handled = true; return; }
            if (e.Key is Key.OemPlus or Key.Add) { ViewModel.ZoomIn(); e.Handled = true; return; }
            if (e.Key is Key.OemMinus or Key.Subtract) { ViewModel.ZoomOut(); e.Handled = true; return; }
            if (e.Key is Key.D0 or Key.NumPad0) { ViewModel.ZoomReset(); e.Handled = true; return; }
            if (shift && e.Key == Key.D8) { ViewModel.ToggleFormattingMarks(); e.Handled = true; return; }

            // Only apply block-formatting shortcuts when focus is inside a document canvas block (not Find/Replace/Header/Footer/Flyout inputs)
            var srcTb = e.Source as TextBox ?? (e.Source as Visual)?.FindAncestorOfType<TextBox>();
            if (srcTb is not null && !srcTb.Classes.Contains("writer-block"))
                return;
            if (srcTb is { DataContext: not WriterBlockViewModel })
                return;

            switch (e.Key)
            {
                case Key.Enter:
                    ViewModel.InsertPageBreak();
                    e.Handled = true;
                    break;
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
                case Key.L:
                    ViewModel.SetAlignment("Left");
                    e.Handled = true;
                    break;
                case Key.E:
                    ViewModel.SetAlignment("Center");
                    e.Handled = true;
                    break;
                case Key.R:
                    ViewModel.SetAlignment("Right");
                    e.Handled = true;
                    break;
                case Key.J:
                    ViewModel.SetAlignment("Justify");
                    e.Handled = true;
                    break;
                case Key.Space:
                    ViewModel.ClearFormatting();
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

    private void OnSpellIgnoreClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string word })
            ViewModel?.IgnoreSpellWord(word);
    }

    private void OnSpellJumpClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SpellIssue issue })
            ViewModel?.JumpToSpellIssue(issue);
    }

    private void OnDeleteIndexClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            ViewModel?.DeleteIndexEntry(id);
    }

    private void OnRulerMarginCommitted(object? sender, double marginPoints)
    {
        ViewModel?.ApplyCustomMarginPoints(marginPoints);
    }

    private void OnRulerFirstLineIndentCommitted(object? sender, double indentPoints)
    {
        ViewModel?.ApplyFirstLineIndentPoints(indentPoints);
    }

    private void OnRulerTabStopsCommitted(object? sender, IReadOnlyList<double> tabStopsPt)
    {
        ViewModel?.ApplyTabStopsPoints(tabStopsPt);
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
        if (sender is TextBox { DataContext: WriterTableCellViewModel cell })
            ViewModel?.UpdateActiveTableCell(cell.Row, cell.Column);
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
            // Shift+Tab always outdents; Tab indents list items or at column 0 when no custom tab stops exist.
            // Otherwise let AcceptsTab="True" insert a real '\t' character to align with ruler tab stops!
            var shouldIndentBlock = block.IsListItem
                || e.KeyModifiers.HasFlag(KeyModifiers.Shift)
                || (tb.CaretIndex == 0 && block.TabStopsPt.Count == 0);
            if (shouldIndentBlock)
            {
                ViewModel.SelectBlock(block);
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ViewModel.IndentDecrease();
                else ViewModel.IndentIncrease();
                e.Handled = true;
            }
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

    private void OnSelectRangeRequested(object? sender, (WriterBlockViewModel Block, int Start, int Length) args)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var tb in BlocksHost.GetVisualDescendants().OfType<TextBox>())
            {
                if (ReferenceEquals(tb.DataContext, args.Block))
                {
                    tb.Focus();
                    var len = tb.Text?.Length ?? 0;
                    var start = Math.Clamp(args.Start, 0, len);
                    var end = Math.Clamp(args.Start + args.Length, start, len);
                    tb.SelectionStart = start;
                    tb.SelectionEnd = end;
                    tb.CaretIndex = end;
                    break;
                }
            }
        }, DispatcherPriority.Loaded);
    }
}
