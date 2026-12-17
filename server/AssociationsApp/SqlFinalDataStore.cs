using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Server.Core.Data;

namespace Server.AssociationsApp;

public sealed class SqlFinalDataStore(DataDbContext db, IConfiguration configuration) : IFinalDataStore
{
    private const string FinalExpenses = "[data].[FinalExpenses]";
    private const string FinalAssociations = "[data].[FinalAssociations]";

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadUnder100ProjectsAsync(
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string AeProject, string Accession)>(Command(
            """
            SELECT DISTINCT p.[AEProjectNumber], p.[AccessionNumber]
            FROM [data].[Projects] p
            JOIN [data].[AutoAssociationExcludedProjects] x ON x.[AccessionNumber] = p.[AccessionNumber]
            WHERE p.[AEProjectNumber] IS NOT NULL
            """,
            cancellationToken));

        return rows
            .GroupBy(row => row.AeProject, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group.Select(row => row.Accession).Order(StringComparer.Ordinal).ToList(),
                StringComparer.OrdinalIgnoreCase);
    }

    public async Task SaveAsync(
        DataTable expenses,
        DataTable finalAssociations,
        FinalPull pull,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

            await connection.ExecuteAsync(Command(
                $"DELETE FROM {FinalAssociations}; DELETE FROM {FinalExpenses}; DELETE FROM [data].[FinalPulls];",
                cancellationToken,
                transaction: transaction));
            await BulkCopyAsync(connection, transaction, FinalExpenses, expenses, cancellationToken);
            await BulkCopyAsync(connection, transaction, FinalAssociations, finalAssociations, cancellationToken);
            await connection.ExecuteAsync(Command(
                """
                INSERT INTO [data].[FinalPulls]
                    ([PulledAt], [ByName], [ByEmail], [FiscalYear], [AssociationsAppWriteId], [ExpenseRows], [AssociationRows],
                     [ExpenseTotal], [ExpenseFteTotal], [AssociationTotal], [AssociationFteTotal],
                     [Under100ProjectCount], [Under100AssociationRows], [Under100Total])
                VALUES
                    (@PulledAt, @ByName, @ByEmail, @FiscalYear, @AssociationsAppWriteId, @ExpenseRows, @AssociationRows,
                     @ExpenseTotal, @ExpenseFteTotal, @AssociationTotal, @AssociationFteTotal,
                     @Under100ProjectCount, @Under100AssociationRows, @Under100Total);
                """,
                cancellationToken,
                new
                {
                    PulledAt = pull.PulledAt.UtcDateTime,
                    pull.ByName,
                    pull.ByEmail,
                    pull.FiscalYear,
                    pull.AssociationsAppWriteId,
                    pull.ExpenseRows,
                    pull.AssociationRows,
                    pull.ExpenseTotal,
                    pull.ExpenseFteTotal,
                    pull.AssociationTotal,
                    pull.AssociationFteTotal,
                    pull.Under100ProjectCount,
                    pull.Under100AssociationRows,
                    pull.Under100Total,
                },
                transaction));

            // The tables must hold what was read before it is kept.
            var saved = await connection.QuerySingleAsync<(int Expenses, int Associations)>(Command(
                $"SELECT (SELECT COUNT(*) FROM {FinalExpenses}), (SELECT COUNT(*) FROM {FinalAssociations});",
                cancellationToken,
                transaction: transaction));
            if (saved.Expenses != expenses.Rows.Count || saved.Associations != finalAssociations.Rows.Count)
            {
                throw new AssociationsAppWriteException(
                    $"The pulled data was not saved whole: {saved.Expenses} of {expenses.Rows.Count} expenses and " +
                    $"{saved.Associations} of {finalAssociations.Rows.Count} associations. Nothing was changed.");
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (SqlException ex)
        {
            throw new AssociationsAppWriteException($"The pulled data could not be saved: {ex.Message}", ex);
        }
        catch (InvalidOperationException ex)
        {
            // SqlBulkCopy reports a column that does not match, or a value
            // that does not fit, this way.
            throw new AssociationsAppWriteException($"The pulled data could not be saved: {ex.Message}", ex);
        }
    }

    public async Task<DateTimeOffset?> ReadBuiltAtAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        // BuiltAt is stored as UTC (SYSUTCDATETIME).
        return await connection.QuerySingleOrDefaultAsync<DateTimeOffset?>(Command(
            """
            SELECT TOP (1) TODATETIMEOFFSET([BuiltAt], 0)
            FROM [data].[AutoAssociationBuilds]
            ORDER BY [BuildId] DESC;
            """,
            cancellationToken));
    }

    public async Task<FinalPull?> GetLatestPullAsync(IReadOnlyCollection<int> writeIds, CancellationToken cancellationToken)
    {
        if (writeIds.Count == 0)
        {
            return null;
        }

        await using var connection = await OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<FinalPull>(Command(
            """
            SELECT TOP 1
                TODATETIMEOFFSET([PulledAt], 0) AS [PulledAt], [ByName], [ByEmail], [FiscalYear], [AssociationsAppWriteId],
                [ExpenseRows], [AssociationRows], [ExpenseTotal], [ExpenseFteTotal], [AssociationTotal], [AssociationFteTotal],
                [Under100ProjectCount], [Under100AssociationRows], [Under100Total]
            FROM [data].[FinalPulls]
            WHERE [AssociationsAppWriteId] IN @WriteIds
            ORDER BY [PullId] DESC;
            """,
            cancellationToken,
            new { WriteIds = writeIds }));
    }

    private static async Task BulkCopyAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string table,
        DataTable rows,
        CancellationToken cancellationToken)
    {
        using var bulkCopy = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints, transaction)
        {
            DestinationTableName = table,
            BulkCopyTimeout = DataDbConnection.ImportCommandTimeoutSeconds,
        };
        foreach (DataColumn column in rows.Columns)
        {
            bulkCopy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await bulkCopy.WriteToServerAsync(rows, cancellationToken);
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(DataDbConnection.Resolve(configuration, db.Database.GetConnectionString()));
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static CommandDefinition Command(
        string sql,
        CancellationToken cancellationToken,
        object? parameters = null,
        IDbTransaction? transaction = null) =>
        new(sql, parameters, transaction, DataDbConnection.ImportCommandTimeoutSeconds, cancellationToken: cancellationToken);
}
