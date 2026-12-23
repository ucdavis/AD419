using System.Text.RegularExpressions;
using Server.Models.FinalReports;

namespace Server.FinalReports;

/// <summary>
/// The two NIFA sheets: NRS_UCD in the FY2025 layout for the projects that
/// are not 204, and REEport for the 204 projects with one column per SFN.
/// Each cell sums the project's final (rounded, never negative) values for
/// the SFNs the column covers. Total columns add other columns, as the
/// formulas in the FY2025 file do. A column with no SFNs and no formula is
/// empty: an n/a column on NRS_UCD.
/// </summary>
public static partial class FinalReportSheets
{
    // Federal other (332) is federal without 204, as in FY2025. 204 dollars
    // on a project that is not 204 have no NRS column and are listed.
    private static readonly string[] FederalOther =
        ["209", "219", "308", "310", "311", "312", "313", "314", "315", "316", "318"];

    // NRS_UCD columns E to X. Column A (Id) is left out: nothing here has
    // the NRS id.
    private static readonly IReadOnlyList<SheetColumn> NrsColumns =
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

    // REEport: one column per SFN, in the order of the FY2025 "REEport _ UCD
    // Formatted" sheet, without its blank sub-columns and totals. Shannon
    // fills the sheet with VLOOKUPs, so the code of each column is its SFN.
    // The letters only name the columns; no formula refers to them.
    private static readonly IReadOnlyList<SheetColumn> ReeportColumns =
    [
        Money("C", "Hatch", "201", "201"),
        Money("D", "Multi St", "202", "202"),
        Money("E", "McStenn", "203", "203"),
        Money("F", "C&G", "204", "204"),
        Money("G", "Animal Health or Evans-Allen or 1890 Extension or Smith Lever or Other NIFA", "205", "205", "SL"),
        Money("H", "USDA", "219", "219"),
        Money("I", "NSF", "209", "209"),
        Money("J", "DOE", "310", "310"),
        Money("K", "AID", "308", "308"),
        Money("L", "DOD", "311", "311"),
        Money("M", "NIH", "316", "316"),
        Money("N", "PHS", "312", "312"),
        Money("O", "HHS", "313", "313"),
        Money("P", "NASA", "314", "314"),
        Money("Q", "TVA", "315", "315"),
        Money("R", "Other Fed", "318", "318"),
        Money("S", "State", "220", "220"),
        Money("T", "S&S", "221", "221"),
        Money("U", "I/G/A", "222", "222"),
        Money("V", "ONFF", "223", "223"),
        Money("W", "REC", "22F", "22F"),
        Staff("X", "SCI", "241", "241"),
        Staff("Y", "PROF", "242", "242", "245", "246"),
        Staff("Z", "TECH", "243", "243"),
        Staff("AA", "OTHER", "244", "244", "247"),
    ];

    private static readonly HashSet<string> NrsKeys = KeysOf(NrsColumns);
    private static readonly HashSet<string> ReeportKeys = KeysOf(ReeportColumns);

    public static FinalReportSheetDto Nrs(FinalReportDto report) =>
        Sheet(NrsColumns, report.Final.Where(project => !project.Is204), hasPi: true);

    public static FinalReportSheetDto Reeport(FinalReportDto report) =>
        Sheet(ReeportColumns, report.Final.Where(project => project.Is204), hasPi: false);

    /// <summary>
    /// Final values the sheets cannot show: an SFN the project's sheet
    /// (NRS_UCD, or REEport for 204 projects) has no column for.
    /// </summary>
    public static IEnumerable<(FinalReportProjectDto Project, string Key, decimal Value)> Unplaced(FinalReportDto report) =>
        report.Final.SelectMany(project => project.Values
            .Where(value => value.Value != 0 && !(project.Is204 ? ReeportKeys : NrsKeys).Contains(value.Key))
            .Select(value => (project, value.Key, value.Value)));

    /// <summary>
    /// The project's value in each column, in column order: the sum of its
    /// SFNs, or for a formula column the sum of the columns it adds. Null
    /// for an empty column.
    /// </summary>
    private static IReadOnlyList<decimal?> Values(IReadOnlyList<SheetColumn> columns, FinalReportProjectDto project)
    {
        var byLetter = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var values = new List<decimal?>(columns.Count);
        foreach (var column in columns)
        {
            decimal? value = null;
            if (column.Formula is not null)
            {
                value = Terms(column.Formula, columns).Sum(letter => byLetter.GetValueOrDefault(letter));
            }
            else if (!column.IsEmpty)
            {
                value = column.Keys.Sum(key => project.Values.GetValueOrDefault(key));
            }

            byLetter[column.Letter] = value ?? 0;
            values.Add(value);
        }

        return values;
    }

    private static FinalReportSheetDto Sheet(IReadOnlyList<SheetColumn> columns, IEnumerable<FinalReportProjectDto> projects, bool hasPi) =>
        new(
            hasPi,
            columns.Select(column => new FinalReportSheetColumnDto(column.Header.Trim(), column.Code, column.IsFte, column.IsEmpty)).ToList(),
            projects
                .Select(project => new FinalReportSheetRowDto(
                    project.AccessionNumber,
                    project.ProjectNumber,
                    hasPi ? project.ProjectDirector : null,
                    Values(columns, project)))
                .ToList());

    // The letters a formula adds: "SUM(C{0}:G{0})+L{0}" is C to G (in
    // sheet order) and L.
    private static IEnumerable<string> Terms(string formula, IReadOnlyList<SheetColumn> columns)
    {
        var letters = columns.Select(column => column.Letter).ToList();
        foreach (Match match in TermPattern().Matches(formula))
        {
            if (match.Groups["from"].Success)
            {
                var from = letters.IndexOf(match.Groups["from"].Value);
                var to = letters.IndexOf(match.Groups["to"].Value);
                for (var index = from; index <= to; index++)
                {
                    yield return letters[index];
                }
            }
            else
            {
                yield return match.Groups["one"].Value;
            }
        }
    }

    [GeneratedRegex(@"SUM\((?<from>[A-Z]+)\{0\}:(?<to>[A-Z]+)\{0\}\)|(?<one>[A-Z]+)\{0\}")]
    private static partial Regex TermPattern();

    private static HashSet<string> KeysOf(IReadOnlyList<SheetColumn> columns) =>
        columns.SelectMany(column => column.Keys).ToHashSet(StringComparer.Ordinal);

    private static SheetColumn Money(string letter, string header, string code, params string[] sfns) =>
        new(letter, header, code, sfns.Select(sfn => FinalReportCalculator.Key(AmountKind.Expenses, sfn)).ToList(), null, false);

    private static SheetColumn Staff(string letter, string header, string code, params string[] sfns) =>
        new(letter, header, code, sfns.Select(sfn => FinalReportCalculator.Key(AmountKind.Fte, sfn)).ToList(), null, true);

    private static SheetColumn Formula(string letter, string header, string code, string formula, bool isFte = false) =>
        new(letter, header, code, [], formula, isFte);

    /// <summary>
    /// One sheet column. Formula is the FY2025 cell formula with {0} for the
    /// row; it only adds other columns of the same row, and Values adds them.
    /// </summary>
    private sealed record SheetColumn(
        string Letter,
        string Header,
        string Code,
        IReadOnlyList<string> Keys,
        string? Formula,
        bool IsFte)
    {
        public bool IsEmpty => Keys.Count == 0 && Formula is null;
    }
}
