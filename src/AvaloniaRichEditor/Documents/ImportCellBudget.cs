namespace AvaloniaRichEditor.Documents;

/// <summary>Bounds the cells an importer may ADD across one document. Every reader pads a table's short rows out to its
/// widest one: a 4 KB file of five tables, each declaring 1000 columns over 250 empty rows, became 1.25 million cells and
/// 547 MB.
/// <para>Only the padding is counted, and the allowance grows with the cells the file really holds, so a large genuine
/// document is never cut: what a document may cost stays in proportion to its own size. A bound on rows x columns stood
/// beside it and did cut one: a table of 10,000 rows and 26 columns was read as 25.</para></summary>
internal sealed class ImportCellBudget
{
    private long _left = TableBlock.MaxImportCells;

    /// <summary>The columns a table of <paramref name="rows"/> rows keeps, <paramref name="ownCells"/> being the cells
    /// the file holds for it. Fewer than the table's own once the allowance is gone (hostile input only), never below 1.</summary>
    public int Columns(int rows, int columns, long ownCells)
    {
        int cols = System.Math.Clamp(columns, 1, TableBlock.MaxImportColumns);
        rows = System.Math.Max(1, rows);
        _left += ownCells;
        if ((long)rows * cols - ownCells > _left)
            cols = (int)System.Math.Max(1, (ownCells + _left) / rows);
        _left = System.Math.Max(0, _left - System.Math.Max(0, (long)rows * cols - ownCells));
        return cols;
    }
}
