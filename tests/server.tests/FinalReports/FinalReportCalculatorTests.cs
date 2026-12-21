using FluentAssertions;
using Server.FinalReports;
using Server.Models.FinalReports;

namespace Server.Tests.FinalReports;

public sealed class FinalReportCalculatorTests
{
    private static readonly DateTimeOffset PulledAt = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyList<FinalReportProject> TwoProjects =
    [
        new("1000001", "CA-D-ABC-0001-H", "Smith, A", false),
        new("1000002", "CA-D-ABC-0002-CG", "Jones, B", true),
    ];

    [Fact]
    public void Initial_sums_associations_by_project_and_sfn()
    {
        var report = Calculate(
            associated:
            [
                Exp("1000001", "201", 100.25m),
                Exp("1000001", "201", 50m),
                Exp("1000001", "220", 10m),
                Fte("1000001", "241", 0.25m),
                Fte("1000001", "241", 0.30m),
            ]);

        var row = report.Initial.Should().ContainSingle().Subject;
        row.AccessionNumber.Should().Be("1000001");
        row.ProjectNumber.Should().Be("CA-D-ABC-0001-H");
        row.Values.Should().BeEquivalentTo(new Dictionary<string, decimal>
        {
            ["Expenses:201"] = 150.25m,
            ["Expenses:220"] = 10m,
            ["Fte:241"] = 0.55m,
        });
        row.TotalExpenses.Should().Be(160.25m);
        row.TotalFte.Should().Be(0.55m);
    }

    [Fact]
    public void Deans_office_pool_is_prorated_by_project_amount_in_the_same_sfn()
    {
        var report = Calculate(
            associated:
            [
                Exp("1000001", "220", 300m),
                Exp("1000002", "220", 100m),
                Exp("1000002", "221", 500m),
            ],
            pool: [new SfnAmount(AmountKind.Expenses, "220", 80m)]);

        var pool = report.Pools.Should().ContainSingle().Subject;
        pool.Should().BeEquivalentTo(new DeansOfficePoolDto("Expenses", "220", "", 80m, 400m, 80m));

        // 300/400 and 100/400 of the pool; 221 is untouched.
        report.Proration.Single(row => row.AccessionNumber == "1000001").Values["Expenses:220"].Should().Be(60m);
        report.Proration.Single(row => row.AccessionNumber == "1000002").Values.Should()
            .BeEquivalentTo(new Dictionary<string, decimal> { ["Expenses:220"] = 20m });

        Final("1000001", report)["Expenses:220"].Should().Be(360m);
        Final("1000002", report)["Expenses:220"].Should().Be(120m);
        Final("1000002", report)["Expenses:221"].Should().Be(500m);
        report.Clamped.Should().BeEmpty();
    }

    [Fact]
    public void Credits_are_netted_within_the_orgr_and_sfn_in_proportion_to_project_amounts()
    {
        var report = Calculate(
            associated:
            [
                Exp("1000001", "201", 300m, "AARE"),
                Exp("1000002", "201", 100m, "AARE"),
                Exp("1000003", "201", -40m, "AARE"),
                // Another OrgR's expenses on the project with the credit stay.
                Exp("1000003", "201", 50m, "ABAE"),
            ]);

        // The $40 credit comes off 300 and 100 in a 3 to 1 split.
        Final("1000001", report)["Expenses:201"].Should().Be(270m);
        Final("1000002", report)["Expenses:201"].Should().Be(90m);
        Final("1000003", report)["Expenses:201"].Should().Be(50m);
        report.Credits.Select(row => (row.AccessionNumber, row.Values["Expenses:201"])).Should().BeEquivalentTo(
            new[] { ("1000001", -30m), ("1000002", -10m), ("1000003", 40m) });
        report.Initial.Single(row => row.AccessionNumber == "1000003").Values["Expenses:201"].Should().Be(10m);
        report.NetCredits.Should().BeEmpty();
        report.Clamped.Should().BeEmpty();
    }

