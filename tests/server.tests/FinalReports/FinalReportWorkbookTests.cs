using ClosedXML.Excel;
using FluentAssertions;
using Server.FinalReports;
using Server.Models.FinalReports;

namespace Server.Tests.FinalReports;

public sealed class FinalReportWorkbookTests
{
    [Fact]
    public void Nrs_sheet_buckets_sfns_into_the_fy2025_columns()
    {
        using var workbook = Open(Report(), FinalReportAudience.Internal);
        var sheet = workbook.Worksheet("NRS_UCD");

        sheet.Cell("B4").GetText().Should().Be("CA-D-ABC-0001-H");
        sheet.Cell("C4").GetText().Should().Be("1000001");
        sheet.Cell("D4").GetText().Should().Be("Smith, A");
        sheet.Cell("E4").GetDouble().Should().Be(0);
        sheet.Cell("F4").GetDouble().Should().Be(100);          // 201
        sheet.Cell("N4").GetDouble().Should().Be(30);           // 209 + 219
        sheet.Cell("O4").GetDouble().Should().Be(40);           // 220
        sheet.Cell("P4").GetDouble().Should().Be(15);           // 221 + 223
        sheet.Cell("Q4").GetDouble().Should().Be(5);            // 22F
        sheet.Cell("R4").GetDouble().Should().Be(0.5);          // 241
        sheet.Cell("S4").GetDouble().Should().Be(0.3);          // 242 + 243
        sheet.Cell("X4").FormulaA1.Should().Be("SUM(R4:W4)");
        sheet.Cell("F3").GetText().Should().Be("201");

        // The 204 project is on the other sheet; totals sum the project rows.
        sheet.Cell("C5").IsEmpty().Should().BeTrue();
        sheet.Cell("F6").FormulaA1.Should().Be("SUM(F4:F4)");
    }

    [Fact]
    public void Anr_version_leaves_out_the_pi()
    {
        using var workbook = Open(Report(), FinalReportAudience.Anr);

        workbook.Worksheet("NRS_UCD").Cell("D4").IsEmpty().Should().BeTrue();
    }

    [Fact]
    public void Reeport_sheet_holds_the_204_projects()
    {
        using var workbook = Open(Report(), FinalReportAudience.Internal);
        var sheet = workbook.Worksheet("REEport _ UCD Formatted");

        sheet.Cell("A4").GetText().Should().Be("CA-D-ABC-0002-CG");
        sheet.Cell("B4").GetText().Should().Be("1000002");
        sheet.Cell("F4").GetDouble().Should().Be(500);          // 204
        sheet.Cell("AT4").GetDouble().Should().Be(1.5);         // 242 + 245 + 246
        sheet.Cell("AV4").GetDouble().Should().Be(0.2);         // 244 + 247
        sheet.Cell("J4").IsEmpty().Should().BeTrue();
        sheet.Cell("AR4").FormulaA1.Should().Be("H4+Z4+AQ4");
        sheet.Cell("F2").GetText().Should().Be("204");
        sheet.Cell("F3").GetText().Should().Be("C&G");
    }

    [Fact]
    public void Values_with_no_column_are_listed_on_the_internal_version_only()
    {
        var report = Report(extra: ("1000001", false, "Expenses:XYZ", 9m));

        FinalReportWorkbook.Unplaced(report).Should().ContainSingle().Which.Key.Should().Be("Expenses:XYZ");
        using (var internalBook = Open(report, FinalReportAudience.Internal))
        {
            internalBook.Worksheet("Not in layout").Cell("D2").GetText().Should().Be("XYZ");
        }

        using var anr = Open(report, FinalReportAudience.Anr);
        anr.Worksheets.Contains("Not in layout").Should().BeFalse();
    }

    [Fact]
    public void A_204_value_on_a_non_204_project_is_listed_and_not_in_federal_other()
    {
        var report = Report(extra: ("1000001", false, "Expenses:204", 7m));

        FinalReportWorkbook.Unplaced(report).Should().ContainSingle().Which.Key.Should().Be("Expenses:204");
        using var workbook = Open(report, FinalReportAudience.Internal);
        workbook.Worksheet("NRS_UCD").Cell("N4").GetDouble().Should().Be(30);
    }

    private static XLWorkbook Open(FinalReportDto report, FinalReportAudience audience) =>
        new(new MemoryStream(FinalReportWorkbook.Build(report, audience)));

    internal static FinalReportDto Report((string Accession, bool Is204, string Key, decimal Value)? extra = null)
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
        if (extra is { } item)
        {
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
