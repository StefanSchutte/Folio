using Folio.Core.Abstractions;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Commands;

public sealed class SetCellCommand(SheetModel model, CellAddress address, string nextRaw) : IUndoableCommand
{
    private string _previousRaw = string.Empty;

    public string Description => $"Edit {address.ToA1()}";

    public void Execute()
    {
        _previousRaw = model.GetRaw(address);
        model.SetCell(address, nextRaw);
    }

    public void Undo()
    {
        model.SetCell(address, _previousRaw);
    }
}
