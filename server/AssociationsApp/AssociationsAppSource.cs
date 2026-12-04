using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Server.Core.Data;

namespace Server.AssociationsApp;

public sealed class AssociationsAppSource(DataDbContext db) : IAssociationsAppSource
{
    // Columns the Associations app's Project table has that this app has no
    // value for. Written as null, as last year's insert did.
    private static readonly string[] NullProjectColumns =
    [
        "ProjTypeCd", "RegionalProjNum", "OrgR", "CRIS_DeptID", "CSREES_ContractNo", "UpdateDate",
        "inv4", "inv5", "inv6", "inv7",
    ];

    public async Task<IReadOnlyDictionary<string, DataTable>> ReadAsync(
        int fiscalYear,
        CancellationToken cancellationToken)
    {
        var orgR = await ReadViewAsync(
            AssociationsAppTables.OrgRFinancialDepartment,
            "SELECT [Entity], [Org], [Org1], [OrgR], [AEFinancialdepartment] FROM [data].[v_AssociationsAppOrgRFinancialDepartments]",
            cancellationToken);
        // The view cannot know the cycle; every row belongs to this one.
        var fiscalYearColumn = orgR.Columns.Add("FiscalYear", typeof(int));
        fiscalYearColumn.SetOrdinal(orgR.Columns["AEFinancialdepartment"]!.Ordinal);
        foreach (DataRow row in orgR.Rows)
        {
            row["FiscalYear"] = fiscalYear;
        }

        var project = await ReadViewAsync(
            AssociationsAppTables.Project,
            """
            SELECT [Accession], [Project], [IsInterdepartmental], [isValid], [BeginDate], [TermDate], [StatusCd],
                   [Title], [inv1], [inv2], [Inv3], [Is204], [idProject]
            FROM [data].[v_AssociationsAppProjects]
            """,
            cancellationToken);
        foreach (var name in NullProjectColumns)
        {
            project.Columns.Add(name, typeof(string));
        }

        var projXOrgR = await ReadViewAsync(
            AssociationsAppTables.ProjXOrgR,
            "SELECT [Accession], [OrgR] FROM [data].[v_AssociationsAppProjXOrgR]",
            cancellationToken);

        var expenses = await ReadViewAsync(
            AssociationsAppTables.Expenses,
            """
            SELECT [ExpenseID], [DataSource], [OrgR], [Entity], [Project], [Project_Description], [Activity],
                   [Activity_Description], [PI_Name], [Financial_Department], [Financial_Department_Description],
                   [Fund], [EID], [Employee_Name], [TitleCd], [Title_Code_Name], [Exp_SFN], [Expenses], [FTE_SFN],
                   [FTE], [isAssociated], [isAssociable]
            FROM [data].[v_AssociationsAppExpenses]
            """,
            cancellationToken);

        var associations = await ReadViewAsync(
            AssociationsAppTables.Associations,
            "SELECT [ExpenseID], [OrgR], [Accession], [Expenses], [FTE] FROM [data].[v_AssociationsAppAssociations]",
            cancellationToken);

        return new Dictionary<string, DataTable>
        {
            [AssociationsAppTables.OrgRFinancialDepartment] = orgR,
            [AssociationsAppTables.Project] = project,
            [AssociationsAppTables.ProjXOrgR] = projXOrgR,
            [AssociationsAppTables.Expenses] = expenses,
            [AssociationsAppTables.Associations] = associations,
        };
    }

    public async Task<IReadOnlyList<string>> ReadExcludedAccessionsAsync(CancellationToken cancellationToken)
    {
        var table = await ReadViewAsync(
            "Excluded",
            "SELECT [AccessionNumber] FROM [data].[AutoAssociationExcludedProjects] ORDER BY [AccessionNumber]",
            cancellationToken);
        return table.Rows.Cast<DataRow>().Select(row => (string)row[0]).ToList();
    }

    private async Task<DataTable> ReadViewAsync(string tableName, string sql, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = DataDbConnection.ImportCommandTimeoutSeconds;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await ToDataTableAsync(tableName, reader, cancellationToken);
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync();
            }
        }
    }

    // DataTable.Load would also copy constraints and read-only flags from the
    // view's schema, which get in the way of adding columns afterwards.
    private static async Task<DataTable> ToDataTableAsync(
        string tableName,
        DbDataReader reader,
        CancellationToken cancellationToken)
    {
        var table = new DataTable(tableName);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            table.Columns.Add(reader.GetName(i), reader.GetFieldType(i));
        }

        var values = new object[reader.FieldCount];
        while (await reader.ReadAsync(cancellationToken))
        {
            reader.GetValues(values);
            table.Rows.Add(values);
        }

        return table;
    }
}
