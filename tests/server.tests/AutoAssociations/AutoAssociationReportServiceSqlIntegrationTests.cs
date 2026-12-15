using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Server.AutoAssociations;
using Server.Models.AutoAssociations;
using Server.Tests.SqlIntegration;

namespace Server.Tests.AutoAssociations;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class AutoAssociationReportServiceSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    private static readonly DateTime CycleStart = new(2024, 10, 1);
    private static readonly DateTime CycleEnd = new(2025, 9, 30);

    [Fact]
    public async Task Build_report_is_null_before_a_build_and_populated_after()
    {
        await fixture.ClearDataTablesAsync();
        var service = CreateService();

        (await service.GetBuildAsync(CancellationToken.None)).Should().BeNull();

        await SeedAndBuildAsync();
        var build = await service.GetBuildAsync(CancellationToken.None);

        build.Should().NotBeNull();
        build!.CycleStart.Should().Be(new DateOnly(2024, 10, 1));
        build.CycleEnd.Should().Be(new DateOnly(2025, 9, 30));
        build.BuiltAt.Offset.Should().Be(TimeSpan.Zero);
        build.BuiltAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
        build.SummaryRows.Should().Be(8);
        build.AssociationRows.Should().Be(14);
        build.ExcludedProjects.Should().Be(2);
        build.Misclassified204Rows.Should().Be(0);
    }

    [Fact]
    public async Task Excluded_projects_list_204_projects_under_100_with_their_ae_projects()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        var rows = await CreateService().GetExcludedProjectsAsync(CancellationToken.None);

        rows.Select(row => (row.AccessionNumber, row.NifaProjectNumber, row.AeProjects, row.Total)).Should().Equal(
            ("1000009", "CA-D-ABC-1009-CG", "AE-Z", 0m),
            ("1000010", "CA-D-ABC-1010-CG", "AE-S", 80m));
        rows[1].Title.Should().Be("Small grant");
        rows[1].ProjectDirector.Should().Be("PI Seven");
    }

    [Fact]
    public async Task Fte_over_one_lists_employees_whose_summary_fte_exceeds_one_point_one()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        var rows = await CreateService().GetFteOverOneAsync(CancellationToken.None);

        var row = rows.Should().ContainSingle().Subject;
        row.EmployeeId.Should().Be("E1");
        row.EmployeeName.Should().Be("PI One");
        row.Fte.Should().Be(1.300000m);
    }

    [Fact]
    public async Task Fte_report_applies_strict_decimal_threshold_after_summing_adjustments()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync("""
            INSERT INTO [data].[ExpenseSummary] ([Source], [OrgR], [EmployeeId], [Expenses], [Fte])
            VALUES
                ('UCPath', 'ADNO', 'E1', 100, 1.000000),
                ('UCPath', 'ADNO', 'E2', 100, 1.100000),
                ('UCPath', 'ADNO', 'E3', 100, 1.100001),
                ('UCPath', 'ADNO', 'E4', 100, 1.300000),
                ('UCPath', 'ADNO', 'E4', -10, -0.200000),
                ('UCPath', 'ADNO', 'E5', 100, 1.500000),
                ('UCPath', 'ADNO', 'E5', -10, -0.200000),
                ('UCPath', 'ADNO', NULL, 100, 5.000000),
                ('AE', 'ADNO', 'E6', 100, 4.000000);
            """);

        var rows = await CreateService().GetFteOverOneAsync(CancellationToken.None);

        rows.Select(row => (row.EmployeeId, row.Fte)).Should().Equal(
            ("E5", 1.300000m), ("E3", 1.100001m));
    }

    [Fact]
    public async Task Pi_fte_adjustments_is_empty_when_no_pi_sits_on_line_242()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        var rows = await CreateService().GetPiFteAdjustmentsAsync(CancellationToken.None);

        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Pi_fte_adjustments_lists_pi_payroll_moved_from_242_by_employee_and_job_code()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[StaffTypes] ([StaffTypeCode], [FteSfn], [Description]) VALUES ('SUPP', '242', 'Professional Support');
            INSERT INTO [data].[Titles] ([TitleCode], [StaffTypeCode], [Name])
            VALUES ('3300', 'SUPP', 'Specialist'), ('3310', 'SUPP', 'Associate Specialist');

            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account],
                 [Purpose], [Program], [Project], [Activity], [ErnCode], [EmployeeId], [EmployeeName], [PositionNumber], [JobCode],
                 [Hours], [Amount], [CalculatedFte], [PayPeriodEndDate], [FringeBenefitSalaryCd],
                 [FiscalYear], [Period], [EmpRcd], [EffSeq], [ExcludedByDate], [AccountNotInAE])
            VALUES
                ('ucp-13u02-e2-3300', '3310', '13U02', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E2', 'PI Two',   'POS2', '3300', 10, 100, 0.100000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-201-e2-3300',   '3310', 'F201',  'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E2', 'PI Two',   'POS2', '3300', 10, 40,  0.040000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-201-e2-3310',   '3310', 'F201',  'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E2', 'PI Two',   'POS2', '3310', 10, 25,  0.025000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-13u02-e8-3300', '3310', '13U02', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E8', 'Not A PI', 'POS8', '3300', 10, 70,  0.070000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var rows = await CreateService().GetPiFteAdjustmentsAsync(CancellationToken.None);

        // E2's two 3300 summary rows (13U02 and F201) collapse to one line. E2's
        // own 1234 payroll is on a 241 title, E1 is on 241 and E8 is not a PI.
        rows.Should().Equal(
            new PiFteAdjustmentDto("E2", "PI Two", "3300", "Specialist", "242", "241", 140m, 0.140000m, 2),
            new PiFteAdjustmentDto("E2", "PI Two", "3310", "Associate Specialist", "242", "241", 25m, 0.025000m, 1));
    }

    [Fact]
    public async Task Pre_association_totals_group_by_orgr_department_fund_sfn_and_job_sfn()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        // Payroll on a second FTE line under the same OrgR, department and fund SFN.
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[StaffTypes] ([StaffTypeCode], [FteSfn], [Description]) VALUES ('TECH', '243', 'Technical Support');
            INSERT INTO [data].[Titles] ([TitleCode], [StaffTypeCode], [Name]) VALUES ('4460', 'TECH', 'Lab Assistant');
            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account],
                 [Purpose], [Program], [Project], [Activity], [ErnCode], [EmployeeId], [EmployeeName], [PositionNumber], [JobCode],
                 [Hours], [Amount], [CalculatedFte], [PayPeriodEndDate], [FringeBenefitSalaryCd],
                 [FiscalYear], [Period], [EmpRcd], [EffSeq], [ExcludedByDate], [AccountNotInAE])
            VALUES
                ('ucp-201-tech', '3310', 'F201', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E4', 'Lab Tech', 'POS4', '4460', 10, 30, 0.030000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var rows = await CreateService().GetPreAssociationTotalsAsync(CancellationToken.None);

        rows.Select(row => (row.OrgR, row.FinancialDepartment, row.ExpenseSfn, row.FteSfn, row.Expenses, row.Fte)).Should().Equal(
            ("AAAA", "D1", "201", null, 90m, 0m),
            ("AAAA", "D1", "201", "241", 660m, 0.660000m),
            ("AAAA", "D1", "201", "243", 30m, 0.030000m),
            ("AAAA", "D1", "202", "241", 200m, 0.200000m),
            ("AAAA", "D1", "204", null, 1380m, 0m),
            ("AAAA", "D1", "220", "241", 540m, 0.500000m));
        rows[0].SfnLabel.Should().Be("Hatch");
        rows[0].FinancialDepartmentName.Should().Be("Dept One");
    }

    [Fact]
    public async Task Rule_204_report_lists_associated_projects_and_the_unassociated_remainder_with_reasons()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        var report = await CreateService().GetRule204Async(CancellationToken.None);

        report.Projects.Select(p => (p.AccessionNumber, p.AeProjects, p.Expenses, p.Fte)).Should().Equal(
            ("1000001", "AE-A", 500m, 0m),
            ("1000002", "AE-A", 500m, 0m),
            ("1000007", "AE-B", 300m, 0m));
        report.Projects[0].Title.Should().Be("Shared grant A");
        report.Projects[0].ProjectDirector.Should().Be("PI One");

        report.Unassociated.Select(u => (u.Project, u.Expenses, u.Reason)).Should().BeEquivalentTo(new[]
        {
            ("AE-S", 80m, "ProjectExcluded"),
        });
        report.Unassociated.Should().OnlyContain(u => u.Source == "AE" && u.OrgR == "AAAA" && u.ExpenseSfn == "204");
        report.Unassociated.Should().OnlyContain(u => u.Account == "A1" && u.FteSfn == null);
        report.Unassociated.Should().NotContain(u => u.Project == "AE-ZZ");
        report.Misclassified.Should().BeEmpty();
    }

    [Fact]
    public async Task Rule_20x_report_groups_by_sfn_with_a_pi_breakdown_and_lists_the_remainder()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        var report = await CreateService().GetRule20xAsync(CancellationToken.None);

        // The $90 AE Hatch row has no employee; it is pro-rated 300/300/60
        // across the 201 projects rule 20x placed F201 money on in D1.
        report.Sfns.Select(s => (s.Sfn, s.Label, s.Expenses, s.ProratedExpenses, s.TotalExpenses, s.Fte, s.TotalFte, s.ProjectCount)).Should().Equal(
            ("201", "Hatch", 660m, 90m, 750m, 0.660000m, 0.660000m, 3),
            ("202", "Multi-State", 200m, 0m, 200m, 0.200000m, 0.200000m, 1),
            ("205", null, 0m, 0m, 0m, 0m, 0m, 0));
        report.Sfns[0].Pis.Select(p => (p.EmployeeId, p.EmployeeName, p.ProjectCount, p.Expenses, p.Fte)).Should().Equal(
            ("E1", "PI One", 2, 600m, 0.600000m),
            ("E2", "PI Two", 1, 60m, 0.060000m));
        report.Sfns[0].Pis.Select(p => (p.EmployeeId, p.ProjectCount, p.Expenses, p.ProratedExpenses, p.TotalExpenses)).Should().Equal(
            ("E1", 2, 600m, 81.8182m, 681.8182m),
            ("E2", 1, 60m, 8.1818m, 68.1818m));
        report.Sfns[1].Pis.Should().ContainSingle().Which.EmployeeId.Should().Be("E1");
        report.Sfns[2].Pis.Should().BeEmpty();

        var remainder = report.Unassociated.Should().ContainSingle().Subject;
        remainder.Project.Should().Be("AE-C");
        remainder.ExpenseSfn.Should().Be("201");
        remainder.Expenses.Should().Be(90m);
        remainder.Reason.Should().Be("NoEmployee");
        remainder.Account.Should().Be("A1");
        remainder.FteSfn.Should().BeNull();
        remainder.ProratedProjectCount.Should().Be(3);
    }

    [Fact]
    public async Task Rule_20x_remainder_explains_an_employee_with_no_matching_sfn_project()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account],
                 [Purpose], [Program], [Project], [Activity], [ErnCode], [EmployeeId], [EmployeeName], [PositionNumber], [JobCode],
                 [Hours], [Amount], [CalculatedFte], [PayPeriodEndDate], [FringeBenefitSalaryCd],
                 [FiscalYear], [Period], [EmpRcd], [EffSeq], [ExcludedByDate], [AccountNotInAE])
            VALUES
                ('ucp-202-e2-noproject', '3310', 'F202', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E2', 'PI Two', 'POS2', '1234', 10, 33, 0.033000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var report = await CreateService().GetRule20xAsync(CancellationToken.None);

        report.Unassociated.Select(u => (u.EmployeeId, u.Expenses, u.Reason, u.ProratedProjectCount)).Should().Contain(("E2", 33m, "NoProject", 1));

        // E2's row is pro-rated onto E1's 202 project, so the share is credited to E1.
        var e1Multi = report.Sfns.Single(s => s.Sfn == "202").Pis.Should().ContainSingle().Subject;
        (e1Multi.EmployeeId, e1Multi.ProratedExpenses, e1Multi.ProratedFte, e1Multi.TotalExpenses, e1Multi.TotalFte)
            .Should().Be(("E1", 33m, 0.033000m, 233m, 0.233000m));
    }

    [Fact]
    public async Task Rule_20x_remainder_lists_rows_with_no_match_first()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[SegmentClassifications] ([SegmentType], [Code], [Description], [IncludeInReport], [Sfn])
            VALUES ('FinancialDepartment', 'D2', 'Dept two', 1, NULL), ('Fund', 'F201B', 'Second Hatch fund', 1, '201');
            INSERT INTO [data].[OrgRFinancialDepartments] ([FinancialDepartment], [OrgR]) VALUES ('D2', 'AAAA');
            INSERT INTO [data].[AETransactions]
                ([Reference], [Entity], [Fund], [FinancialDepartment], [Account], [Activity], [Purpose], [Project], [PeriodName], [Amount], [ExcludedByDate], [AccountInUcPath])
            VALUES ('ae-201b-d2', '3310', 'F201B', 'D2', 'A1', 'AC1', 'P1', 'AE-C', 'Nov-24', 15, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var report = await CreateService().GetRule20xAsync(CancellationToken.None);

        // No rule 20x money sits on F201B in any department, so that row has nothing to follow.
        report.Unassociated.Where(u => u.ExpenseSfn == "201")
            .Select(u => (u.Fund, u.FinancialDepartment, u.Expenses, u.ProratedProjectCount))
            .Should().Equal(("F201B", "D2", 15m, 0), ("F201", "D1", 90m, 3));
    }

    [Fact]
    public async Task Rule_220_report_lists_prorated_projects_and_an_empty_remainder()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        var report = await CreateService().GetRule220Async(CancellationToken.None);

        report.Projects.Select(p => (p.AccessionNumber, p.Expenses, p.Fte)).Should().Equal(
            ("1000001", 135m, 0.125000m),
            ("1000003", 135m, 0.125000m),
            ("1000004", 135m, 0.125000m),
            ("1000005", 135m, 0.125000m));
        report.Projects[1].Title.Should().Be("Hatch one");
        report.Unassociated.Should().BeEmpty();
    }

    [Fact]
    public async Task Rule_220_remainder_explains_every_unassociated_13u02_expense()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[AETransactions]
                ([Reference], [Entity], [Fund], [FinancialDepartment], [Account], [Activity], [Purpose], [Project], [PeriodName], [Amount], [ExcludedByDate], [AccountInUcPath])
            VALUES ('ae-13u02', '3310', '13U02', 'D1', 'A1', 'AC1', 'P1', 'AE-C', 'Nov-24', 45, 0, 0);

            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account],
                 [Purpose], [Program], [Project], [Activity], [ErnCode], [EmployeeId], [EmployeeName], [PositionNumber], [JobCode],
                 [Hours], [Amount], [CalculatedFte], [PayPeriodEndDate], [FringeBenefitSalaryCd],
                 [FiscalYear], [Period], [EmpRcd], [EffSeq], [ExcludedByDate], [AccountNotInAE])
            VALUES
                ('ucp-13u02-nobody', '3310', '13U02', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E8', 'No Projects', 'POS8', '1234', 10, 100, 0.100000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-13u02-e1-no-line', '3310', '13U02', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E1', 'PI One', 'POS1', NULL, 10, 70, 0.070000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var report = await CreateService().GetRule220Async(CancellationToken.None);

        report.Unassociated.Select(u => (u.EmployeeId, u.Expenses, u.Reason)).Should().BeEquivalentTo(new[]
        {
            ((string?)null, 45m, "NoEmployee"),
            ("E1", 70m, "NoFteLine"),
            ("E8", 100m, "NoProject"),
        });
        report.Unassociated.Should().OnlyContain(u => u.ExpenseSfn == "220" && u.Fund == "13U02");
        report.Unassociated.Should().OnlyContain(u => u.ProratedProjectCount == null);
        // The AE row has no job, E1's row has no job code, and E8's title is on line 241.
        report.Unassociated.Select(u => (u.EmployeeId, u.FteSfn, u.Account)).Should().BeEquivalentTo(new[]
        {
            ((string?)null, (string?)null, "A1"),
            ("E1", null, "A1"),
            ("E8", "241", "A1"),
        });
    }

    [Fact]
    public async Task W106_travel_report_lists_the_set_aside_transactions_and_totals_leave_them_out()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();
        var totalsBefore = (await CreateService().GetPreAssociationTotalsAsync(CancellationToken.None)).Sum(t => t.Expenses);

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[SegmentClassifications] ([SegmentType], [Code], [Description], [IncludeInReport], [Sfn])
            VALUES ('Fund', '21014', 'Multi-state 14', 1, '202');
            INSERT INTO [data].[AETransactions]
                ([Reference], [Entity], [Fund], [FinancialDepartment], [Account], [Activity], [Purpose], [Project], [PeriodName], [JournalAcctDate], [JournalLineDescription], [Amount], [ExcludedByDate], [AccountInUcPath])
            VALUES
                ('ae-w106-a', '3310', '21014', 'D1', 'A1', 'AC1', 'P1', '0000000000', 'Nov-24', '2024-11-12', 'W106 meeting airfare', 120, 0, 0),
                ('ae-w106-b', '3310', '21014', 'D1', 'A1', 'AC1', 'P1', '0000000000', 'Dec-24', '2024-12-03', 'W106 meeting hotel', 80, 0, 0),
                ('ae-w106-out', '3310', '21014', 'D1', 'A1', 'AC1', 'P1', '0000000000', 'Dec-23', '2023-12-03', 'Before the cycle', 999, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var report = await CreateService().GetW106TravelAsync(CancellationToken.None);

        report.Total.Should().Be(200m);
        report.Transactions.Select(t => (t.Source, t.Date, t.Description, t.Amount)).Should().Equal(
            ("AE", new DateOnly(2024, 11, 12), "W106 meeting airfare", 120m),
            ("AE", new DateOnly(2024, 12, 3), "W106 meeting hotel", 80m));
        (await CreateService().GetPreAssociationTotalsAsync(CancellationToken.None)).Sum(t => t.Expenses).Should().Be(totalsBefore);
        (await CreateService().GetRule20xAsync(CancellationToken.None)).Unassociated.Should().NotContain(u => u.Fund == "21014");
    }

    [Fact]
    public async Task W106_travel_transactions_come_from_the_build_so_they_reconcile_with_the_total()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAndBuildAsync();

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[SegmentClassifications] ([SegmentType], [Code], [Description], [IncludeInReport], [Sfn])
            VALUES ('Fund', '21014', 'Multi-state 14', 1, '202');
            INSERT INTO [data].[AETransactions]
                ([Reference], [Entity], [Fund], [FinancialDepartment], [Account], [Activity], [Purpose], [Project], [PeriodName], [JournalAcctDate], [JournalLineDescription], [Amount], [ExcludedByDate], [AccountInUcPath])
            VALUES ('ae-w106-a', '3310', '21014', 'D1', 'A1', 'AC1', 'P1', '0000000000', 'Nov-24', '2024-11-12', 'W106 meeting airfare', 120, 0, 0);
            -- November pay posted in fiscal 2025 period 6: accounting period Dec-24.
            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account],
                 [Purpose], [Program], [Project], [Activity], [ErnCode], [EmployeeId], [EmployeeName], [PositionNumber], [JobCode],
                 [Hours], [Amount], [CalculatedFte], [PayPeriodEndDate], [FringeBenefitSalaryCd],
                 [FiscalYear], [Period], [EmpRcd], [EffSeq], [ExcludedByDate], [AccountNotInAE])
            VALUES
                ('ucp-w106-nov', '3310', '21014', 'D1', 'D1', 'A1', 'P1', NULL, '0000000000', 'AC1', 'REG', 'E7', 'Traveler', 'POS7', '3300', 0, 50, 0, '2024-11-30', 'S', 2025, '6', 0, 0, 0, 0);
            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            INSERT INTO [data].[AETransactions]
                ([Reference], [Entity], [Fund], [FinancialDepartment], [Account], [Activity], [Purpose], [Project], [PeriodName], [JournalAcctDate], [JournalLineDescription], [Amount], [ExcludedByDate], [AccountInUcPath])
            VALUES ('ae-w106-late', '3110', '21014', 'D1', 'A1', 'AC1', 'P1', '0000000000', 'Dec-24', '2024-12-03', 'Imported after the build', 80, 0, 0);
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });

        var report = await CreateService().GetW106TravelAsync(CancellationToken.None);
        report.Total.Should().Be(170m);
        report.Transactions.Select(t => (t.Source, t.Date, t.AccountingPeriod, t.Amount)).Should().Equal(
            ("AE", new DateOnly(2024, 11, 12), "Nov-24", 120m),
            ("UCPath", new DateOnly(2024, 11, 30), "Dec-24", 50m));

        // A build made before the W106 rule flagged nothing: nothing to list.
        await connection.ExecuteAsync("UPDATE [data].[ExpenseSummary] SET [RuleExclusion] = NULL WHERE [RuleExclusion] = N'W106Travel';");
        report = await CreateService().GetW106TravelAsync(CancellationToken.None);
        report.Total.Should().Be(0m);
        report.Transactions.Should().BeEmpty();
    }

    internal AutoAssociationReportService CreateService()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DataConnection"] = fixture.ConnectionString,
            })
            .Build();
        return new AutoAssociationReportService(fixture.CreateDataDbContext(), configuration);
    }

    internal async Task SeedAndBuildAsync()
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[Sfns] ([Sfn], [Label]) VALUES ('201', 'Hatch'), ('202', 'Multi-State'), ('204', 'Grants'), ('220', 'State');

            INSERT INTO [data].[SegmentClassifications] ([SegmentType], [Code], [Description], [IncludeInReport], [Sfn])
            VALUES
                ('FinancialDepartment', 'D1', 'Dept', 1, NULL),
                ('Fund', 'F204',  'Grant fund', 1, '204'),
                ('Fund', 'F201',  'Hatch fund', 1, '201'),
                ('Fund', 'F202',  'Multi-state fund', 1, '202'),
                ('Fund', '13U02', 'State', 1, '220'),
                ('Account', 'A1', 'Account', 1, NULL),
                ('Activity', 'AC1', 'Activity', 1, NULL),
                ('Purpose', 'P1', 'Purpose', 1, NULL),
                ('Ern', 'REG', 'Regular', 1, NULL),
                ('Ern', 'BON', 'Bonus', 0, NULL);

            INSERT INTO [data].[ChartSegments] ([SegmentName], [Code], [Description], [ValueDesc])
            VALUES ('FinancialDepartment', 'D1', 'Dept One', 'D1 - Dept One');

            INSERT INTO [data].[StaffTypes] ([StaffTypeCode], [FteSfn], [Description]) VALUES ('PROF', '241', 'Professors');
            INSERT INTO [data].[Titles] ([TitleCode], [StaffTypeCode], [Name]) VALUES ('1234', 'PROF', 'Professor');

            INSERT INTO [data].[OrgRs] ([Code]) VALUES ('AAAA');
            INSERT INTO [data].[OrgRFinancialDepartments] ([FinancialDepartment], [OrgR]) VALUES ('D1', 'AAAA');

            INSERT INTO [data].[Projects]
                ([AccessionNumber], [NifaProjectNumber], [Title], [ProjectDirector], [UcpEmployeeId], [Is204], [Sfn], [AEProjectNumber])
            VALUES
                ('1000001', 'CA-D-ABC-1001-CG', 'Shared grant A',  'PI One',   'E1', 1, '204', 'AE-A'),
                ('1000002', 'CA-D-ABC-1002-CG', 'Shared grant B',  'PI Nine',  'E9', 1, '204', 'AE-A'),
                ('1000003', 'CA-D-ABC-1003-H',  'Hatch one',       'PI One',   'E1', 0, '201', NULL),
                ('1000004', 'CA-D-ABC-1004-H',  'Hatch two',       'PI One',   'E1', 0, '201', NULL),
                ('1000005', 'CA-D-ABC-1005-RR', 'Multi-state',     'PI One',   'E1', 0, '202', NULL),
                ('1000006', 'CA-D-ABC-1006-H',  'Hatch three',     'PI Two',   'E2', 0, '201', NULL),
                ('1000007', 'CA-D-ABC-1007-CG', 'Single grant',    'PI Three', 'E3', 1, '204', 'AE-B'),
                ('1000008', 'CA-D-ABC-1008-H',  'Hatch empty',     'PI Five',  'E5', 0, '201', NULL),
                ('1000009', 'CA-D-ABC-1009-CG', 'Empty grant',     'PI Six',   'E6', 1, '204', 'AE-Z'),
                ('1000010', 'CA-D-ABC-1010-CG', 'Small grant',     'PI Seven', 'E7', 1, '204', 'AE-S');

            INSERT INTO [data].[AETransactions]
                ([Reference], [Entity], [Fund], [FinancialDepartment], [Account], [Activity], [Purpose], [Project], [PeriodName], [Amount], [ExcludedByDate], [AccountInUcPath])
            VALUES
                ('ae-204-shared',        '3310', 'F204', 'D1', 'A1', 'AC1', 'P1', 'AE-A',  'Oct-24', 1000, 0, 0),
                ('ae-204-single',        '3310', 'F204', 'D1', 'A1', 'AC1', 'P1', 'AE-B',  'Nov-24', 300,  0, 0),
                -- AE-ZZ is off the 204 project list, so its $77 is excluded before the summary and reports.
                ('ae-204-misclassified', '3310', 'F204', 'D1', 'A1', 'AC1', 'P1', 'AE-ZZ', 'Nov-24', 77,   0, 0),
                ('ae-201-e1',            '3310', 'F201', 'D1', 'A1', 'AC1', 'P1', 'AE-C',  'Dec-24', 90,   0, 0),
                ('ae-zero-a',            '3310', 'F201', 'D1', 'A1', 'AC1', 'P1', 'AE-A',  'Dec-24', 10,   0, 0),
                ('ae-zero-b',            '3310', 'F201', 'D1', 'A1', 'AC1', 'P1', 'AE-A',  'Jan-25', -10,  0, 0),
                ('ae-204-small',         '3310', 'F204', 'D1', 'A1', 'AC1', 'P1', 'AE-S',  'Nov-24', 80,   0, 0);

            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account],
                 [Purpose], [Program], [Project], [Activity], [ErnCode], [EmployeeId], [EmployeeName], [PositionNumber], [JobCode],
                 [Hours], [Amount], [CalculatedFte], [PayPeriodEndDate], [FringeBenefitSalaryCd],
                 [FiscalYear], [Period], [EmpRcd], [EffSeq], [ExcludedByDate], [AccountNotInAE])
            VALUES
                ('ucp-201-e1',       '3310', 'F201',  'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E1', 'PI One', 'POS1', '1234', 10, 600, 0.600000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-202-e1',       '3310', 'F202',  'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E1', 'PI One', 'POS1', '1234', 10, 200, 0.200000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-13u02-e1',     '3310', '13U02', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E1', 'PI One', 'POS1', '1234', 10, 500, 0.500000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-13u02-e1-bon', '3310', '13U02', 'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'BON', 'E1', 'PI One', 'POS1', '1234', 10, 40,  0.400000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0),
                ('ucp-201-e2',       '3310', 'F201',  'D1', 'D1', 'A1', 'P1', NULL, 'AE-C', 'AC1', 'REG', 'E2', 'PI Two', 'POS2', '1234', 10, 60,  0.060000, '2024-11-15', 'S', 2025, '5', 0, 0, 0, 0);

            EXEC [data].[BuildAutoAssociations] @cycleStart, @cycleEnd;
            """,
            new { cycleStart = CycleStart, cycleEnd = CycleEnd });
    }
}
