using System.Data;
using System.Globalization;
using FluentAssertions;
using Server.AssociationsApp;

namespace Server.Tests.AssociationsApp;

public class AssociationsAppSqlTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ForServer_returns_batch_unchanged_without_linked_server(string? linkedServer)
    {
        AssociationsAppSql.ForServer("SELECT 'a'", linkedServer).Should().Be("SELECT 'a'");
    }

    [Fact]
    public void ForServer_wraps_and_doubles_quotes()
    {
        AssociationsAppSql.ForServer("SELECT 'a'", "CAES-DONBOT")
            .Should().Be("EXEC (N'SELECT ''a''') AT [CAES-DONBOT];");
    }

    [Fact]
    public void InsertBatches_writes_one_statement_of_typed_literals()
    {
        var rows = new DataTable();
        rows.Columns.Add("Id", typeof(int));
        rows.Columns.Add("Name", typeof(string));
        rows.Columns.Add("Amount", typeof(decimal));
        rows.Columns.Add("Rate", typeof(double));
        rows.Columns.Add("Flag", typeof(byte));
        rows.Rows.Add(1, "O'Brien", 12.50m, 0.25d, (byte)1);
        rows.Rows.Add(2, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);

        var load = AssociationsAppSql.LoadTable("db", AssociationsAppTables.Project);
        AssociationsAppSql.InsertBatches("db", AssociationsAppTables.Project, rows).Should().Equal(
            $"INSERT INTO {load} ([Id], [Name], [Amount], [Rate], [Flag]) VALUES\n" +
            "(1, N'O''Brien', 12.50, 0.25E0, 1),\n" +
            "(2, NULL, NULL, NULL, NULL);");
    }

    [Fact]
    public void InsertBatches_splits_rows_and_skips_empty_tables()
    {
        var rows = new DataTable();
        rows.Columns.Add("Id", typeof(int));
        AssociationsAppSql.InsertBatches("db", AssociationsAppTables.Project, rows).Should().BeEmpty();

        for (var id = 1; id <= 5; id++)
        {
            rows.Rows.Add(id);
        }

        var batches = AssociationsAppSql.InsertBatches("db", AssociationsAppTables.Project, rows, rowsPerBatch: 2).ToList();
        batches.Should().HaveCount(3);
        batches[2].Should().EndWith("VALUES\n(5);");
    }

    [Theory]
    // T-SQL drops a backslash followed by a line break inside a literal.
    [InlineData("a\\\nb", "N'a\\' + NCHAR(10) + N'b'")]
    [InlineData("a\\\r\nb", "N'a\\' + NCHAR(13) + NCHAR(10) + N'b'")]
    [InlineData("a\\b", "N'a\\b'")]
    [InlineData("x'); DROP TABLE t; --", "N'x''); DROP TABLE t; --'")]
    public void Literal_keeps_text_exactly(string value, string expected)
    {
        AssociationsAppSql.Literal(value).Should().Be(expected);
    }

    [Fact]
    public void Literal_formats_other_types_and_rejects_what_it_cannot_write()
    {
        AssociationsAppSql.Literal(true).Should().Be("1");
        AssociationsAppSql.Literal(1e-7d).Should().Be("1E-07");
        AssociationsAppSql.Literal(new DateTime(2026, 9, 30, 13, 5, 6)).Should().Be("'2026-09-30T13:05:06.000'");

        var nan = () => AssociationsAppSql.Literal(double.NaN);
        nan.Should().Throw<AssociationsAppWriteException>();
        var unknown = () => AssociationsAppSql.Literal(new object());
        unknown.Should().Throw<AssociationsAppWriteException>();
    }

    [Fact]
    public void SwapBatch_is_one_transaction()
    {
        var batch = AssociationsAppSql.SwapBatch("db", Expectations(), Columns());

        batch.Should().StartWith("SET XACT_ABORT ON;");
        Count(batch, "BEGIN TRAN").Should().Be(1);
        Count(batch, "COMMIT").Should().Be(1);
        batch.Should().NotContain("CAES-DONBOT");
        batch.TrimEnd().Should().EndWith("COMMIT;");
    }

    [Fact]
    public void SwapBatch_updates_fiscal_year_before_any_delete()
    {
        var batch = AssociationsAppSql.SwapBatch("db", Expectations(), Columns());

        var update = batch.IndexOf("UPDATE [db].[dbo].[CurrentFiscalYear] SET [FiscalYear] = 2026", StringComparison.Ordinal);
        update.Should().BeGreaterThan(batch.IndexOf("BEGIN TRAN", StringComparison.Ordinal));
        update.Should().BeLessThan(batch.IndexOf("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public void SwapBatch_deletes_only_current_year_orgr_rows()
    {
        var batch = AssociationsAppSql.SwapBatch("db", Expectations(), Columns());

        batch.Should().Contain("DELETE FROM [db].[dbo].[OrgR_x_FinancialDepartment] WHERE [FiscalYear] = 2026;");
        batch.Should().Contain("DELETE FROM [db].[dbo].[Associations];");
        batch.Should().Contain("DELETE FROM [db].[dbo].[AllAE_Expenses];");
        batch.Should().Contain("DELETE FROM [db].[dbo].[ProjXOrgR];");
        batch.Should().Contain("DELETE FROM [db].[dbo].[Project];");
    }

    [Fact]
    public void SwapBatch_inserts_in_order_after_the_deletes()
    {
        var batch = AssociationsAppSql.SwapBatch("db", Expectations(), Columns());

        var positions = AssociationsAppTables.InsertOrder
            .Select(table => batch.IndexOf($"INSERT INTO [db].[dbo].[{table}]", StringComparison.Ordinal))
            .ToList();
        positions.Should().OnlyContain(position => position > batch.LastIndexOf("DELETE", StringComparison.Ordinal));
        positions.Should().BeInAscendingOrder();
        batch.Should().Contain(
            "INSERT INTO [db].[dbo].[Associations] ([ExpenseID], [Expenses]) SELECT [ExpenseID], [Expenses] FROM [db].[dbo].[Load_Associations];");
    }

    [Fact]
    public void SwapBatch_formats_decimals_invariantly()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var batch = AssociationsAppSql.SwapBatch("db", Expectations() with { ExpenseTotal = 1234.56m }, Columns());

            batch.Should().Contain("1234.56");
            batch.Should().NotContain("1234,56");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void LoadTable_batches_cover_all_five_tables_and_not_the_fiscal_year_table()
    {
        var create = AssociationsAppSql.CreateLoadTablesBatch("db");
        var drop = AssociationsAppSql.DropLoadTablesBatch("db");

        foreach (var table in AssociationsAppTables.InsertOrder)
        {
            create.Should().Contain($"SELECT TOP 0 * INTO [db].[dbo].[Load_{table}] FROM [db].[dbo].[{table}];");
            drop.Should().Contain($"DROP TABLE [db].[dbo].[Load_{table}];");
        }

        create.Should().NotContain("CurrentFiscalYear");
        drop.Should().NotContain("SELECT");
    }

    private static int Count(string text, string value) =>
        text.Split(value, StringSplitOptions.None).Length - 1;

    private static SwapExpectations Expectations() =>
        new(
            2026,
            AssociationsAppTables.InsertOrder.ToDictionary(table => table, _ => 1),
            ExpenseTotal: 10m,
            ExpenseFteTotal: 1m,
            AssociationTotal: 10m,
            AssociationFteTotal: 1m);

    private static List<TargetColumn> Columns() =>
    [
        new(AssociationsAppTables.OrgRFinancialDepartment, "FiscalYear", "float", null, 53, null, true, false),
        new(AssociationsAppTables.Project, "Accession", "varchar", 7, null, null, true, false),
        new(AssociationsAppTables.ProjXOrgR, "Accession", "char", 7, null, null, false, false),
        new(AssociationsAppTables.Expenses, "ExpenseID", "int", null, 10, 0, false, false),
        new(AssociationsAppTables.Expenses, "Expenses", "decimal", null, 16, 2, true, false),
        new(AssociationsAppTables.Expenses, "FTE", "decimal", null, 16, 4, true, false),
        new(AssociationsAppTables.Associations, "ExpenseID", "int", null, 10, 0, false, false),
        new(AssociationsAppTables.Associations, "Expenses", "float", null, 53, null, true, false),
    ];
}
