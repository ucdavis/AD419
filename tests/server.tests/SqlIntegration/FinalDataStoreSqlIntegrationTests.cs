using System.Data;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Server.AssociationsApp;

namespace Server.Tests.SqlIntegration;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class FinalDataStoreSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    [Fact]
    public async Task ReadUnder100Projects_maps_ae_projects_to_excluded_accessions()
    {
        await fixture.ClearDataTablesAsync();
        await ExecuteAsync(
            """
            INSERT INTO [data].[Projects] ([AccessionNumber], [NifaProjectNumber], [Is204], [Sfn], [AEProjectNumber]) VALUES
                ('1000001', 'CA-D-ABC-0001-CG', 1, '204', 'GLABC0001'),
                ('1000002', 'CA-D-ABC-0002-CG', 1, '204', 'GLABC0001'),
                ('1000003', 'CA-D-ABC-0003-CG', 1, '204', 'GLABC0003'),
                ('1000004', 'CA-D-ABC-0004-H', 0, '201', NULL);
            INSERT INTO [data].[AutoAssociationExcludedProjects] ([AccessionNumber], [NifaProjectNumber], [Total]) VALUES
                ('1000001', 'CA-D-ABC-0001-CG', 10), ('1000002', 'CA-D-ABC-0002-CG', 10);
            """);

        var map = await Store().ReadUnder100ProjectsAsync(CancellationToken.None);

        map.Keys.Should().BeEquivalentTo(["GLABC0001"]);
        map["GLABC0001"].Should().BeEquivalentTo(["1000001", "1000002"]);
    }

    [Fact]
    public async Task Save_replaces_the_previous_copy()
    {
        await fixture.ClearDataTablesAsync();
        var store = Store();
        await store.SaveAsync(Expenses(1, 2, 3), Associations((1, "1000001"), (2, "1000001"), (3, "1000002")), Pull(3), CancellationToken.None);

        await store.SaveAsync(Expenses(7), Associations((7, "1000009")), Pull(1), CancellationToken.None);

        await using var connection = await OpenAsync();
        (await connection.QueryAsync<int>("SELECT [ExpenseID] FROM [data].[FinalExpenses]")).Should().Equal(7);
        (await connection.QueryAsync<string>("SELECT [Source] FROM [data].[FinalAssociations]")).Should().Equal("Under100");
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM [data].[FinalPulls]")).Should().Be(1);
        var latest = await store.GetLatestPullAsync(CancellationToken.None);
        latest!.ExpenseRows.Should().Be(1);
        latest.ExpenseTotal.Should().Be(10.25m);
        latest.Under100Total.Should().Be(3.5m);
        latest.ByName.Should().Be("Shannon Taylor");
        latest.AssociationsAppWriteId.Should().Be(42);
    }

    [Fact]
    public async Task Save_keeps_the_previous_copy_when_it_fails()
    {
        await fixture.ClearDataTablesAsync();
        var store = Store();
        await store.SaveAsync(Expenses(1), Associations((1, "1000001")), Pull(1), CancellationToken.None);

        // Two rows with the same key.
        var act = () => store.SaveAsync(
            Expenses(2), Associations((2, "1000001"), (2, "1000001")), Pull(1), CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        await using var connection = await OpenAsync();
        (await connection.QueryAsync<int>("SELECT [ExpenseID] FROM [data].[FinalExpenses]")).Should().Equal(1);
        (await connection.QueryAsync<int>("SELECT [ExpenseID] FROM [data].[FinalAssociations]")).Should().Equal(1);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM [data].[FinalPulls]")).Should().Be(1);
    }

    [Fact]
    public async Task GetLatestPull_returns_null_with_no_pull()
    {
        await fixture.ClearDataTablesAsync();

        (await Store().GetLatestPullAsync(CancellationToken.None)).Should().BeNull();
    }

    private SqlFinalDataStore Store() =>
        new(fixture.CreateDataDbContext(), new ConfigurationBuilder().Build());

    private async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await connection.ExecuteAsync(sql);
    }

    private static FinalPull Pull(int expenseRows) => new()
    {
        PulledAt = new DateTimeOffset(2026, 12, 17, 22, 0, 0, TimeSpan.Zero),
        ByName = "Shannon Taylor",
        ByEmail = "shannon@example.edu",
        FiscalYear = 2026,
        AssociationsAppWriteId = 42,
        ExpenseRows = expenseRows,
        AssociationRows = 1,
        ExpenseTotal = 10.25m,
        ExpenseFteTotal = 0.5m,
        AssociationTotal = 10.25m,
        AssociationFteTotal = 0.5m,
        Under100ProjectCount = 1,
        Under100AssociationRows = 1,
        Under100Total = 3.5m,
    };

    // A few of donbot's columns, with the types the reader gives.
    private static DataTable Expenses(params int[] ids)
    {
        var table = new DataTable();
        table.Columns.Add("ExpenseID", typeof(int));
        table.Columns.Add("Entity", typeof(int));
        table.Columns.Add("OrgR", typeof(string));
        table.Columns.Add("Expenses", typeof(decimal));
        table.Columns.Add("FTE", typeof(decimal));
        table.Columns.Add("isAssociated", typeof(byte));
        table.Columns.Add("isAssociable", typeof(byte));
        foreach (var id in ids)
        {
            table.Rows.Add(id, 3110, "ABCD", 10.25m, 0.5m, (byte)0, (byte)0);
        }

        return table;
    }

    private static DataTable Associations(params (int Id, string Accession)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("ExpenseID", typeof(int));
        table.Columns.Add("OrgR", typeof(string));
        table.Columns.Add("Accession", typeof(string));
        table.Columns.Add("Expenses", typeof(double));
        table.Columns.Add("FTE", typeof(double));
        table.Columns.Add("Source", typeof(string));
        foreach (var row in rows)
        {
            table.Rows.Add(row.Id, "ABCD", row.Accession, 10.25d, 0.5d, FinalPullCalculator.SourceUnder100);
        }

        return table;
    }
}
