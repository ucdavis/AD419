using System.Data;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Server.AssociationsApp;

namespace Server.Tests.SqlIntegration;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class AssociationsAppSourceSqlIntegrationTests(SqlServerDataDbFixture fixture)
{
    [Fact]
    public async Task Read_returns_the_five_row_sets_shaped_for_donbot()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAsync();
        await using var db = fixture.CreateDataDbContext();
        var source = new AssociationsAppSource(db);

        var rows = await source.ReadAsync(2026, CancellationToken.None);

        rows.Keys.Should().BeEquivalentTo(AssociationsAppTables.InsertOrder);
        rows.Values.Should().OnlyContain(table => table.Rows.Count == 1);

        var orgR = rows[AssociationsAppTables.OrgRFinancialDepartment];
        ColumnNames(orgR).Should().Equal("Entity", "Org", "Org1", "OrgR", "FiscalYear", "AEFinancialdepartment");
        orgR.Rows[0]["FiscalYear"].Should().Be(2026);

        var project = rows[AssociationsAppTables.Project];
        ColumnNames(project).Should().BeEquivalentTo(
            "Accession", "Project", "IsInterdepartmental", "isValid", "BeginDate", "TermDate", "ProjTypeCd",
            "RegionalProjNum", "OrgR", "CRIS_DeptID", "CSREES_ContractNo", "StatusCd", "Title", "UpdateDate",
            "inv1", "inv2", "Inv3", "inv4", "inv5", "inv6", "inv7", "Is204", "idProject");
        project.Columns[0].ColumnName.Should().Be("Accession");
        project.Rows[0]["Accession"].Should().Be("1000001");
        foreach (var name in new[] { "ProjTypeCd", "RegionalProjNum", "OrgR", "CRIS_DeptID", "CSREES_ContractNo", "UpdateDate", "inv4", "inv5", "inv6", "inv7" })
        {
            project.Rows[0][name].Should().Be(DBNull.Value, name);
        }

        ColumnNames(rows[AssociationsAppTables.ProjXOrgR]).Should().Equal("Accession", "OrgR");
        rows[AssociationsAppTables.Expenses].Columns[0].ColumnName.Should().Be("ExpenseID");
        rows[AssociationsAppTables.Expenses].Columns.Count.Should().Be(22);
        ColumnNames(rows[AssociationsAppTables.Associations]).Should().Equal("ExpenseID", "OrgR", "Accession", "Expenses", "FTE");
    }

    [Fact]
    public async Task Read_returns_empty_tables_when_there_is_no_staging_data()
    {
        await fixture.ClearDataTablesAsync();
        await using var db = fixture.CreateDataDbContext();
        var source = new AssociationsAppSource(db);

        var rows = await source.ReadAsync(2026, CancellationToken.None);

        rows.Keys.Should().BeEquivalentTo(AssociationsAppTables.InsertOrder);
        rows.Values.Should().OnlyContain(table => table.Rows.Count == 0 && table.Columns.Count > 0);
    }

    [Fact]
    public async Task ReadExcludedAccessions_returns_the_excluded_list()
    {
        await fixture.ClearDataTablesAsync();
        await SeedAsync();
        await using var db = fixture.CreateDataDbContext();
        var source = new AssociationsAppSource(db);

        var excluded = await source.ReadExcludedAccessionsAsync(CancellationToken.None);

        excluded.Should().Equal("1000009");
    }

    private static string[] ColumnNames(DataTable table) =>
        table.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToArray();

    private async Task SeedAsync()
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[OrgRs] ([Code]) VALUES ('AAAA');
            INSERT INTO [data].[OrgRNifaDepartments] ([NifaDepartment], [OrgR]) VALUES ('ABC', 'AAAA');
            INSERT INTO [data].[OrgRFinancialDepartments] ([FinancialDepartment], [OrgR]) VALUES ('ABC001', 'AAAA');
            INSERT INTO [data].[Projects]
                ([AccessionNumber], [NifaProjectNumber], [Title], [ProjectDirector], [Is204], [Sfn], [AEProjectNumber])
            VALUES
                ('1000001', 'CA-D-ABC-1001-CG', 'One', 'Doe, Jane', 1, '204', 'AE-A'),
                ('1000009', 'CA-D-ABC-1009-CG', 'Nine', 'Doe, Jane', 1, '204', 'AE-S');
            INSERT INTO [data].[AutoAssociationExcludedProjects] ([AccessionNumber], [NifaProjectNumber], [Total])
            VALUES ('1000009', 'CA-D-ABC-1009-CG', 80);
            INSERT INTO [data].[ExpenseSummary]
                ([Source], [OrgR], [Entity], [Project], [Activity], [Fund], [FinancialDepartment], [Expenses], [Fte])
            VALUES ('AE', 'AAAA', '3110', 'AE-A', '000000', '13U02', 'ABC001', 100, 0);
            INSERT INTO [data].[StagedAssociations]
                ([ExpenseId], [Rule], [OrgR], [AccessionNumber], [Expenses], [Fte])
            SELECT [ExpenseId], '204', 'AAAA', '1000001', 100, 0 FROM [data].[ExpenseSummary];
            """);
    }
}
