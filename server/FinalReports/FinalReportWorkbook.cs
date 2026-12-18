using ClosedXML.Excel;
using Server.Models.FinalReports;
using Column = Server.FinalReports.FinalReportSheets.SheetColumn;

namespace Server.FinalReports;

public enum FinalReportAudience
{
    // With the PI column, for CAES.
    Internal,

    // Values only, for submission through ANR.
    Anr,
}

/// <summary>
/// The NIFA financial report workbook in the FY2025 layout: NRS_UCD for
/// the projects that are not 204, and "REEport _ UCD Formatted" for the 204
/// projects. Each cell sums the project's final (rounded, never negative)
/// values for the SFNs the column covers. Total columns are formulas, as in
/// the FY2025 file. A final value under an SFN that the project's sheet has
/// no column for is listed by <see cref="Unplaced"/>.
/// </summary>
public static class FinalReportWorkbook
{
    private const string Note =
        "NOTE: Project & Accession # should be text fields; all funding is to the nearest dollar; and all staff is only 1 decimal place.";

    private const string ProjectHeader =
        "PROJ # (Please include entire project number: station plus any hyphens/zeros, etc. and the number; make this a text field)";

    private const string AccessionHeader = "Accession  # (Please be sure to make this field a text field)";

    private static IReadOnlyList<Column> NrsColumns => FinalReportSheets.NrsColumns;

    private static IReadOnlyList<Column> ReeportColumns => FinalReportSheets.ReeportColumns;

    public static string FileName(FinalReportAudience audience, int fiscalYear) =>
        audience == FinalReportAudience.Anr
            ? $"FY{fiscalYear} AD419 financial report - for ANR.xlsx"
            : $"FY{fiscalYear} AD419 financial report - Internal.xlsx";

    /// <summary>
    /// Final values the workbook cannot show: an SFN the project's sheet
    /// (NRS_UCD, or REEport for 204 projects) has no column for.
    /// </summary>
    public static IEnumerable<(FinalReportProjectDto Project, string Key, decimal Value)> Unplaced(FinalReportDto report) =>
        FinalReportSheets.Unplaced(report);

