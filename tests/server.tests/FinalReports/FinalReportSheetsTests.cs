using FluentAssertions;
using Server.FinalReports;
using Server.Models.FinalReports;

namespace Server.Tests.FinalReports;

public sealed class FinalReportSheetsTests
{
    [Fact]
    public void Nrs_holds_the_projects_that_are_not_204_with_the_pi()
    {
        var sheet = FinalReportSheets.Nrs(FinalReportWorkbookTests.Report());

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
        var sheet = FinalReportSheets.Nrs(FinalReportWorkbookTests.Report());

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
        var sheet = FinalReportSheets.Reeport(FinalReportWorkbookTests.Report(extra: ("1000002", true, "Expenses:219", 20m)));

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

    private static int IndexOf(FinalReportSheetDto sheet, string code) =>
        sheet.Columns.Select((column, index) => (column, index)).First(item => item.column.Code == code).index;

    // The value in the last column with this code: on REEport, the Total
    // column of a group comes after its sub-columns.
    private static decimal? Value(FinalReportSheetDto sheet, FinalReportSheetRowDto row, string code) =>
        row.Values[sheet.Columns.Select((column, index) => (column, index)).Last(item => item.column.Code == code).index];
}
