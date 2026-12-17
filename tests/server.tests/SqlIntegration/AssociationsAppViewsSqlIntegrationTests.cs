using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;

namespace Server.Tests.SqlIntegration;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class AssociationsAppViewsSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    [Fact]
    public async Task Projects_view_returns_one_row_per_accession()
    {
        await using var connection = await OpenClearedAsync();
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG", aeProject: "AE-A", director: "Doe, Jane");
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG", aeProject: "AE-B", director: "Doe, Jane");

        var rows = (await connection.QueryAsync("SELECT * FROM [data].[v_AssociationsAppProjects]")).ToList();

        rows.Should().HaveCount(1);
        var row = rows[0];
        ((string)row.Accession).Should().Be("1000001");
        ((string)row.Project).Should().Be("CA-D-ABC-1001-CG");
        ((long)row.idProject).Should().Be(1);
        ((bool)row.isValid).Should().BeTrue();
        ((bool)row.IsInterdepartmental).Should().BeFalse();
        ((string)row.StatusCd).Should().Be("A");
        ((string)row.inv1).Should().Be("Doe, Jane");
        ((string)row.inv2).Should().BeEmpty();
        ((string)row.Inv3).Should().BeEmpty();
        ((bool)row.Is204).Should().BeTrue();
        ((string)row.Title).Should().Be("Title 1000001");
        ((DateTime)row.BeginDate).Should().Be(new DateTime(2024, 1, 1));
        ((DateTime)row.TermDate).Should().Be(new DateTime(2027, 12, 31));
    }

    [Fact]
    public async Task Projects_view_ranks_idProject_by_accession()
    {
        await using var connection = await OpenClearedAsync();
        await InsertProjectAsync(connection, "1000002", "CA-D-ABC-1002-H", sfn: "201");
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-H", sfn: "201");

        var rows = (await connection.QueryAsync<(string Accession, long IdProject)>(
            "SELECT [Accession], [idProject] FROM [data].[v_AssociationsAppProjects]")).ToList();

        rows.Should().BeEquivalentTo(new[] { ("1000001", 1L), ("1000002", 2L) });
    }

    [Fact]
    public async Task Projects_and_ProjXOrgR_views_leave_out_excluded_projects()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG");
        await InsertProjectAsync(connection, "1000009", "CA-D-ABC-1009-CG");
        await connection.ExecuteAsync(
            "INSERT INTO [data].[AutoAssociationExcludedProjects] ([AccessionNumber], [NifaProjectNumber], [Total]) VALUES ('1000009', 'CA-D-ABC-1009-CG', 80)");

        var projects = (await connection.QueryAsync<string>("SELECT [Accession] FROM [data].[v_AssociationsAppProjects]")).ToList();
        var projXOrgR = (await connection.QueryAsync<string>("SELECT [Accession] FROM [data].[v_AssociationsAppProjXOrgR]")).ToList();

        projects.Should().Equal("1000001");
        projXOrgR.Should().Equal("1000001");
    }

    [Fact]
    public async Task ProjXOrgR_view_returns_distinct_pairs()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await InsertProjectAsync(connection, "1000003", "CA-D-ABC-1003-H", sfn: "201", employeeId: "10000001");
        // Same OrgR as the default row: still one pair.
        await connection.ExecuteAsync(
            "INSERT INTO [data].[OrgRPiAppointments] ([UcpEmployeeId], [OrgR], [PiName]) VALUES ('10000001', 'AAAA', 'Doe')");

        var one = (await connection.QueryAsync<(string Accession, string OrgR)>(
            "SELECT [Accession], [OrgR] FROM [data].[v_AssociationsAppProjXOrgR]")).ToList();
        one.Should().BeEquivalentTo(new[] { ("1000003", "AAAA") });

        await connection.ExecuteAsync(
            "INSERT INTO [data].[OrgRPiAppointments] ([UcpEmployeeId], [OrgR], [PiName]) VALUES ('10000001', 'BBBB', 'Doe')");

        var two = (await connection.QueryAsync<(string Accession, string OrgR)>(
            "SELECT [Accession], [OrgR] FROM [data].[v_AssociationsAppProjXOrgR]")).ToList();
        two.Should().BeEquivalentTo(new[] { ("1000003", "AAAA"), ("1000003", "BBBB") });
    }

    [Fact]
    public async Task Expenses_view_keeps_rows_with_no_lookup_match()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        var expenseId = await InsertExpenseAsync(connection, project: "NOPE", activity: "ZZ", financialDepartment: "XX", jobCode: "9999");

        var row = await connection.QuerySingleAsync("SELECT * FROM [data].[v_AssociationsAppExpenses]");

        ((int)row.ExpenseID).Should().Be(expenseId);
        ((string)row.Project_Description).Should().BeEmpty();
        ((string)row.Activity_Description).Should().BeEmpty();
        ((string)row.Financial_Department_Description).Should().BeEmpty();
        ((string)row.Title_Code_Name).Should().BeEmpty();
        ((string)row.PI_Name).Should().BeEmpty();
    }

    [Fact]
    public async Task Expenses_view_takes_the_PI_from_PGM_when_the_project_list_has_none()
    {
        // An included expense can sit on an AE project that is not on the
        // cycle's NIFA project list. PGM still knows its PI (piperson, not
        // principal_investigator_person_name), and departments group by that
        // name in the Associations app.
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG", aeProject: "AE-A", piNames: "Roe, Rick");
        await InsertProjectAsync(connection, "1000002", "CA-D-ABC-1002-CG", aeProject: "AE-C", piNames: null);
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[PGMProjects] ([ProjectId], [ProjectNumber], [PrincipalInvestigatorNames], [PiPersons]) VALUES
                (1, 'AE-A', 'Wrong, Field', 'Other, Olga'),
                (2, 'AE-B', 'Wrong, Field', 'Poe, Pat'),
                (3, 'AE-B', NULL, NULL),
                (4, 'AE-C', 'Wrong, Field', 'Coe, Cal');
            """);
        var listed = await InsertExpenseAsync(connection, project: "AE-A");
        var pgmOnly = await InsertExpenseAsync(connection, project: "AE-B");
        var listedWithoutPi = await InsertExpenseAsync(connection, project: "AE-C");

        var names = (await connection.QueryAsync<(int ExpenseId, string PiName)>(
            "SELECT [ExpenseID], [PI_Name] FROM [data].[v_AssociationsAppExpenses]")).ToDictionary(r => r.ExpenseId, r => r.PiName);

        names.Should().HaveCount(3);
        names[listed].Should().Be("Roe, Rick");
        names[pgmOnly].Should().Be("Poe, Pat");
        names[listedWithoutPi].Should().Be("Coe, Cal");
    }

    [Fact]
    public async Task Expenses_view_maps_columns_and_descriptions()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG", aeProject: "AE-A", piNames: "Roe, Rick");
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[ChartSegments] ([SegmentName], [Code], [Description]) VALUES
                ('Project', 'AE-A', 'Project A'), ('Activity', '000000', 'Default activity'), ('FinancialDepartment', 'ABC001', 'Dept one');
            INSERT INTO [data].[Titles] ([TitleCode], [StaffTypeCode], [Name]) VALUES ('1234', NULL, 'Professor');
            """);
        var expenseId = await InsertExpenseAsync(connection, project: "AE-A", activity: "000000", financialDepartment: "ABC001", jobCode: "1234");

        var row = await connection.QuerySingleAsync("SELECT * FROM [data].[v_AssociationsAppExpenses]");

        ((int)row.ExpenseID).Should().Be(expenseId);
        ((string)row.DataSource).Should().Be("UCPath");
        ((string)row.OrgR).Should().Be("AAAA");
        ((string)row.Entity).Should().Be("3110");
        ((string)row.Project).Should().Be("AE-A");
        ((string)row.Project_Description).Should().Be("Project A");
        ((string)row.Activity_Description).Should().Be("Default activity");
        ((string)row.Financial_Department).Should().Be("ABC001");
        ((string)row.Financial_Department_Description).Should().Be("Dept one");
        ((string)row.PI_Name).Should().Be("Roe, Rick");
        ((string)row.Fund).Should().Be("13U02");
        ((string)row.EID).Should().Be("10000009");
        ((string)row.Employee_Name).Should().Be("Worker, Wendy");
        ((string)row.TitleCd).Should().Be("1234");
        ((string)row.Title_Code_Name).Should().Be("Professor");
        ((string)row.Exp_SFN).Should().Be("220");
        ((string)row.FTE_SFN).Should().Be("241");
        ((decimal)row.Expenses).Should().Be(100.5m);
        ((decimal)row.FTE).Should().Be(0.25m);
    }

    [Fact]
    public async Task Expenses_view_sets_flags()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG", aeProject: "AE-A");
        await InsertProjectAsync(connection, "1000009", "CA-D-ABC-1009-CG", aeProject: "AE-S");
        await connection.ExecuteAsync(
            "INSERT INTO [data].[AutoAssociationExcludedProjects] ([AccessionNumber], [NifaProjectNumber], [Total]) VALUES ('1000009', 'CA-D-ABC-1009-CG', 80)");
        var associated = await InsertExpenseAsync(connection, project: "AE-A");
        var onExcluded = await InsertExpenseAsync(connection, project: "AE-S");
        var other = await InsertExpenseAsync(connection, project: "AE-X");
        await InsertAssociationAsync(connection, associated, "1000001");

        var flags = (await connection.QueryAsync<(int ExpenseID, int IsAssociated, int IsAssociable)>(
            "SELECT [ExpenseID], CAST([isAssociated] AS INT), CAST([isAssociable] AS INT) FROM [data].[v_AssociationsAppExpenses]")).ToList();

        flags.Should().BeEquivalentTo(new[] { (associated, 1, 0), (onExcluded, 0, 0), (other, 0, 1) });
    }

    [Fact]
    public async Task Expenses_view_does_not_repeat_an_expense_whose_project_has_several_PIs()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        // Two project rows share the AE project: the PI join must not fan out.
        await InsertProjectAsync(connection, "1000001", "CA-D-ABC-1001-CG", aeProject: "AE-A", piNames: "A");
        await InsertProjectAsync(connection, "1000002", "CA-D-ABC-1002-CG", aeProject: "AE-A", piNames: "B");
        var expense = await InsertExpenseAsync(connection, project: "AE-A");
        await InsertAssociationAsync(connection, expense, "1000001");
        await InsertAssociationAsync(connection, expense, "1000002");

        var count = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM [data].[v_AssociationsAppExpenses]");

        count.Should().Be(1);
    }

    [Fact]
    public async Task Views_roll_up_rows_that_differ_only_by_account()
    {
        // The Associations app has no account. It deletes and inserts once per
        // expense row, so a row per account makes every association slower.
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        var first = await InsertExpenseAsync(connection, project: "AE-A", account: "500000");
        var second = await InsertExpenseAsync(connection, project: "AE-A", account: "520000", expenses: 49.5m, fte: 0.05m);
        var otherProject = await InsertExpenseAsync(connection, project: "AE-B", account: "500000");
        await InsertAssociationAsync(connection, first, "1000001");
        await InsertAssociationAsync(connection, first, "1000002");
        await InsertAssociationAsync(connection, second, "1000001");

        var expenses = await ReadExpensesAsync(connection);
        var associations = (await connection.QueryAsync<(int ExpenseID, string OrgR, string Accession, decimal Expenses, decimal FTE)>(
            "SELECT [ExpenseID], [OrgR], [Accession], [Expenses], [FTE] FROM [data].[v_AssociationsAppAssociations]")).ToList();

        expenses.Should().BeEquivalentTo(new[]
        {
            (first, 150m, 0.3m, 1, 0),
            (otherProject, 100.5m, 0.25m, 0, 1),
        });
        associations.Should().BeEquivalentTo(new[]
        {
            (first, "AAAA", "1000001", 100m, 0.2m),
            (first, "AAAA", "1000002", 50m, 0.1m),
        });
    }

    [Fact]
    public async Task Expenses_view_keeps_associated_and_unassociated_accounts_apart()
    {
        // Merging them would lock the unassociated money in the app.
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        var associated = await InsertExpenseAsync(connection, project: "AE-A", account: "500000");
        var open = await InsertExpenseAsync(connection, project: "AE-A", account: "520000");
        var alsoOpen = await InsertExpenseAsync(connection, project: "AE-A", account: "530000");
        await InsertAssociationAsync(connection, associated, "1000001");

        var expenses = await ReadExpensesAsync(connection);

        alsoOpen.Should().BeGreaterThan(open);
        expenses.Should().BeEquivalentTo(new[]
        {
            (associated, 100.5m, 0.25m, 1, 0),
            (open, 201m, 0.5m, 0, 1),
        });
    }

    [Fact]
    public async Task Expenses_view_drops_an_unassociated_rollup_with_no_dollars_and_no_fte()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await InsertExpenseAsync(connection, project: "AE-A", account: "500000", expenses: 50m, fte: 0m);
        await InsertExpenseAsync(connection, project: "AE-A", account: "520000", expenses: -50m, fte: 0m);
        // Dollars net to zero but the FTE is real, so this one stays.
        var pay = await InsertExpenseAsync(connection, project: "AE-B", account: "500000", expenses: 50m, fte: 0.5m);
        await InsertExpenseAsync(connection, project: "AE-B", account: "520000", expenses: -50m, fte: 0m);

        var expenses = await ReadExpensesAsync(connection);

        expenses.Should().BeEquivalentTo(new[] { (pay, 0m, 0.5m, 0, 1) });
    }

    [Fact]
    public async Task Views_keep_an_associated_rollup_that_nets_to_zero()
    {
        // The charge and the credit sit on different projects. Dropping the
        // expense would put each project's balance off by 50 while the grand
        // total still matched.
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        var charge = await InsertExpenseAsync(connection, project: "AE-A", account: "500000", expenses: 50m, fte: 0m);
        var credit = await InsertExpenseAsync(connection, project: "AE-A", account: "520000", expenses: -50m, fte: 0m);
        await InsertAssociationAsync(connection, charge, "1000001", expenses: 50m, fte: 0m);
        await InsertAssociationAsync(connection, credit, "1000002", expenses: -50m, fte: 0m);

        var expenses = await ReadExpensesAsync(connection);
        var associations = (await connection.QueryAsync<(int ExpenseID, string Accession, decimal Expenses)>(
            "SELECT [ExpenseID], [Accession], [Expenses] FROM [data].[v_AssociationsAppAssociations]")).ToList();

        expenses.Should().BeEquivalentTo(new[] { (charge, 0m, 0m, 1, 0) });
        associations.Should().BeEquivalentTo(new[] { (charge, "1000001", 50m), (charge, "1000002", -50m) });
    }

    [Fact]
    public async Task Associations_view_row_count_equals_staged_associations()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        var expense = await InsertExpenseAsync(connection, project: "AE-A");
        await InsertAssociationAsync(connection, expense, "1000001");
        await InsertAssociationAsync(connection, expense, "1000002");

        var rows = (await connection.QueryAsync<(int ExpenseID, string OrgR, string Accession, decimal Expenses, decimal FTE)>(
            "SELECT [ExpenseID], [OrgR], [Accession], [Expenses], [FTE] FROM [data].[v_AssociationsAppAssociations]")).ToList();

        rows.Should().BeEquivalentTo(new[]
        {
            (expense, "AAAA", "1000001", 50m, 0.1m),
            (expense, "AAAA", "1000002", 50m, 0.1m),
        });
    }

    [Fact]
    public async Task OrgRFinancialDepartments_view_skips_unmapped()
    {
        await using var connection = await OpenClearedAsync();
        await SeedOrgRAsync(connection);
        await connection.ExecuteAsync(
            "INSERT INTO [data].[OrgRFinancialDepartments] ([FinancialDepartment], [OrgR]) VALUES ('ABC001', 'AAAA'), ('ABC002', NULL)");

        var row = await connection.QuerySingleAsync("SELECT * FROM [data].[v_AssociationsAppOrgRFinancialDepartments]");

        ((int)row.Entity).Should().Be(3110);
        ((string)row.Org).Should().BeEmpty();
        ((string)row.Org1).Should().BeEmpty();
        ((string)row.OrgR).Should().Be("AAAA");
        ((string)row.AEFinancialdepartment).Should().Be("ABC001");
    }

    private async Task<SqlConnection> OpenClearedAsync()
    {
        await fixture.ClearDataTablesAsync();
        var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static Task SeedOrgRAsync(SqlConnection connection) =>
        connection.ExecuteAsync(
            """
            INSERT INTO [data].[OrgRs] ([Code]) VALUES ('AAAA'), ('BBBB');
            INSERT INTO [data].[OrgRNifaDepartments] ([NifaDepartment], [OrgR]) VALUES ('ABC', 'AAAA');
            """);

    private static Task InsertProjectAsync(
        SqlConnection connection,
        string accession,
        string nifaProjectNumber,
        string? aeProject = null,
        string sfn = "204",
        string director = "Doe, Jane",
        string? employeeId = null,
        string? piNames = null) =>
        connection.ExecuteAsync(
            """
            INSERT INTO [data].[Projects]
                ([AccessionNumber], [NifaProjectNumber], [Title], [ProjectStartDate], [ProjectEndDate],
                 [ProjectDirector], [UcpEmployeeId], [Is204], [Sfn], [AEProjectNumber], [PrincipalInvestigatorNames])
            VALUES
                (@accession, @nifaProjectNumber, @title, '2024-01-01', '2027-12-31',
                 @director, @employeeId, @is204, @sfn, @aeProject, @piNames)
            """,
            new
            {
                accession,
                nifaProjectNumber,
                title = $"Title {accession}",
                director,
                employeeId,
                is204 = sfn == "204",
                sfn,
                aeProject,
                piNames,
            });

    private static Task<int> InsertExpenseAsync(
        SqlConnection connection,
        string? project,
        string? activity = "000000",
        string? financialDepartment = "ABC001",
        string? jobCode = "1234",
        string? account = null,
        decimal expenses = 100.5m,
        decimal fte = 0.25m) =>
        connection.ExecuteScalarAsync<int>(
            """
            INSERT INTO [data].[ExpenseSummary]
                ([Source], [OrgR], [Entity], [Project], [Activity], [Fund], [FinancialDepartment],
                 [EmployeeId], [EmployeeName], [JobCode], [ExpenseSfn], [FteSfn], [Expenses], [Fte], [Account])
            OUTPUT INSERTED.[ExpenseId]
            VALUES
                ('UCPath', 'AAAA', '3110', @project, @activity, '13U02', @financialDepartment,
                 '10000009', 'Worker, Wendy', @jobCode, '220', '241', @expenses, @fte, @account)
            """,
            new { project, activity, financialDepartment, jobCode, account, expenses, fte });

    private static async Task<List<(int ExpenseID, decimal Expenses, decimal FTE, int IsAssociated, int IsAssociable)>> ReadExpensesAsync(
        SqlConnection connection) =>
        (await connection.QueryAsync<(int, decimal, decimal, int, int)>(
            """
            SELECT [ExpenseID], [Expenses], [FTE], CAST([isAssociated] AS INT), CAST([isAssociable] AS INT)
            FROM [data].[v_AssociationsAppExpenses]
            """)).ToList();

    private static Task InsertAssociationAsync(
        SqlConnection connection,
        int expenseId,
        string accession,
        decimal expenses = 50m,
        decimal fte = 0.1m) =>
        connection.ExecuteAsync(
            """
            INSERT INTO [data].[StagedAssociations]
                ([ExpenseId], [Rule], [OrgR], [AeProject], [AccessionNumber], [ExpenseSfn], [Expenses], [Fte], [FteSfn])
            VALUES (@expenseId, '220', 'AAAA', NULL, @accession, '220', @expenses, @fte, '241')
            """,
            new { expenseId, accession, expenses, fte });
}
