using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Server.FinalReports;

namespace Server.Tests.SqlIntegration;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class FinalReportServiceSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    private static readonly DateTimeOffset PulledAt = new(2026, 12, 17, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Builds_the_report_from_the_pull_and_the_uploads()
    {
        await fixture.ClearDataTablesAsync();
        await ExecuteAsync(
            """
            INSERT INTO [data].[Sfns] ([Sfn], [Label]) VALUES (N'220', N'State Appropriations');
            INSERT INTO [data].[Projects] ([AccessionNumber], [NifaProjectNumber], [ProjectDirector], [Is204], [Sfn], [AEProjectNumber]) VALUES
                ('1000001', 'CA-D-ABC-0001-H', 'Smith, A', 0, '201', NULL),
                ('1000002', 'CA-D-ABC-0002-CG', 'Jones, B', 1, '204', 'GLABC0002'),
                ('1000002', 'CA-D-ABC-0002-CG', 'Jones, B', 1, '204', 'GLABC0003'),
                ('1000003', 'CA-D-ABC-0003-H', 'Lee, C', 0, '201', NULL);
            INSERT INTO [data].[FinalExpenses] ([ExpenseID], [OrgR], [Entity], [Exp_SFN], [Expenses], [FTE_SFN], [FTE]) VALUES
                (1, 'AABC', 3110, '220', 300.00, '241', 0.6000),
                (2, 'AABC', 3110, '220', 100.00, '241', 0.2000),
                -- Dean's office: one left alone, one partly associated.
                (3, 'ADNO', 3110, '220', 40.00, '241', 0.1000),
                (4, 'ACL2', 3110, '220', 60.00, '241', 0.0000);
            INSERT INTO [data].[FinalAssociations] ([ExpenseID], [OrgR], [Accession], [Expenses], [FTE], [Source]) VALUES
                (1, 'AABC', '1000001', 300, 0.6, N'AssociationsApp'),
                (2, 'AABC', '1000002', 100, 0.2, N'AssociationsApp'),
                (4, 'ACL2', '1000002', 20, 0, N'AssociationsApp');
            INSERT INTO [data].[ad419_FieldStationExpenses] ([ProjectAccessionNum], [FieldStationCharge]) VALUES ('1000001', 1500.40);
            INSERT INTO [data].[ad419_CESpecialists]
                ([DeptLevelOrg], [ProjectAccessionNum], [PercentCeEffort], [FullAnnualPayRate], [FTE], [Exp SFN], [FTE SFN]) VALUES
                ('AABC', '1000003', 0.5, 100000, 0.8, '220', '241');
            """);

        var report = await Service().GetReportAsync(PulledAt, CancellationToken.None);

        report.Initial.Select(row => row.AccessionNumber).Should().Equal("1000001", "1000002");
        report.Initial.Single(row => row.AccessionNumber == "1000002").Values["Expenses:220"].Should().Be(120m);

        // Pool: 40 + (60 - 20) dollars and 0.1 FTE, spread 300:120 and 0.6:0.2.
        report.Pools.Should().HaveCount(2);
        report.Pools.Single(pool => pool.Kind == "Expenses").Should().Match<Server.Models.FinalReports.DeansOfficePoolDto>(
            pool => pool.Pool == 80m && pool.Basis == 420m && pool.Allocated == 80m && pool.Label == "State Appropriations");
        report.Pools.Single(pool => pool.Kind == "Fte").Pool.Should().Be(0.1m);

        var final = report.Final.ToDictionary(row => row.AccessionNumber);
        final.Keys.Should().Equal("1000001", "1000002", "1000003");
        final["1000001"].Values["Expenses:220"].Should().Be(357m);
        final["1000001"].Values["Expenses:22F"].Should().Be(1500m);
        final["1000001"].Values["Fte:241"].Should().Be(0.7m);
        final["1000002"].Values["Expenses:220"].Should().Be(143m);
        final["1000002"].Is204.Should().BeTrue();
        final["1000003"].Values["Expenses:220"].Should().Be(40000m);
        final["1000003"].Values["Fte:241"].Should().Be(0.4m);
        report.Unplaced.Should().BeEmpty();
    }

    [Fact]
    public async Task Lists_a_final_value_the_workbook_has_no_column_for()
    {
        await fixture.ClearDataTablesAsync();
        await ExecuteAsync(
            """
            INSERT INTO [data].[Projects] ([AccessionNumber], [NifaProjectNumber], [Is204], [Sfn]) VALUES
                ('1000001', 'CA-D-ABC-0001-CG', 1, '204');
            INSERT INTO [data].[ad419_CESpecialists]
                ([DeptLevelOrg], [ProjectAccessionNum], [PercentCeEffort], [FullAnnualPayRate], [FTE], [Exp SFN], [FTE SFN]) VALUES
                ('AABC', '1000001', 1, 1000, 1, 'XYZ', '241');
            """);

        var report = await Service().GetReportAsync(PulledAt, CancellationToken.None);

        report.Unplaced.Should().ContainSingle().Which.Sfn.Should().Be("XYZ");
    }

    [Fact]
    public async Task A_project_is_204_by_its_effective_sfn_not_the_imported_flag()
    {
        // Project Identification's SFN override lands in Projects.Sfn; the
        // imported Is204 flag does not follow it.
        await fixture.ClearDataTablesAsync();
        await ExecuteAsync(
            """
            INSERT INTO [data].[Projects] ([AccessionNumber], [NifaProjectNumber], [Is204], [Sfn]) VALUES
                ('1000001', 'CA-D-ABC-0001-CG', 0, '204'),
                ('1000002', 'CA-D-ABC-0002-H', 1, '201');
            INSERT INTO [data].[ad419_CESpecialists]
                ([DeptLevelOrg], [ProjectAccessionNum], [PercentCeEffort], [FullAnnualPayRate], [FTE], [Exp SFN], [FTE SFN]) VALUES
                ('AABC', '1000001', 1, 300, 0, '204', '241'),
                ('AABC', '1000002', 1, 100, 0, '220', '241');
            """);

        var report = await Service().GetReportAsync(PulledAt, CancellationToken.None);

        var final = report.Final.ToDictionary(row => row.AccessionNumber);
        final["1000001"].Is204.Should().BeTrue();
        final["1000002"].Is204.Should().BeFalse();
        report.Reeport.Rows.Select(row => row.AccessionNumber).Should().Equal("1000001");
        report.Nrs.Rows.Select(row => row.AccessionNumber).Should().Equal("1000002");
        report.Unplaced.Should().BeEmpty();
    }

    private FinalReportService Service() =>
        new(fixture.CreateDataDbContext(), new ConfigurationBuilder().Build());

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(sql);
    }
}
