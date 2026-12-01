using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Server.Core.Data;

namespace Server.Core.Import;

/// <summary>
/// Loads the purpose of each project task from the Faculty and Department
/// Portfolio Report. The UCPath import uses it to correct the purpose on payroll.
/// </summary>
public sealed class FacultyPortfolioImportService
{
    public const string RemoteLinkedServer = "AE_Redshift_PROD";
    public const string EmptySourceMessage = "The faculty dept portfolio report returned no task purposes; the existing lookup was kept.";

    private const int CommandTimeoutSeconds = DataDbConnection.ImportCommandTimeoutSeconds;
    private const string DestinationTable = "[data].[FacultyPortfolioTaskPurposes]";

    private static readonly ImportColumnMapping[] ColumnMappings =
    [
        new("project", "Project"),
        new("task", "Task"),
        new("purpose", "Purpose"),
    ];

    private readonly DataDbContext _dataDbContext;
    private readonly IConfiguration _configuration;
    private readonly ILogger<FacultyPortfolioImportService> _logger;
    private readonly ILinkedServerQueryExecutor _linkedServer;
    private readonly ISqlBulkCopyWriter _bulkCopy;

    public FacultyPortfolioImportService(
        DataDbContext dataDbContext,
        IConfiguration configuration,
        ILogger<FacultyPortfolioImportService> logger,
        ILinkedServerQueryExecutor linkedServer,
        ISqlBulkCopyWriter bulkCopy)
    {
        _dataDbContext = dataDbContext;
        _configuration = configuration;
        _logger = logger;
        _linkedServer = linkedServer;
        _bulkCopy = bulkCopy;
    }

    public async Task<int> ImportAsync(CancellationToken cancellationToken = default)
    {
        var sourceConnectionString = DatamartConnection.Resolve(_configuration);
        var destinationConnectionString = DataDbConnection.Resolve(
            _configuration,
            _dataDbContext.Database.GetConnectionString());

        await using var destination = new SqlConnection(destinationConnectionString);
        await destination.OpenAsync(cancellationToken);

        await using var transaction = (SqlTransaction)await destination.BeginTransactionAsync(cancellationToken);

        await using (var delete = new SqlCommand(
            $"DELETE FROM {DestinationTable};", destination, transaction))
        {
            delete.CommandTimeout = CommandTimeoutSeconds;
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        var rowsCopied = await _linkedServer.ExecuteReaderAsync(
            sourceConnectionString,
            $"EXEC (@remoteQuery) AT [{RemoteLinkedServer}];",
            [new SqlParameter("@remoteQuery", SqlDbType.NVarChar, -1) { Value = BuildRemoteQuery() }],
            (reader, ct) => _bulkCopy.WriteToServerAsync(
                destination,
                transaction,
                DestinationTable,
                ColumnMappings,
                reader,
                ct),
            cancellationToken);

        // An empty report means the source is broken, not that every purpose is
        // gone. Throwing before the commit rolls back the delete, so the last good
        // lookup survives and the run stops before the later stages replace data.
        if (rowsCopied == 0)
        {
            throw new InvalidOperationException(EmptySourceMessage);
        }

        await transaction.CommitAsync(cancellationToken);

        var rowsImported = (int)rowsCopied;
        _logger.LogInformation("Imported {RowCount} faculty portfolio task purposes", rowsImported);
        return rowsImported;
    }

    // The report has one row per project, task and expenditure category, and the
    // purpose is a task attribute. Probed 2026-11-30: no project and task pair had
    // more than one purpose, so the HAVING clause is a guard that skips a pair if
    // that ever changes, rather than guessing or failing on the primary key.
    // Sponsored projects have a blank purpose_cd (it derives from award
    // attributes) and are left out. The casts keep the linked server from failing
    // to bind wide Redshift strings.
    public static string BuildRemoteQuery() =>
        """
        SELECT
            CAST(TRIM(project_number) AS VARCHAR(50)) AS project,
            CAST(TRIM(task_num) AS VARCHAR(50)) AS task,
            CAST(MAX(TRIM(purpose_cd)) AS VARCHAR(50)) AS purpose
        FROM ae_dwh.ucd_faculty_rpt_t
        WHERE NULLIF(TRIM(project_number), '') IS NOT NULL
          AND NULLIF(TRIM(task_num), '') IS NOT NULL
          AND NULLIF(TRIM(purpose_cd), '') IS NOT NULL
        GROUP BY TRIM(project_number), TRIM(task_num)
        HAVING COUNT(DISTINCT TRIM(purpose_cd)) = 1
        """;
}
