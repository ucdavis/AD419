using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Server.Core.Data;

namespace Server.AssociationsApp;

/// <summary>
/// Reaches the Associations app database. With a linked server configured
/// (CAES-DONBOT in deployed environments) it connects to the datamart server
/// and hands every batch to the linked server with EXEC (...) AT; with none,
/// the same batches run directly against the data database's server.
///
/// No transaction is ever opened on the connection itself. A transaction
/// that spanned the datamart server and donbot would need MSDTC; the swap's
/// transaction lives entirely inside the batch that runs on donbot.
///
/// Tests run both paths; the linked one goes through a linked server that
/// points back at the test container. database/donbot/associations-app-setup.sql
/// holds the manual checks for the real one.
/// </summary>
public sealed class LinkedServerAssociationsAppStore(
    IOptions<AssociationsAppOptions> options,
    IConfiguration configuration,
    ILogger<LinkedServerAssociationsAppStore> logger) : IAssociationsAppStore
{
    private readonly AssociationsAppOptions _options = options.Value;

    public async Task<IReadOnlyList<TargetColumn>> GetTargetColumnsAsync(CancellationToken cancellationToken)
    {
        _options.Validate();
        var database = _options.Database!;

        return await RunAsync(async connection =>
        {
            var exists = await ScalarAsync(connection, AssociationsAppSql.DatabaseExistsQuery(database), cancellationToken);
            if (exists != 1)
            {
                throw new AssociationsAppWriteException(
                    $"The Associations app database {database} was not found{ServerDescription()}.");
            }

            var columns = new List<TargetColumn>();
            await using var command = Command(
                connection,
                AssociationsAppSql.ForServer(AssociationsAppSql.TargetColumnsQuery(database), _options.LinkedServer));
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    var type = reader.GetString(2);
                    columns.Add(new TargetColumn(
                        reader.GetString(0),
                        reader.GetString(1),
                        type,
                        CharacterLength(type, reader.GetInt32(3)),
                        reader.GetByte(4),
                        reader.GetByte(5),
                        reader.GetBoolean(6),
                        reader.GetBoolean(7)));
                }
            }

            var required = AssociationsAppTables.InsertOrder.Append(AssociationsAppTables.CurrentFiscalYear);
            var missing = required
                .Where(table => !columns.Any(column => string.Equals(column.Table, table, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (missing.Count > 0)
            {
                throw new AssociationsAppWriteException(
                    $"The Associations app database {database} is missing the table(s): {string.Join(", ", missing)}.");
            }

            return columns;
        });
    }

    public async Task<int?> GetCurrentFiscalYearAsync(CancellationToken cancellationToken)
    {
        _options.Validate();
        var year = await RunAsync(connection =>
            ScalarAsync(connection, AssociationsAppSql.CurrentFiscalYearQuery(_options.Database!), cancellationToken));
        return year < 0 ? null : year;
    }

    public async Task<int> CountManualAssociationsAsync(CancellationToken cancellationToken)
    {
        _options.Validate();
        return await RunAsync(connection =>
            ScalarAsync(connection, AssociationsAppSql.CountManualAssociationsQuery(_options.Database!), cancellationToken));
    }

    public async Task LoadAsync(
        IReadOnlyDictionary<string, DataTable> fittedRows,
        CancellationToken cancellationToken)
    {
        _options.Validate();
        var database = _options.Database!;

        await RunAsync(async connection =>
        {
            await ExecuteAsync(connection, AssociationsAppSql.CreateLoadTablesBatch(database), cancellationToken);

            // Each statement carries its rows as literals and runs whole on
            // the target server. Bulk copy cannot target a linked server, and
            // an insert across one with a four part name goes row by row.
            foreach (var table in AssociationsAppTables.InsertOrder)
            {
                var rows = fittedRows[table];
                logger.LogInformation(
                    "Loading {Rows} rows into {LoadTable}",
                    rows.Rows.Count,
                    AssociationsAppSql.LoadTable(database, table));

                foreach (var batch in AssociationsAppSql.InsertBatches(database, table, rows))
                {
                    await ExecuteAsync(connection, batch, cancellationToken);
                }
            }

            return 0;
        });
    }

    public async Task SwapAsync(SwapExpectations expected, CancellationToken cancellationToken)
    {
        _options.Validate();
        var columns = await GetTargetColumnsAsync(cancellationToken);
        var batch = AssociationsAppSql.SwapBatch(_options.Database!, expected, columns);

        await RunAsync(async connection =>
        {
            await ExecuteAsync(connection, batch, cancellationToken);
            return 0;
        });
        logger.LogInformation("Associations app tables replaced in {Database}", _options.Database);
    }

    public async Task DropLoadTablesAsync(CancellationToken cancellationToken)
    {
        _options.Validate();
        await RunAsync(async connection =>
        {
            await ExecuteAsync(connection, AssociationsAppSql.DropLoadTablesBatch(_options.Database!), cancellationToken);
            return 0;
        });
    }

    public async Task<AssociationsAppFinalData> ReadFinalDataAsync(CancellationToken cancellationToken)
    {
        _options.Validate();
        var batch = AssociationsAppSql.ReadFinalDataBatch(_options.Database!);

        return await RunAsync(async connection =>
        {
            await using var command = Command(connection, AssociationsAppSql.ForServer(batch, _options.LinkedServer));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            // Load reads one result set and moves the reader on to the next.
            var expenses = new DataTable(AssociationsAppTables.Expenses);
            expenses.Load(reader);
            var associations = new DataTable(AssociationsAppTables.Associations);
            associations.Load(reader);
            return new AssociationsAppFinalData(expenses, associations);
        });
    }

    private async Task<T> RunAsync<T>(Func<SqlConnection, Task<T>> work)
    {
        try
        {
            var connectionString = _options.ResolveConnectionString(configuration);
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            return await work(connection);
        }
        catch (SqlException ex) when (ex.Number == AssociationsAppSql.CheckFailedErrorNumber)
        {
            // One of the swap's own checks. Its message is written for the user.
            logger.LogWarning(ex, "Associations app write check failed: {Message}", ex.Message);
            throw new AssociationsAppWriteException(ex.Message, ex);
        }
        catch (SqlException ex)
        {
            logger.LogError(ex, "Associations app database error");
            throw new AssociationsAppWriteException(
                $"The Associations app database could not be updated{ServerDescription()}: {ex.Message}",
                ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException)
        {
            // A missing connection string, or catalog columns coming back as
            // another type. The
            // person confirming the stage needs the reason, not a crash.
            logger.LogError(ex, "Associations app write could not run");
            throw new AssociationsAppWriteException(
                $"The Associations app database could not be updated{ServerDescription()}: {ex.Message}",
                ex);
        }
    }

    private Task ExecuteAsync(SqlConnection connection, string batch, CancellationToken cancellationToken)
    {
        var command = Command(connection, AssociationsAppSql.ForServer(batch, _options.LinkedServer));
        return ExecuteAndDisposeAsync(command, cancellationToken);
    }

    private static async Task ExecuteAndDisposeAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        await using (command)
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private async Task<int> ScalarAsync(SqlConnection connection, string query, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, AssociationsAppSql.ForServer(query, _options.LinkedServer));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(value);
    }

    // Takes the text as given. Callers wrap with ForServer when the batch is
    // meant to run on the linked server.
    private static SqlCommand Command(SqlConnection connection, string text) =>
        new(text, connection)
        {
            CommandTimeout = DataDbConnection.ImportCommandTimeoutSeconds,
        };

    // sys.columns reports length in bytes; -1 is (max).
    private static int? CharacterLength(string type, int maxLength)
    {
        switch (type.ToLowerInvariant())
        {
            case "char":
            case "varchar":
                return maxLength < 0 ? null : maxLength;
            case "nchar":
            case "nvarchar":
                return maxLength < 0 ? null : maxLength / 2;
            default:
                return null;
        }
    }

    private string ServerDescription() =>
        string.IsNullOrEmpty(_options.LinkedServer) ? string.Empty : $" on {_options.LinkedServer}";
}
