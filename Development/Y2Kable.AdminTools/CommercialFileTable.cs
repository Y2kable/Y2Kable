using System.Windows;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

// A form scroller can first measure its children with unlimited height. Give
// the filler list a viewport even on that first pass instead of creating every
// row and seasonal button. Finite layouts still use all their available space.
internal sealed class CommercialFileTable : DataGrid
{
    int selectionDepth;
    protected override Size MeasureOverride(Size constraint) =>
        base.MeasureOverride(double.IsPositiveInfinity(constraint.Height)
            ? new Size(constraint.Width, 320) : constraint);

    internal void BatchSelection(Action change)
    {
        if (selectionDepth++ == 0) BeginUpdateSelectedItems();
        try { change(); }
        finally { if (--selectionDepth == 0) EndUpdateSelectedItems(); }
    }
}
