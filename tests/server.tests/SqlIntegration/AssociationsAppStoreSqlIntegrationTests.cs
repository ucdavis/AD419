using System.Data;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Server.AssociationsApp;

namespace Server.Tests.SqlIntegration;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public class AssociationsAppStoreSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    // The linked server subclass runs every test here through EXEC (...) AT.
    protected virtual bool Linked => false;

    [Fact]
    public async Task GetTargetColumns_returns_definitions_for_all_five_tables()
    {
        var (store, _) = await CreateAsync();

        var columns = await store.GetTargetColumnsAsync(CancellationToken.None);

        columns.Select(column => column.Table).Distinct().Should().BeEquivalentTo(
            AssociationsAppTables.InsertOrder.Append(AssociationsAppTables.CurrentFiscalYear));
        columns.Should().ContainEquivalentOf(
            new TargetColumn(AssociationsAppTables.Expenses, "Fund", "varchar", 5, 0, 0, true, false));
        columns.Should().ContainEquivalentOf(
            new TargetColumn(AssociationsAppTables.Expenses, "PI_Name", "nvarchar", 50, 0, 0, true, false));
        columns.Should().ContainEquivalentOf(
            new TargetColumn(AssociationsAppTables.Expenses, "Expenses", "decimal", null, 16, 2, true, false));
        columns.Should().ContainEquivalentOf(
            new TargetColumn(AssociationsAppTables.Expenses, "Entity", "int", null, 10, 0, false, false));
        columns.Should().ContainEquivalentOf(
            new TargetColumn(AssociationsAppTables.Project, "StatusCd", "varchar", 1, 0, 0, true, false));
        columns.Single(column => column.Table == AssociationsAppTables.Associations && column.Name == "Expenses")
            .SqlType.Should().Be("float");
        columns.Count(column => column.Table == AssociationsAppTables.Expenses).Should().Be(25);
    }

    [Fact]
    public async Task GetTargetColumns_fails_when_a_table_is_missing()
    {
        var (store, options) = await CreateAsync();
        await ExecuteAsync(options, "DROP TABLE dbo.ProjXOrgR;");

        var act = () => store.GetTargetColumnsAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("ProjXOrgR", options.Database!);
    }

    [Fact]
    public async Task GetTargetColumns_fails_when_CurrentFiscalYear_is_missing()
    {
        var (store, options) = await CreateAsync();
        await ExecuteAsync(options, "DROP TABLE dbo.CurrentFiscalYear;");

        var act = () => store.GetTargetColumnsAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Contain("CurrentFiscalYear");
    }

    [Fact]
    public async Task GetTargetColumns_fails_when_database_is_missing()
    {
        var (_, options) = await CreateAsync();
        var missing = new AssociationsAppOptions { ConnectionString = options.ConnectionString, Database = "NoSuchDatabase_1", LinkedServer = options.LinkedServer };
        var store = CreateStore(missing);

        var act = () => store.GetTargetColumnsAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Contain("NoSuchDatabase_1");
    }

    [Fact]
    public async Task Every_operation_fails_clearly_when_the_database_is_not_configured()
    {
        var (_, options) = await CreateAsync();
        var store = CreateStore(new AssociationsAppOptions { ConnectionString = options.ConnectionString, LinkedServer = options.LinkedServer });

        var act = () => store.GetTargetColumnsAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Contain("AssociationsApp:Database");
    }

    [Fact]
    public async Task A_missing_datamart_connection_is_a_write_error_not_a_crash()
    {
        // With a linked server named, the datamart connection is required.
        var store = CreateStore(new AssociationsAppOptions { Database = "ad419_rmtest", LinkedServer = "CAES-DONBOT" });

        var act = () => store.GetTargetColumnsAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Contain("DATAMART_CONNECTION");
    }

    [Fact]
    public async Task A_load_failure_is_a_write_error_not_a_crash()
    {
        var (store, _) = await CreateAsync();
        var (rows, _) = await NewRowsAsync(store);
        // A column the load table does not have.
        rows[AssociationsAppTables.ProjXOrgR].Columns.Add("NotAColumn", typeof(string));

        var act = () => store.LoadAsync(rows, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("Associations app", "NotAColumn");
    }

    [Fact]
    public async Task Load_carries_many_rows_and_awkward_text_unchanged()
    {
        var (store, options) = await CreateAsync();
        var (rows, _) = await NewRowsAsync(store);
        var projects = rows[AssociationsAppTables.Project];
        projects.Rows.Clear();
        var awkward = "O'Brien \"x\"; DROP TABLE dbo.Project; -- \\\nnext 100% [a] é";
        for (var id = 1; id <= 2500; id++)
        {
            var row = projects.NewRow();
            row["Accession"] = id.ToString("D7", System.Globalization.CultureInfo.InvariantCulture);
            row["Title"] = id == 1234 ? awkward : $"Title {id}";
            row["idProject"] = id;
            projects.Rows.Add(row);
        }

        await store.LoadAsync(rows, CancellationToken.None);

        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Load_Project")).Should().Be(2500);
        (await connection.ExecuteScalarAsync<string>("SELECT Title FROM dbo.Load_Project WHERE Accession = '0001234'"))
            .Should().Be(awkward);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Project")).Should().Be(0);
    }

    [Fact]
    public async Task Load_then_swap_replaces_live_rows()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, expected) = await NewRowsAsync(store);

        await store.LoadAsync(rows, CancellationToken.None);
        await store.SwapAsync(expected, CancellationToken.None);

        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.QueryAsync<string>("SELECT Accession FROM dbo.Project")).Should().Equal("1000001");
        (await connection.QueryAsync<(string, string)>("SELECT Accession, OrgR FROM dbo.ProjXOrgR"))
            .Should().Equal(("1000001", "AAAA"));
        (await connection.QueryAsync<(int, decimal, int, int)>(
            "SELECT ExpenseID, Expenses, CAST(isAssociated AS INT), CAST(isAssociable AS INT) FROM dbo.AllAE_Expenses ORDER BY ExpenseID"))
            .Should().Equal((1, 100.50m, 1, 0), (2, 50m, 0, 1));
        (await connection.QueryAsync<(int, string, string, double, double)>(
            "SELECT ExpenseID, OrgR, Accession, Expenses, FTE FROM dbo.Associations"))
            .Should().Equal((1, "AAAA", "1000001", 100.5d, 0.25d));
        // Last year's mapping stays; this year's stale row is replaced.
        (await connection.QueryAsync<(double, string)>(
            "SELECT FiscalYear, AEFinancialdepartment FROM dbo.OrgR_x_FinancialDepartment ORDER BY FiscalYear"))
            .Should().Equal((2025d, "OLD001"), (2026d, "ABC001"));
        // Columns the app does not write are null.
        (await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.AllAE_Expenses WHERE Staff_Grp_Cd IS NOT NULL OR Sub_Exp_SFN IS NOT NULL OR isNonEmpExp IS NOT NULL"))
            .Should().Be(0);
    }

    [Fact]
    public async Task Swap_sets_the_current_fiscal_year()
    {
        var (store, options) = await CreateAsync();
        var (rows, expected) = await NewRowsAsync(store);

        await store.LoadAsync(rows, CancellationToken.None);
        await store.SwapAsync(expected, CancellationToken.None);

        (await FiscalYearsAsync(options)).Should().Equal(2026);
    }

    [Theory]
    [InlineData("DELETE FROM dbo.CurrentFiscalYear;", "found 0")]
    [InlineData("INSERT INTO dbo.CurrentFiscalYear (FiscalYear) VALUES (2024);", "found 2")]
    public async Task Swap_fails_when_CurrentFiscalYear_does_not_have_exactly_one_row(string setup, string expectedText)
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        await ExecuteAsync(options, setup);
        var (rows, expected) = await NewRowsAsync(store);
        await store.LoadAsync(rows, CancellationToken.None);

        var act = () => store.SwapAsync(expected, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("CurrentFiscalYear", expectedText);
        await AssertLastYearRowsAsync(options);
    }

    [Fact]
    public async Task Load_does_not_touch_live_tables()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, _) = await NewRowsAsync(store);

        await store.LoadAsync(rows, CancellationToken.None);

        await AssertLastYearRowsAsync(options);
        (await FiscalYearsAsync(options)).Should().Equal(2025);
    }

    [Fact]
    public async Task Swap_rolls_back_when_a_count_is_wrong()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, expected) = await NewRowsAsync(store);
        var counts = new Dictionary<string, int>(expected.RowCounts) { [AssociationsAppTables.Associations] = 2 };
        await store.LoadAsync(rows, CancellationToken.None);

        var act = () => store.SwapAsync(expected with { RowCounts = counts }, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Be("Row count mismatch for Associations: expected 2, found 1.");
        await AssertLastYearRowsAsync(options);
        // A failed swap leaves the fiscal year unchanged.
        (await FiscalYearsAsync(options)).Should().Equal(2025);
    }

    [Fact]
    public async Task Swap_rolls_back_when_a_total_is_wrong()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, expected) = await NewRowsAsync(store);
        await store.LoadAsync(rows, CancellationToken.None);

        var act = () => store.SwapAsync(expected with { ExpenseTotal = 999m }, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("Expenses total mismatch for AllAE_Expenses", "expected 999", "150.5");
        await AssertLastYearRowsAsync(options);
    }

    [Fact]
    public async Task Swap_rolls_back_when_a_float_total_is_wrong()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, expected) = await NewRowsAsync(store);
        await store.LoadAsync(rows, CancellationToken.None);

        var act = () => store.SwapAsync(expected with { AssociationFteTotal = 0.250001m }, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("FTE total mismatch for Associations", "expected 0.250001", "0.25");
        await AssertLastYearRowsAsync(options);
    }

    [Fact]
    public async Task Swap_rolls_back_when_an_associated_expense_is_associable()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, expected) = await NewRowsAsync(store, table =>
        {
            if (table.TableName == AssociationsAppTables.Expenses)
            {
                table.Rows[0]["isAssociable"] = (byte)1;
            }
        });
        await store.LoadAsync(rows, CancellationToken.None);

        var act = () => store.SwapAsync(expected, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("isAssociable 0", "found 1");
        await AssertLastYearRowsAsync(options);
    }

    [Fact]
    public async Task Swap_rolls_back_when_a_1010_expense_is_not_ADNO()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, expected) = await NewRowsAsync(store, table =>
        {
            if (table.TableName == AssociationsAppTables.Expenses)
            {
                table.Rows[1]["TitleCd"] = "1010";
            }
        });
        await store.LoadAsync(rows, CancellationToken.None);

        var act = () => store.SwapAsync(expected, CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("1010", "ADNO");
        await AssertLastYearRowsAsync(options);
    }

    [Fact]
    public async Task Load_replaces_leftover_load_tables()
    {
        var (store, options) = await CreateAsync();
        await ExecuteAsync(options, "CREATE TABLE dbo.Load_Project (Leftover int); INSERT dbo.Load_Project VALUES (1);");
        var (rows, expected) = await NewRowsAsync(store);

        await store.LoadAsync(rows, CancellationToken.None);
        await store.SwapAsync(expected, CancellationToken.None);

        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.QueryAsync<string>("SELECT Accession FROM dbo.Project")).Should().Equal("1000001");
    }

    [Fact]
    public async Task Empty_row_sets_swap_to_empty_tables()
    {
        var (store, options) = await CreateAsync();
        await SeedLastYearAsync(options);
        var (rows, _) = await NewRowsAsync(store, table => table.Rows.Clear());
        var expected = new SwapExpectations(
            2026,
            AssociationsAppTables.InsertOrder.ToDictionary(table => table, _ => 0),
            0m, 0m, 0m, 0m);

        await store.LoadAsync(rows, CancellationToken.None);
        await store.SwapAsync(expected, CancellationToken.None);

        await using var connection = AssociationsAppTargetDatabase.Open(options);
        foreach (var table in new[] { "Project", "ProjXOrgR", "AllAE_Expenses", "Associations" })
        {
            (await connection.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.[{table}]")).Should().Be(0, table);
        }

        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.OrgR_x_FinancialDepartment")).Should().Be(1);
    }

    [Fact]
    public async Task DropLoadTables_removes_all_five_and_can_run_twice()
    {
        var (store, options) = await CreateAsync();
        var (rows, _) = await NewRowsAsync(store);
        await store.LoadAsync(rows, CancellationToken.None);

        await store.DropLoadTablesAsync(CancellationToken.None);
        await store.DropLoadTablesAsync(CancellationToken.None);

        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE name LIKE 'Load[_]%'")).Should().Be(0);
    }

    [Fact]
    public async Task GetCurrentFiscalYear_reads_the_target_year()
    {
        var (store, options) = await CreateAsync();

        (await store.GetCurrentFiscalYearAsync(CancellationToken.None)).Should().Be(2025);

        await ExecuteAsync(options, "DELETE FROM dbo.CurrentFiscalYear;");
        (await store.GetCurrentFiscalYearAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task CountManualAssociations_counts_associations_on_associable_expenses()
    {
        var (store, options) = await CreateAsync();
        await ExecuteAsync(
            options,
            """
            INSERT INTO dbo.AllAE_Expenses (ExpenseID, Entity, isAssociated, isAssociable) VALUES (1, 3110, 1, 1), (2, 3110, 1, 0);
            INSERT INTO dbo.Associations (ExpenseID, OrgR, Accession, Expenses, FTE) VALUES
                (1, 'AAAA', '1000001', 1, 0), (1, 'AAAA', '1000002', 1, 0), (2, 'AAAA', '1000001', 1, 0);
            """);

        (await store.CountManualAssociationsAsync(CancellationToken.None)).Should().Be(2);
    }

    [Fact]
    public async Task ReadFinalData_returns_both_tables_whole()
    {
        var (store, options) = await CreateAsync();
        await ExecuteAsync(
            options,
            """
            INSERT INTO dbo.AllAE_Expenses (ExpenseID, Entity, PI_Name, Expenses, FTE, isAssociated, isAssociable) VALUES
                (1, 3110, N'O''Brien é', 12.34, 0.5000, 1, 0), (2, 3110, NULL, 5.00, 0, 0, 1);
            INSERT INTO dbo.Associations (ExpenseID, OrgR, Accession, Expenses, FTE) VALUES
                (1, 'AAAA', '1000001', 6.17, 0.25), (1, 'AAAA', '1000002', 6.17, 0.25), (2, 'BBBB', '1000001', 5, 0);
            """);

        var data = await store.ReadFinalDataAsync(CancellationToken.None);

        data.Expenses.Rows.Count.Should().Be(2);
        data.Expenses.Columns.Count.Should().Be(25);
        data.Expenses.Rows[0]["PI_Name"].Should().Be("O'Brien é");
        data.Expenses.Rows[0]["Expenses"].Should().Be(12.34m);
        data.Associations.Rows.Count.Should().Be(3);
        data.Associations.Columns["Expenses"]!.DataType.Should().Be(typeof(double));
    }

    [Fact]
    public async Task ReadFinalData_on_empty_tables_returns_empty_tables()
    {
        var (store, _) = await CreateAsync();

        var data = await store.ReadFinalDataAsync(CancellationToken.None);

        data.Expenses.Rows.Count.Should().Be(0);
        data.Expenses.Columns.Contains("ExpenseID").Should().BeTrue();
        data.Associations.Rows.Count.Should().Be(0);
        data.Associations.Columns.Contains("Accession").Should().BeTrue();
    }

    [Fact]
    public async Task ReadFinalData_fails_clearly_when_a_table_is_missing()
    {
        var (store, options) = await CreateAsync();
        await ExecuteAsync(options, "DROP TABLE dbo.Associations;");

        var act = () => store.ReadFinalDataAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Contain("Associations");
    }

    private async Task<(LinkedServerAssociationsAppStore Store, AssociationsAppOptions Options)> CreateAsync()
    {
        var options = await AssociationsAppTargetDatabase.CreateAsync(fixture, Linked);
        return (CreateStore(options), options);
    }

    private static LinkedServerAssociationsAppStore CreateStore(AssociationsAppOptions options) =>
        new(
            Options.Create(options),
            new ConfigurationBuilder().Build(),
            NullLogger<LinkedServerAssociationsAppStore>.Instance);

    private static async Task ExecuteAsync(AssociationsAppOptions options, string sql)
    {
        await using var connection = AssociationsAppTargetDatabase.Open(options);
        await connection.ExecuteAsync(sql);
    }

    private static async Task<List<int>> FiscalYearsAsync(AssociationsAppOptions options)
    {
        await using var connection = AssociationsAppTargetDatabase.Open(options);
        return (await connection.QueryAsync<int>("SELECT FiscalYear FROM dbo.CurrentFiscalYear")).ToList();
    }

    private static Task SeedLastYearAsync(AssociationsAppOptions options) =>
        ExecuteAsync(
            options,
            """
            INSERT INTO dbo.Project (Accession, Project, idProject) VALUES ('0999999', 'CA-D-OLD-0001-H', 1);
            INSERT INTO dbo.ProjXOrgR (Accession, OrgR) VALUES ('0999999', 'ZZZZ');
            INSERT INTO dbo.AllAE_Expenses (ExpenseID, Entity, Expenses, isAssociated, isAssociable) VALUES (900, 3110, 5, 1, 1);
            INSERT INTO dbo.Associations (ExpenseID, OrgR, Accession, Expenses, FTE) VALUES (900, 'ZZZZ', '0999999', 5, 0.1);
            INSERT INTO dbo.OrgR_x_FinancialDepartment (Entity, Org, Org1, OrgR, FiscalYear, AEFinancialdepartment) VALUES
                (3110, '', '', 'ZZZZ', 2025, 'OLD001'), (3110, '', '', 'ZZZZ', 2026, 'STALE1');
            """);

    private static async Task AssertLastYearRowsAsync(AssociationsAppOptions options)
    {
        await using var connection = AssociationsAppTargetDatabase.Open(options);
        (await connection.QueryAsync<string>("SELECT Accession FROM dbo.Project")).Should().Equal("0999999");
        (await connection.QueryAsync<string>("SELECT Accession FROM dbo.ProjXOrgR")).Should().Equal("0999999");
        (await connection.QueryAsync<int>("SELECT ExpenseID FROM dbo.AllAE_Expenses")).Should().Equal(900);
        (await connection.QueryAsync<int>("SELECT ExpenseID FROM dbo.Associations")).Should().Equal(900);
        (await connection.QueryAsync<string>("SELECT AEFinancialdepartment FROM dbo.OrgR_x_FinancialDepartment ORDER BY FiscalYear"))
            .Should().Equal("OLD001", "STALE1");
    }

    // A small consistent cycle: one project, two expenses (one auto-associated),
    // one association. `adjust` edits the raw rows before they are fitted.
    private static async Task<(IReadOnlyDictionary<string, DataTable> Rows, SwapExpectations Expected)> NewRowsAsync(
        IAssociationsAppStore store,
        Action<DataTable>? adjust = null)
    {
        var orgR = Table(AssociationsAppTables.OrgRFinancialDepartment,
            ("Entity", typeof(int)), ("Org", typeof(string)), ("Org1", typeof(string)), ("OrgR", typeof(string)),
            ("FiscalYear", typeof(int)), ("AEFinancialdepartment", typeof(string)));
        orgR.Rows.Add(3110, "", "", "AAAA", 2026, "ABC001");

        var project = Table(AssociationsAppTables.Project,
            ("Accession", typeof(string)), ("Project", typeof(string)), ("isValid", typeof(bool)),
            ("StatusCd", typeof(string)), ("Title", typeof(string)), ("BeginDate", typeof(DateTime)), ("idProject", typeof(long)));
        project.Rows.Add("1000001", "CA-D-ABC-1001-CG", true, "A", "A title", new DateTime(2024, 1, 1), 1L);

        var projXOrgR = Table(AssociationsAppTables.ProjXOrgR, ("Accession", typeof(string)), ("OrgR", typeof(string)));
        projXOrgR.Rows.Add("1000001", "AAAA");

        var expenses = Table(AssociationsAppTables.Expenses,
            ("ExpenseID", typeof(int)), ("DataSource", typeof(string)), ("OrgR", typeof(string)), ("Entity", typeof(string)),
            ("Project", typeof(string)), ("PI_Name", typeof(string)), ("TitleCd", typeof(string)),
            ("Expenses", typeof(decimal)), ("FTE", typeof(decimal)), ("isAssociated", typeof(byte)), ("isAssociable", typeof(byte)));
        expenses.Rows.Add(1, "AE", "AAAA", "3110", "AE-A", "Roe, Rick", "1234", 100.50m, 0.25m, (byte)1, (byte)0);
        expenses.Rows.Add(2, "UCPath", "AAAA", "3110", DBNull.Value, "", DBNull.Value, 50m, 0m, (byte)0, (byte)1);

        var associations = Table(AssociationsAppTables.Associations,
            ("ExpenseID", typeof(int)), ("OrgR", typeof(string)), ("Accession", typeof(string)),
            ("Expenses", typeof(decimal)), ("FTE", typeof(decimal)));
        associations.Rows.Add(1, "AAAA", "1000001", 100.5m, 0.25m);

        var raw = new Dictionary<string, DataTable>
        {
            [orgR.TableName] = orgR,
            [project.TableName] = project,
            [projXOrgR.TableName] = projXOrgR,
            [expenses.TableName] = expenses,
            [associations.TableName] = associations,
        };
        foreach (var table in raw.Values)
        {
            adjust?.Invoke(table);
        }

        var columns = await store.GetTargetColumnsAsync(CancellationToken.None);
        var fitted = ValueFitter.Fit(raw, columns).Tables;
        var expected = new SwapExpectations(
            2026,
            fitted.ToDictionary(pair => pair.Key, pair => pair.Value.Rows.Count),
            ExpenseTotal: 150.50m,
            ExpenseFteTotal: 0.25m,
            AssociationTotal: 100.5m,
            AssociationFteTotal: 0.25m);
        return (fitted, expected);
    }

    private static DataTable Table(string name, params (string Name, Type Type)[] columns)
    {
        var table = new DataTable(name);
        foreach (var column in columns)
        {
            table.Columns.Add(column.Name, column.Type);
        }

        return table;
    }
}