    [Fact]
    public void An_orgr_with_more_credits_than_expenses_in_an_sfn_is_zeroed_and_listed()
    {
        var report = Calculate(
            associated:
            [
                Exp("1000001", "202", 30m, "aare "),
                Exp("1000002", "202", -100m, "AARE"),
                Exp("1000002", "220", 75m, "AARE"),
            ],
            labels: new Dictionary<string, string> { ["202"] = "Multi-State Research Funds" });

        report.NetCredits.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new NetCreditDto("AARE", "Expenses", "202", "Multi-State Research Funds", -70m, 2));
        Final("1000001", report)["Expenses:202"].Should().Be(0m);
        Final("1000002", report)["Expenses:202"].Should().Be(0m);
        Final("1000002", report)["Expenses:220"].Should().Be(75m);
        report.Clamped.Should().BeEmpty();
    }

    [Fact]
    public void Fte_credits_are_netted_within_the_orgr_and_job_sfn()
    {
        var report = Calculate(
            associated: [Fte("1000001", "245", 0.9m, "AARE"), Fte("1000002", "245", -0.3m, "AARE")]);

        Final("1000001", report)["Fte:245"].Should().Be(0.6m);
        Final("1000002", report)["Fte:245"].Should().Be(0m);
    }

    [Fact]
    public void Deans_office_pool_is_prorated_on_the_amounts_after_credits()
    {
        var report = Calculate(
            associated:
            [
                Exp("1000001", "220", 300m, "AARE"),
                Exp("1000002", "220", -100m, "AARE"),
            ],
            pool: [new SfnAmount(AmountKind.Expenses, "220", 80m)]);

        // 1000001 carries 200 after the credit and 1000002 carries 0, so the
        // whole pool goes to 1000001.
        report.Pools.Should().ContainSingle().Which.Basis.Should().Be(200m);
        Final("1000001", report)["Expenses:220"].Should().Be(280m);
        Final("1000002", report)["Expenses:220"].Should().Be(0m);
        report.Clamped.Should().BeEmpty();
    }

    [Fact]
    public void A_negative_deans_office_pool_can_still_leave_a_value_below_0()
    {
        var report = Calculate(
            associated: [Exp("1000001", "220", 10m)],
            pool: [new SfnAmount(AmountKind.Expenses, "220", -30m)]);

        report.Clamped.Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new ClampedValueDto("1000001", "CA-D-ABC-0001-H", "Expenses", "220", -20m));
        Final("1000001", report).Should().NotContainKey("Expenses:220");
    }

    [Fact]
    public void Fte_pool_is_prorated_by_fte_in_the_same_job_sfn()
    {
        var report = Calculate(
            associated: [Fte("1000001", "242", 1.0m), Fte("1000002", "242", 3.0m), Fte("1000002", "241", 1m)],
            pool: [new SfnAmount(AmountKind.Fte, "242", 0.4m)]);

        Final("1000001", report)["Fte:242"].Should().Be(1.1m);
        Final("1000002", report)["Fte:242"].Should().Be(3.3m);
        Final("1000002", report)["Fte:241"].Should().Be(1m);
    }

    [Fact]
    public void A_pool_in_an_sfn_no_project_has_is_listed_and_not_allocated()
    {
        var report = Calculate(
            associated: [Exp("1000001", "201", 10m)],
            pool: [new SfnAmount(AmountKind.Expenses, "209", 25m)]);

        report.Pools.Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new DeansOfficePoolDto("Expenses", "209", "", 25m, 0m, 0m));
        report.Proration.Should().BeEmpty();
    }

    [Fact]
    public void Pools_sum_across_rows_and_skip_zero()
    {
        var report = Calculate(
            associated: [Exp("1000001", "220", 10m)],
            pool:
            [
                new SfnAmount(AmountKind.Expenses, "220", 5m),
                new SfnAmount(AmountKind.Expenses, " 220 ", 5m),
                new SfnAmount(AmountKind.Expenses, "221", 5m),
                new SfnAmount(AmountKind.Expenses, "221", -5m),
            ]);

        report.Pools.Should().ContainSingle().Which.Pool.Should().Be(10m);
        Final("1000001", report)["Expenses:220"].Should().Be(20m);
    }

    [Fact]
    public void Uploads_are_added_after_proration_and_are_not_part_of_the_basis()
    {
        var report = Calculate(
            associated: [Exp("1000001", "220", 100m), Exp("1000002", "220", 100m)],
            pool: [new SfnAmount(AmountKind.Expenses, "220", 50m)],
            fieldStation: [Exp("1000001", "22F", 1234.4m)],
            ce: [Exp("1000002", "220", 1000m), Fte("1000002", "241", 0.25m)]);

        Final("1000001", report)["Expenses:220"].Should().Be(125m);
        Final("1000001", report)["Expenses:22F"].Should().Be(1234m);
        Final("1000002", report)["Expenses:220"].Should().Be(1125m);
        Final("1000002", report)["Fte:241"].Should().Be(0.3m);
        report.Initial.Should().AllSatisfy(row => row.Values.Keys.Should().NotContain("Expenses:22F"));
    }

    [Fact]
    public void An_upload_for_a_project_not_on_the_list_is_left_out_and_listed()
    {
        var report = Calculate(
            fieldStation: [Exp("1000001", "22F", 100m), Exp("9999999", "22F", 1500.4m)],
            ce: [Exp(" 9999999 ", "220", 1000m), Fte("9999999", "241", 0.25m)]);

        report.Final.Select(row => row.AccessionNumber).Should().Equal("1000001", "1000002");
        report.Columns.Select(column => column.Key).Should().Equal("Expenses:22F");
        report.NotOnProjectList.Should().BeEquivalentTo(
            new[]
            {
                new OffListUploadDto("9999999", "CE Specialists", "Expenses", "220", 1000m),
                new OffListUploadDto("9999999", "CE Specialists", "Fte", "241", 0.3m),
                new OffListUploadDto("9999999", "Field Station", "Expenses", "22F", 1500m),
            },
            options => options.WithStrictOrdering());
    }

    [Fact]
    public void Final_rounds_dollars_whole_and_fte_to_one_decimal_away_from_zero()
    {
        var report = Calculate(
            associated: [Exp("1000001", "201", 10.5m), Exp("1000001", "202", 10.49m), Fte("1000001", "241", 0.25m)]);

        Final("1000001", report).Should().BeEquivalentTo(new Dictionary<string, decimal>
        {
            ["Expenses:201"] = 11m,
            ["Expenses:202"] = 10m,
            ["Fte:241"] = 0.3m,
        });
        report.Final.Single(row => row.AccessionNumber == "1000001").TotalExpenses.Should().Be(21m);
    }

    [Fact]
    public void Final_lists_every_project_even_without_amounts()
    {
        var report = Calculate(associated: [Exp("1000001", "201", 10m)]);

        report.Final.Select(row => row.AccessionNumber).Should().Equal("1000001", "1000002");
        report.Final.Single(row => row.AccessionNumber == "1000002").Values.Should().BeEmpty();
    }

    [Fact]
    public void A_small_negative_that_rounds_to_zero_is_not_listed()
    {
        var report = Calculate(associated: [Exp("1000001", "201", -0.4m)]);

        report.Clamped.Should().BeEmpty();
        Final("1000001", report).Should().ContainKey("Expenses:201").WhoseValue.Should().Be(0m);
    }

    [Fact]
    public void Columns_are_fund_sfns_then_job_sfns_in_code_order_with_labels()
    {
        var report = Calculate(
            associated: [Fte("1000001", "241", 1m), Exp("1000001", "221", 1m), Exp("1000001", "201", 1m)],
            fieldStation: [Exp("1000001", "22F", 1m)],
            labels: new Dictionary<string, string> { ["201"] = "Hatch Funds" });

        report.Columns.Select(column => column.Key).Should().Equal("Expenses:201", "Expenses:221", "Expenses:22F", "Fte:241");
        report.Columns.Select(column => column.Label).Should().Equal("Hatch Funds", "", "Field Station", "Scientist");
    }

    [Fact]
    public void Accessions_match_without_case_or_padding()
    {
        var report = Calculate(associated: [Exp(" 1000001 ", "201", 10m), Exp("1000001", "201", 5m)]);

        report.Initial.Should().ContainSingle().Which.Values["Expenses:201"].Should().Be(15m);
    }

    [Fact]
    public void An_association_with_no_sfn_gets_its_own_column()
    {
        var report = Calculate(associated: [Exp("1000001", "", 10m)]);

        report.Columns.Should().ContainSingle().Which.Sfn.Should().Be(FinalReportCalculator.NoSfn);
    }

    private static IReadOnlyDictionary<string, decimal> Final(string accession, FinalReportDto report) =>
        report.Final.Single(row => row.AccessionNumber == accession).Values;

    private static ProjectSfnAmount Exp(string accession, string sfn, decimal amount, string? orgR = null) =>
        new(accession, AmountKind.Expenses, sfn, amount, orgR);

    private static ProjectSfnAmount Fte(string accession, string sfn, decimal amount, string? orgR = null) =>
        new(accession, AmountKind.Fte, sfn, amount, orgR);

    private static FinalReportDto Calculate(
        IReadOnlyList<ProjectSfnAmount>? associated = null,
        IReadOnlyList<SfnAmount>? pool = null,
        IReadOnlyList<ProjectSfnAmount>? fieldStation = null,
        IReadOnlyList<ProjectSfnAmount>? ce = null,
        IReadOnlyDictionary<string, string>? labels = null) =>
        FinalReportCalculator.Calculate(
            new FinalReportInputs(
                TwoProjects,
                associated ?? [],
                pool ?? [],
                fieldStation ?? [],
                ce ?? [],
                labels ?? new Dictionary<string, string>()),
            PulledAt);
}