    public static byte[] Build(FinalReportDto report, FinalReportAudience audience)
    {
        using var workbook = new XLWorkbook();
        WriteNrs(workbook.AddWorksheet("NRS_UCD"), report.Final.Where(project => !project.Is204).ToList(), audience);
        WriteReeport(workbook.AddWorksheet("REEport _ UCD Formatted"), report.Final.Where(project => project.Is204).ToList());

        var unplaced = Unplaced(report).ToList();
        if (audience == FinalReportAudience.Internal && unplaced.Count > 0)
        {
            WriteUnplaced(workbook.AddWorksheet("Not in layout"), unplaced);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteNrs(IXLWorksheet sheet, IReadOnlyList<FinalReportProjectDto> projects, FinalReportAudience audience)
    {
        sheet.Cell("B1").Value = Note;
        sheet.Cell("B2").Value = ProjectHeader;
        sheet.Cell("C2").Value = AccessionHeader;
        sheet.Cell("A3").Value = "Id";
        sheet.Cell("B3").Value = "Project #";
        sheet.Cell("C3").Value = "Accession #";
        sheet.Cell("D3").Value = "PI";
        WriteHeaders(sheet, NrsColumns, headerRow: 2, codeRow: 3);

        var row = 4;
        foreach (var project in projects)
        {
            sheet.Cell(row, "B").SetValue(project.ProjectNumber ?? string.Empty);
            sheet.Cell(row, "C").SetValue(project.AccessionNumber);
            if (audience == FinalReportAudience.Internal)
            {
                sheet.Cell(row, "D").SetValue(project.ProjectDirector ?? string.Empty);
            }

            WriteValues(sheet, NrsColumns, project, row, zeroWhenEmpty: true);
            row++;
        }

        WriteTotals(sheet, NrsColumns, firstRow: 4, lastRow: row - 1, totalRow: row + 1);
        sheet.Column("B").Width = 22;
        sheet.Column("D").Width = 24;
    }

    private static void WriteReeport(IXLWorksheet sheet, IReadOnlyList<FinalReportProjectDto> projects)
    {
        sheet.Cell("A1").Value = Note;
        sheet.Cell("AT1").Value = "242+245+246";
        sheet.Cell("AV1").Value = "244+247";
        sheet.Cell("A3").Value = ProjectHeader;
        sheet.Cell("B3").Value = AccessionHeader;
        WriteHeaders(sheet, ReeportColumns, headerRow: 3, codeRow: 2);

        var row = 4;
        foreach (var project in projects)
        {
            sheet.Cell(row, "A").SetValue(project.ProjectNumber ?? string.Empty);
            sheet.Cell(row, "B").SetValue(project.AccessionNumber);
            WriteValues(sheet, ReeportColumns, project, row, zeroWhenEmpty: false);
            row++;
        }

        WriteTotals(sheet, ReeportColumns, firstRow: 4, lastRow: row - 1, totalRow: row);
        sheet.Column("A").Width = 22;
    }

    private static void WriteUnplaced(
        IXLWorksheet sheet,
        IReadOnlyList<(FinalReportProjectDto Project, string Key, decimal Value)> unplaced)
    {
        sheet.Cell("A1").Value = "Project #";
        sheet.Cell("B1").Value = "Accession #";
        sheet.Cell("C1").Value = "Kind";
        sheet.Cell("D1").Value = "SFN";
        sheet.Cell("E1").Value = "Value";
        var row = 2;
        foreach (var (project, key, value) in unplaced)
        {
            var (kind, sfn) = Split(key);
            sheet.Cell(row, "A").SetValue(project.ProjectNumber ?? string.Empty);
            sheet.Cell(row, "B").SetValue(project.AccessionNumber);
            sheet.Cell(row, "C").SetValue(kind);
            sheet.Cell(row, "D").SetValue(sfn);
            sheet.Cell(row, "E").SetValue(value);
            row++;
        }
    }

    private static void WriteHeaders(IXLWorksheet sheet, IReadOnlyList<Column> columns, int headerRow, int codeRow)
    {
        foreach (var column in columns)
        {
            sheet.Cell(headerRow, column.Letter).SetValue(column.Header);
            sheet.Cell(codeRow, column.Letter).SetValue(column.Code);
        }
    }

    private static void WriteValues(IXLWorksheet sheet, IReadOnlyList<Column> columns, FinalReportProjectDto project, int row, bool zeroWhenEmpty)
    {
        foreach (var column in columns)
        {
            var cell = sheet.Cell(row, column.Letter);
            if (column.Formula is not null)
            {
                cell.FormulaA1 = column.FormulaFor(row);
            }
            else if (!column.IsEmpty || zeroWhenEmpty)
            {
                cell.SetValue(column.Keys.Sum(key => project.Values.GetValueOrDefault(key)));
            }
            else
            {
                continue;
            }

            cell.Style.NumberFormat.Format = column.IsFte ? "0.0" : "0";
        }
    }

    private static void WriteTotals(IXLWorksheet sheet, IReadOnlyList<Column> columns, int firstRow, int lastRow, int totalRow)
    {
        if (lastRow < firstRow)
        {
            return;
        }

        foreach (var column in columns)
        {
            var cell = sheet.Cell(totalRow, column.Letter);
            cell.FormulaA1 = $"SUM({column.Letter}{firstRow}:{column.Letter}{lastRow})";
            cell.Style.NumberFormat.Format = column.IsFte ? "0.0" : "0";
        }
    }

    private static (string Kind, string Sfn) Split(string key)
    {
        var index = key.IndexOf(':', StringComparison.Ordinal);
        return index < 0 ? (string.Empty, key) : (key[..index], key[(index + 1)..]);
    }
}
