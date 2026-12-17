using System.Security.Claims;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Server.AssociationsApp;
using Server.Core.Domain;

namespace Server.Tests.SqlIntegration;

/// <summary>
/// The whole write with nothing faked but the linked server: the real views,
/// reader, fitting, store and swap, from the data database into a stand-in
/// Associations app database with donbot's real table definitions.
/// </summary>
[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class AssociationsAppWriteEndToEndSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("name", "Shannon Taylor")], "Test"));

    [Fact]
    public async Task Write_moves_the_cycle_into_the_associations_app()
    {
        await fixture.ClearDataTablesAsync();
        await SeedCycleAsync();
        var options = await AssociationsAppTargetDatabase.CreateAsync(fixture);
        await using var appDb = TestDbContextFactory.CreateInMemory();
        var run = new WorkflowRun { FiscalYear = "FY26", CycleStart = new DateOnly(2025, 10, 1), CycleEnd = new DateOnly(2026, 9, 30), IsCurrent = true };
        appDb.WorkflowRuns.Add(run);
        await appDb.SaveChangesAsync();
        await using var dataDb = fixture.CreateDataDbContext();
        var store = new LinkedServerAssociationsAppStore(
            Options.Create(options),
            new ConfigurationBuilder().Build(),
            NullLogger<LinkedServerAssociationsAppStore>.Instance);
        var writer = new AssociationsAppWriter(
            appDb,
            new AssociationsAppSource(dataDb),
            store,
            new SqlFinalDataStore(dataDb, new ConfigurationBuilder().Build()),
            new AssociationsAppWriteLock(),
            NullLogger<AssociationsAppWriter>.Instance);

        var write = await writer.WriteAsync(run, User, AssociationsAppWriteKind.Confirm, false, CancellationToken.None);

        write.Succeeded.Should().BeTrue();
        write.ProjectRows.Should().Be(2);
        write.ProjXOrgRRows.Should().Be(3);
        write.ExpenseRows.Should().Be(4);
        write.AssociationRows.Should().Be(2);
        write.OrgRFinancialDepartmentRows.Should().Be(1);
        // decimal(16,2) on donbot: 100.005 is written as 100.01.
        write.ExpenseTotal.Should().Be(100.01m + 60m + 80m + 40m);
        write.AssociationTotal.Should().Be(160.005m);
        write.Truncations.Should().Be("{\"Project.Title\":1}");

        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.QuerySingleAsync<int>("SELECT FiscalYear FROM dbo.CurrentFiscalYear")).Should().Be(2026);

        var projects = (await connection.QueryAsync<(string Accession, string Project, int IdProject, string Inv1, int TitleLength, bool Is204, string StatusCd)>(
            "SELECT Accession, Project, idProject, inv1, LEN(Title), Is204, StatusCd FROM dbo.Project ORDER BY Accession")).ToList();
        projects.Should().Equal(
            ("1000001", "CA-D-ABC-1001-CG", 1, "Doe, Jane", 512, true, "A"),
            ("1000003", "CA-D-ABC-1003-H", 2, "Roe, Rick", 5, false, "A"));

        // The under $100 project is in neither table.
        (await connection.QueryAsync<(string, string)>("SELECT Accession, OrgR FROM dbo.ProjXOrgR ORDER BY Accession, OrgR"))
            .Should().Equal(("1000001", "AAAA"), ("1000003", "AAAA"), ("1000003", "BBBB"));

        var expenses = (await connection.QueryAsync<(string Project, decimal Expenses, int IsAssociated, int IsAssociable, string Description, string OrgR)>(
            """
            SELECT ISNULL(Project, ''), Expenses, CAST(isAssociated AS INT), CAST(isAssociable AS INT), Project_Description, OrgR
            FROM dbo.AllAE_Expenses ORDER BY ExpenseID
            """)).ToList();
        expenses.Should().Equal(
            ("AE-A", 100.01m, 1, 0, "Project A", "AAAA"),   // auto-associated
            ("", 60m, 1, 0, "", "ADNO"),                    // auto-associated, Associate Dean
            ("AE-S", 80m, 0, 0, "", "AAAA"),                // on the under $100 project
            ("AE-X", 40m, 0, 1, "", "AAAA"));               // left for manual association

        (await connection.QueryAsync<(string, string, double)>("SELECT OrgR, Accession, Expenses FROM dbo.Associations ORDER BY Expenses"))
            .Should().Equal(("ADNO", "1000003", 60d), ("AAAA", "1000001", 100.005d));
        (await connection.QueryAsync<(int, string, double, string)>(
            "SELECT Entity, OrgR, FiscalYear, AEFinancialdepartment FROM dbo.OrgR_x_FinancialDepartment"))
            .Should().Equal((3110, "AAAA", 2026d, "ABC001"));
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE name LIKE 'Load[_]%'")).Should().Be(0);

        // A manual association in AD419 Next, then a reset: it asks, then wipes it.
        await connection.ExecuteAsync(
            "INSERT INTO dbo.Associations (ExpenseID, OrgR, Accession, Expenses, FTE) SELECT ExpenseID, 'AAAA', '1000001', 40, 0 FROM dbo.AllAE_Expenses WHERE Project = 'AE-X'");
        (await writer.GetStatusAsync(run, CancellationToken.None)).ManualAssociationCount.Should().Be(1);

        var withoutFlag = () => writer.WriteAsync(run, User, AssociationsAppWriteKind.Reset, false, CancellationToken.None);
        (await withoutFlag.Should().ThrowAsync<ManualAssociationsConfirmationRequiredException>()).Which.Count.Should().Be(1);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Associations")).Should().Be(3);

        var reset = await writer.WriteAsync(run, User, AssociationsAppWriteKind.Reset, true, CancellationToken.None);

        reset.ManualAssociationsDiscarded.Should().Be(1);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Associations")).Should().Be(2);
        (await writer.GetStatusAsync(run, CancellationToken.None)).ManualAssociationCount.Should().Be(0);
    }

    [Fact]
    public async Task A_value_that_does_not_fit_stops_the_write_before_donbot_changes()
    {
        await fixture.ClearDataTablesAsync();
        await SeedCycleAsync();
        await ExecuteDataAsync("UPDATE [data].[ExpenseSummary] SET [Entity] = NULL WHERE [Project] = 'AE-X'");
        var options = await AssociationsAppTargetDatabase.CreateAsync(fixture);
        await using var appDb = TestDbContextFactory.CreateInMemory();
        var run = new WorkflowRun { FiscalYear = "FY26", IsCurrent = true };
        appDb.WorkflowRuns.Add(run);
        await appDb.SaveChangesAsync();
        await using var dataDb = fixture.CreateDataDbContext();
        var store = new LinkedServerAssociationsAppStore(
            Options.Create(options),
            new ConfigurationBuilder().Build(),
            NullLogger<LinkedServerAssociationsAppStore>.Instance);
        var writer = new AssociationsAppWriter(
            appDb, new AssociationsAppSource(dataDb), store, new SqlFinalDataStore(dataDb, new ConfigurationBuilder().Build()), new AssociationsAppWriteLock(), NullLogger<AssociationsAppWriter>.Instance);

        var act = () => writer.WriteAsync(run, User, AssociationsAppWriteKind.Confirm, false, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("AllAE_Expenses", "Entity", "ExpenseID");
        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.QuerySingleAsync<int>("SELECT FiscalYear FROM dbo.CurrentFiscalYear")).Should().Be(2025);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE name LIKE 'Load[_]%'")).Should().Be(0);
    }

    private Task SeedCycleAsync() =>
        ExecuteDataAsync(
            $"""
            INSERT INTO [data].[OrgRs] ([Code]) VALUES ('AAAA'), ('BBBB');
            INSERT INTO [data].[OrgRNifaDepartments] ([NifaDepartment], [OrgR]) VALUES ('ABC', 'AAAA');
            INSERT INTO [data].[OrgRFinancialDepartments] ([FinancialDepartment], [OrgR]) VALUES ('ABC001', 'AAAA'), ('ABC002', NULL);
            INSERT INTO [data].[OrgRPiAppointments] ([UcpEmployeeId], [OrgR], [PiName]) VALUES ('10000003', 'BBBB', 'Roe, Rick');
            INSERT INTO [data].[ChartSegments] ([SegmentName], [Code], [Description]) VALUES ('Project', 'AE-A', 'Project A');
            INSERT INTO [data].[Projects]
                ([AccessionNumber], [NifaProjectNumber], [Title], [ProjectStartDate], [ProjectEndDate], [ProjectDirector],
                 [UcpEmployeeId], [Is204], [Sfn], [AEProjectNumber], [PrincipalInvestigatorNames])
            VALUES
                ('1000001', 'CA-D-ABC-1001-CG', '{new string('t', 600)}', '2024-01-01', '2027-12-31', 'Doe, Jane', '10000001', 1, '204', 'AE-A', 'Doe, Jane'),
                ('1000001', 'CA-D-ABC-1001-CG', '{new string('t', 600)}', '2024-01-01', '2027-12-31', 'Doe, Jane', '10000001', 1, '204', 'AE-B', 'Doe, Jane'),
                ('1000003', 'CA-D-ABC-1003-H', 'Hatch', '2024-01-01', '2027-12-31', 'Roe, Rick', '10000003', 0, '201', NULL, NULL),
                ('1000009', 'CA-D-ABC-1009-CG', 'Small', '2024-01-01', '2027-12-31', 'Doe, Jane', '10000001', 1, '204', 'AE-S', 'Doe, Jane');
            INSERT INTO [data].[AutoAssociationExcludedProjects] ([AccessionNumber], [NifaProjectNumber], [Total])
            VALUES ('1000009', 'CA-D-ABC-1009-CG', 80);
            INSERT INTO [data].[ExpenseSummary]
                ([Source], [OrgR], [Entity], [Project], [Activity], [Fund], [FinancialDepartment], [EmployeeId], [EmployeeName],
                 [JobCode], [ExpenseSfn], [FteSfn], [Expenses], [Fte])
            VALUES
                ('AE', 'AAAA', '3110', 'AE-A', '000000', '13U02', 'ABC001', NULL, NULL, NULL, '204', NULL, 100.005, 0),
                ('UCPath', 'ADNO', '3110', NULL, NULL, '13U02', 'ABC001', '10000003', 'Roe, Rick', '1010', '220', '241', 60, 0.5),
                ('AE', 'AAAA', '3110', 'AE-S', '000000', '13U02', 'ABC001', NULL, NULL, NULL, '204', NULL, 80, 0),
                ('AE', 'AAAA', '3110', 'AE-X', '000000', '13U02', 'ABC001', NULL, NULL, NULL, '204', NULL, 40, 0);
            INSERT INTO [data].[StagedAssociations] ([ExpenseId], [Rule], [OrgR], [AccessionNumber], [Expenses], [Fte])
            SELECT [ExpenseId], '204', 'AAAA', '1000001', 100.005, 0 FROM [data].[ExpenseSummary] WHERE [Project] = 'AE-A';
            INSERT INTO [data].[StagedAssociations] ([ExpenseId], [Rule], [OrgR], [AccessionNumber], [Expenses], [Fte])
            SELECT [ExpenseId], '220', 'ADNO', '1000003', 60, 0.5 FROM [data].[ExpenseSummary] WHERE [JobCode] = '1010';
            """);

    private async Task ExecuteDataAsync(string sql)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(sql);
    }
}
