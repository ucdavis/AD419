using FluentAssertions;
using Server.FinalReports;
using Server.Models.FinalReports;

namespace Server.Tests.FinalReports;

public sealed class FinalReportSheetsTests
{
    [Fact]
    public void Nrs_holds_the_projects_that_are_not_204_with_the_pi()
    {
        var sheet = FinalReportSheets.Nrs(Report());

        sheet.HasPi.Should().BeTrue();
        var row = sheet.Rows.Should().ContainSingle().Subject;
        row.ProjectNumber.Should().Be("CA-D-ABC-0001-H");
        row.ProjectDirector.Should().Be("Smith, A");
        Value(sheet, row, "201").Should().Be(100);
        Value(sheet, row, "332").Should().Be(30);               // 209 + 219
        Value(sheet, row, "221, 222, 223").Should().Be(15);
        Value(sheet, row, "22F").Should().Be(5);
        Value(sheet, row, "242, 243").Should().Be(0.3m);
        Value(sheet, row, "350").Should().Be(0.8m);             // 241 + 242 + 243
    }

    [Fact]
    public void Nrs_na_columns_are_empty_and_smith_lever_is_not()
    {
        var sheet = FinalReportSheets.Nrs(Report());

        sheet.Columns.Where(column => column.IsEmpty).Select(column => column.Header).Should().Equal(
            "Research Capacity Fund (Evans-Allen)",
            "Ext. Capacity Fund (1890)",
            "Smith Lever Special Needs",
            "Renewable Resources Ext. (RREA)");
        var index = IndexOf(sheet, "n/a");
        sheet.Rows[0].Values[index].Should().BeNull();
        Value(sheet, sheet.Rows[0], "SL").Should().Be(0);
    }

    [Fact]
    public void Reeport_holds_the_204_projects_without_a_pi_and_adds_its_total_columns()
    {
        var sheet = FinalReportSheets.Reeport(Report(extra: ("1000002", true, "Expenses:219", 20m)));

        sheet.HasPi.Should().BeFalse();
        var row = sheet.Rows.Should().ContainSingle().Subject;
        row.ProjectNumber.Should().Be("CA-D-ABC-0002-CG");
        row.ProjectDirector.Should().BeNull();
        Value(sheet, row, "CSRS").Should().Be(500);             // C to G
        Value(sheet, row, "332").Should().Be(20);               // Total Fed: Q to Y, plus the 219 and 209 totals
        Value(sheet, row, "234 Total").Should().Be(520);        // CSRS + Fed + Non Fed
        Value(sheet, row, "350").Should().Be(1.7m);             // SCI to OTHER
        sheet.Columns.Count(column => column.IsEmpty).Should().Be(11);
    }

    [Fact]
    public void Nrs_buckets_state_and_other_non_federal_funds()
    {
        var sheet = FinalReportSheets.Nrs(Report());
        var row = sheet.Rows[0];

        Value(sheet, row, "220").Should().Be(40);
        Value(sheet, row, "221, 222, 223").Should().Be(15);     // 221 + 223
        Value(sheet, row, "241").Should().Be(0.5m);
    }

    [Fact]
    public void A_value_with_no_column_on_the_projects_sheet_is_listed()
    {
        var report = Report(extra: ("1000001", false, "Expenses:XYZ", 9m));

        FinalReportSheets.Unplaced(report).Should().ContainSingle().Which.Key.Should().Be("Expenses:XYZ");
        FinalReportSheets.Unplaced(Report()).Should().BeEmpty();
    }

    [Fact]
    public void A_204_value_on_a_non_204_project_is_listed_and_not_in_federal_other()
    {
        var report = Report(extra: ("1000001", false, "Expenses:204", 7m));

        FinalReportSheets.Unplaced(report).Should().ContainSingle().Which.Key.Should().Be("Expenses:204");
        var sheet = FinalReportSheets.Nrs(report);
        Value(sheet, sheet.Rows[0], "332").Should().Be(30);
    }

    private static int IndexOf(FinalReportSheetDto sheet, string code) =>
        sheet.Columns.Select((column, index) => (column, index)).First(item => item.column.Code == code).index;

    // The value in the last column with this code: on REEport, the Total
    // column of a group comes after its sub-columns.
    private static decimal? Value(FinalReportSheetDto sheet, FinalReportSheetRowDto row, string code) =>
        row.Values[sheet.Columns.Select((column, index) => (column, index)).Last(item => item.column.Code == code).index];

    // A project that is not 204 and a 204 project, with final values.
    private static FinalReportDto Report((string Accession, bool Is204, string Key, decimal Value)? extra = null)
    {
        var hatch = new Dictionary<string, decimal>
        {
            ["Expenses:201"] = 100m,
            ["Expenses:209"] = 10m,
            ["Expenses:219"] = 20m,
            ["Expenses:220"] = 40m,
            ["Expenses:221"] = 10m,
            ["Expenses:223"] = 5m,
            ["Expenses:22F"] = 5m,
            ["Fte:241"] = 0.5m,
            ["Fte:242"] = 0.1m,
            ["Fte:243"] = 0.2m,
        };
        var grant = new Dictionary<string, decimal>
        {
            ["Expenses:204"] = 500m,
            ["Fte:242"] = 1.0m,
            ["Fte:245"] = 0.2m,
            ["Fte:246"] = 0.3m,
            ["Fte:244"] = 0.1m,
            ["Fte:247"] = 0.1m,
        };
        if (extra.HasValue)
        {
            var item = extra.Value;
            (item.Accession == "1000001" ? hatch : grant)[item.Key] = item.Value;
        }

        return new FinalReportDto(
            DateTimeOffset.UnixEpoch,
            [],
            [],
            [],
            [],
            [],
            [],
            [
                new FinalReportProjectDto("1000001", "CA-D-ABC-0001-H", "Smith, A", false, hatch, 0, 0),
                new FinalReportProjectDto("1000002", "CA-D-ABC-0002-CG", "Jones, B", true, grant, 0, 0),
            ],
            []);
    }
}
