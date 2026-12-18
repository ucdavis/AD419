using ClosedXML.Excel;
using Server.Models.FinalReports;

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

    private static readonly string[] FederalOther =
        ["204", "209", "219", "308", "310", "311", "312", "313", "314", "315", "316", "318"];

    // NRS_UCD columns E to X. Keys empty means the column is always 0.
    private static readonly IReadOnlyList<Column> NrsColumns =
    [
        Money("E", "Research Capacity Fund (Evans-Allen)", "n/a"),
        Money("F", "Research Capacity Fund (Hatch)", "201", "201"),
        Money("G", "Research Capacity Fund (Hatch Multistate)", "202", "202"),
        Money("H", "Ext. Capacity Fund (1890)", "n/a"),
        Money("I", "Ext. Capacity Fund (Smith Lever 3(b) & 3(c))", "SL", "SL"),
        Money("J", "Smith Lever Special Needs", "n/a"),
        Money("K", "Animal Health & Disease Research (AHDR)", "205", "205"),
        Money("L", "McIntre-Stennis", "203", "203"),
        Money("M", "Renewable Resources Ext. (RREA)", "n/a"),
        Money("N", "Federal Other Funding", "332", FederalOther),
        Money("O", "Non Federal State Funding", "220", "220"),
        Money("P", "Non Federal Other Funding", "221, 222, 223", "221", "222", "223"),
        Money("Q", "Field Station Expenses", "22F", "22F"),
        Staff("R", "FTE Faculty Count", "241", "241"),
        Staff("S", "FTE Research and Ext. Count", "242, 243", "242", "243"),
        Staff("T", "Other FTE Count", "244", "244"),
        Staff("U", "Undergraduate Student FTE Count", "247", "247"),
        Staff("V", "Graduate Student FTE Count", "246", "246"),
        Staff("W", "Postdoctoral Scholar FTE Count", "245", "245"),
        Formula("X", "Total", "350", "SUM(R{0}:W{0})", isFte: true),
    ];

    // "REEport _ UCD Formatted" columns C to AW. Sub-columns with no keys are
    // left blank, as in the FY2025 file.
    private static readonly IReadOnlyList<Column> ReeportColumns =
    [
        Money("C", "Hatch ", "201", "201"),
        Money("D", "Multi St", "202", "202"),
        Money("E", "McStenn", "203", "203"),
        Money("F", "C&G", "204", "204"),
        Money("G", "Animal Health or Evans-Allen or 1890 Extension or Smith Lever or Other NIFA", "205", "205", "SL"),
        Formula("H", "Total", "CSRS", "SUM(C{0}:G{0})"),
        Money("I", "USDA", "219", "219"),
        Blank("J", "c/g/f", "219"),
        Blank("K", "Admin", "219"),
        Formula("L", "Total", "219", "SUM(I{0}:K{0})"),
        Money("M", "NSF", "209", "209"),
        Blank("N", "Genetic", "209"),
        Blank("O", "Admin", "209"),
        Formula("P", "Total", "209", "SUM(M{0}:O{0})"),
        Money("Q", "DOE", "310", "310"),
        Money("R", "AID", "308", "308"),
        Money("S", "DOD", "311", "311"),
        Money("T", "NIH", "316", "316"),
        Money("U", "PHS", "312", "312"),
        Money("V", "HHS", "313", "313"),
        Money("W", "NASA", "314", "314"),
        Money("X", "TVA", "315", "315"),
        Money("Y", "Other Fed", "318", "318"),
        Formula("Z", "Total  Fed", "332", "SUM(Q{0}:Y{0})+L{0}+P{0}"),
        Money("AA", "State", "220", "220"),
        Blank("AB", "c/g/m/w", "220"),
        Blank("AC", "admin", "220"),
        Formula("AD", "Total", "220", "SUM(AA{0}:AC{0})"),
        Money("AE", "S&S", "221", "221"),
        Blank("AF", "Admin", "221"),
        Formula("AG", "Total", "221", "SUM(AE{0}:AF{0})"),
        Money("AH", "I/G/A", "222", "222"),
        Blank("AI", "c/g/g/w", "222"),
        Blank("AJ", "Admin", "222"),
        Formula("AK", "Total", "222", "SUM(AH{0}:AJ{0})"),
        Money("AL", "ONFF", "223", "223"),
        Blank("AM", "c/f//g/w", "223"),
        Blank("AN", "Admin", "223"),
        Formula("AO", "Total", "223", "SUM(AL{0}:AN{0})"),
        Money("AP", "REC", "22F", "22F"),
        Formula("AQ", "Non Fed", "233 Total", "AD{0}+AG{0}+AK{0}+AO{0}+AP{0}"),
        Formula("AR", " All Funds", "234 Total", "H{0}+Z{0}+AQ{0}"),
        Staff("AS", "SCI", "241", "241"),
        Staff("AT", "PROF", "242", "242", "245", "246"),
        Staff("AU", "TECH", "243", "243"),
        Staff("AV", "OTHER", "244", "244", "247"),
        Formula("AW", "Total FTE", "350", "SUM(AS{0}:AV{0})", isFte: true),
    ];

    private static readonly HashSet<string> NrsKeys = KeysOf(NrsColumns);
    private static readonly HashSet<string> ReeportKeys = KeysOf(ReeportColumns);

    public static string FileName(FinalReportAudience audience, int fiscalYear) =>
        audience == FinalReportAudience.Anr
            ? $"FY{fiscalYear} AD419 financial report - for ANR.xlsx"
            : $"FY{fiscalYear} AD419 financial report - Internal.xlsx";

    /// <summary>
    /// Final values the workbook cannot show: an SFN the project's sheet
    /// (NRS_UCD, or REEport for 204 projects) has no column for.
    /// </summary>
    public static IEnumerable<(FinalReportProjectDto Project, string Key, decimal Value)> Unplaced(FinalReportDto report) =>
        report.Final.SelectMany(project => project.Values
            .Where(value => value.Value != 0 && !(project.Is204 ? ReeportKeys : NrsKeys).Contains(value.Key))
            .Select(value => (project, value.Key, value.Value)));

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
                cell.FormulaA1 = string.Format(System.Globalization.CultureInfo.InvariantCulture, column.Formula, row);
            }
            else if (column.Keys.Count > 0 || zeroWhenEmpty)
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

    private static HashSet<string> KeysOf(IReadOnlyList<Column> columns) =>
        columns.SelectMany(column => column.Keys).ToHashSet(StringComparer.Ordinal);

    private static Column Money(string letter, string header, string code, params string[] sfns) =>
        new(letter, header, code, sfns.Select(sfn => FinalReportCalculator.Key(AmountKind.Expenses, sfn)).ToList(), null, false);

    private static Column Staff(string letter, string header, string code, params string[] sfns) =>
        new(letter, header, code, sfns.Select(sfn => FinalReportCalculator.Key(AmountKind.Fte, sfn)).ToList(), null, true);

    private static Column Blank(string letter, string header, string code) =>
        new(letter, header, code, [], null, false);

    private static Column Formula(string letter, string header, string code, string formula, bool isFte = false) =>
        new(letter, header, code, [], formula, isFte);

    private sealed record Column(
        string Letter,
        string Header,
        string Code,
        IReadOnlyList<string> Keys,
        string? Formula,
        bool IsFte);
}
