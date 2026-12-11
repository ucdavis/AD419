using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Server.Core.Data;
using Server.Core.ExpenseReview;

namespace Server.Core.Import;

public sealed class UcPathTransactionsImportService
{
    public const string HcmLinkedServer = "AIT_BISTG_PRD-CAES_HCMODS_APPUSER";

    public const string EmptyFacultyPortfolioMessage =
        "Faculty portfolio task purposes are empty; run the Faculty dept portfolio import first.";

    private const int CommandTimeoutSeconds = DataDbConnection.ImportCommandTimeoutSeconds;
    private const string DestinationTable = "[data].[UcPathTransactions]";

    // source reader column -> destination table column. EmployeeName, ExcludedByDate, AccountNotInAE, LoadedAt are absent on
    // purpose: the destination defaults apply to unmapped columns. FinanceDocTypeCd and
    // RateTypeCd are also unmapped: neither column exists on the labor views
    // (verified against the warehouse 2026-07-30), so they stay NULL.
    private static readonly ImportColumnMapping[] ColumnMappings =
    [
        new("labor_transaction_id", "LaborTransactionId"),
        new("entity", "Entity"),
        new("fund", "Fund"),
        new("financial_department", "FinancialDepartment"),
        new("parent_department", "ParentDepartment"),
        new("account", "Account"),
        new("purpose", "Purpose"),
        new("program", "Program"),
        new("project", "Project"),
        new("activity", "Activity"),
        new("task", "Task"),
        new("erncd", "ErnCode"),
        new("ern_description", "ErnDescription"),
        new("employee_id", "EmployeeId"),
        new("position_number", "PositionNumber"),
        new("eff_dt", "EffDt"),
        new("job_code", "JobCode"),
        new("hours", "Hours"),
        new("amount", "Amount"),
        new("pay_rate", "PayRate"),
        new("monthly_rate", "MonthlyRate"),
        new("calculated_fte", "CalculatedFte"),
        new("pay_period_end_date", "PayPeriodEndDate"),
        new("uc_earn_end_date", "UcEarnEndDate"),
        new("fringe_benefit_salary_cd", "FringeBenefitSalaryCd"),
        new("paid_percent", "PaidPercent"),
        new("ern_derived_percent", "ErnDerivedPercent"),
        new("fiscal_year", "FiscalYear"),
        new("period", "Period"),
        new("emp_rcd", "EmpRcd"),
        new("eff_seq", "EffSeq"),
    ];

    private static readonly ImportColumnMapping[] EmployeeNameMappings =
    [
        new("employee_id", "EmployeeId"),
        new("employee_name", "EmployeeName"),
    ];

    private static readonly ImportColumnMapping[] JobCodeMappings =
    [
        new("employee_id", "EmployeeId"),
        new("emp_rcd", "EmpRcd"),
        new("eff_dt", "EffDt"),
        new("eff_seq", "EffSeq"),
        new("position_number", "PositionNumber"),
        new("title_code", "TitleCode"),
    ];

    private const string FacultyPortfolioCountSql = "SELECT COUNT(*) FROM [data].[FacultyPortfolioTaskPurposes];";

    private const string CorrectPurposeSql =
        """
        -- The Faculty and Department Portfolio Report holds the purpose of each
        -- project task. UCPath sends some research payroll as 40; AE corrects it
        -- when the payroll posts, so the report is the source of truth. Sponsored
        -- projects are not in the lookup (the report has no purpose for them) and
        -- keep the purpose UCPath sent.
        UPDATE t
        SET [SourcePurpose] = t.[Purpose],
            [Purpose] = f.[Purpose]
        FROM [data].[UcPathTransactions] t
        JOIN [data].[FacultyPortfolioTaskPurposes] f
            ON f.[Project] = t.[Project] AND f.[Task] = t.[Task]
        WHERE f.[Purpose] <> t.[Purpose];
        """;

    private readonly DataDbContext _dataDbContext;
    private readonly IConfiguration _configuration;
    private readonly ILogger<UcPathTransactionsImportService> _logger;
    private readonly ILinkedServerQueryExecutor _linkedServer;
    private readonly ISqlBulkCopyWriter _bulkCopy;
    private readonly IExpenseReviewFilterCacheInvalidator _filterCacheInvalidator;

    public UcPathTransactionsImportService(
        DataDbContext dataDbContext,
        IConfiguration configuration,
        ILogger<UcPathTransactionsImportService> logger,
        ILinkedServerQueryExecutor linkedServer,
        ISqlBulkCopyWriter bulkCopy,
        IExpenseReviewFilterCacheInvalidator filterCacheInvalidator)
    {
        _dataDbContext = dataDbContext;
        _configuration = configuration;
        _logger = logger;
        _linkedServer = linkedServer;
        _bulkCopy = bulkCopy;
        _filterCacheInvalidator = filterCacheInvalidator;
    }

    public async Task<int> ImportAsync(DateOnly cycleStart, DateOnly cycleEnd, CancellationToken cancellationToken = default)
    {
        var sourceConnectionString = DatamartConnection.Resolve(_configuration);
        var destinationConnectionString = DataDbConnection.Resolve(
            _configuration,
            _dataDbContext.Database.GetConnectionString());

        await using var destination = new SqlConnection(destinationConnectionString);
        await destination.OpenAsync(cancellationToken);

        var projects204 = await ImportSql.ReadListAsync(destination, ImportSql.Projects204Sql, cancellationToken);
        var bcbsDepartments = await ImportSql.ReadListAsync(destination, ImportSql.BcbsDepartmentsSql, cancellationToken);

        // Fail closed, and before the delete below: without the faculty portfolio
        // the purpose correction would silently do nothing and miscoded payroll
        // would stay excluded.
        await using (var countLookup = new SqlCommand(FacultyPortfolioCountSql, destination))
        {
            countLookup.CommandTimeout = CommandTimeoutSeconds;
            var lookupRows = (int)(await countLookup.ExecuteScalarAsync(cancellationToken))!;
            if (lookupRows == 0)
            {
                throw new InvalidOperationException(EmptyFacultyPortfolioMessage);
            }
        }

        var (windowStart, windowEnd) = ImportSql.BufferedWindow(cycleStart, cycleEnd);
        var fteDenominatorHours = ImportSql.HoursInFederalFiscalYear(cycleEnd.Year);

        var salarySql = BuildSalaryQuery(projects204, bcbsDepartments, fteDenominatorHours);
        var fringSql = BuildFringeQuery(projects204, bcbsDepartments);

        await using var transaction = (SqlTransaction)await destination.BeginTransactionAsync(cancellationToken);

        await using (var delete = new SqlCommand(
            $"DELETE FROM {DestinationTable};", destination, transaction))
        {
            delete.CommandTimeout = CommandTimeoutSeconds;
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        var commandText = $"EXEC (@remoteQuery, @windowStart, @windowEnd) AT [{HcmLinkedServer}];";
        // The pulls are timed separately so a slow or timed out run shows which one.
        var pullTimer = Stopwatch.StartNew();
        _logger.LogInformation("Starting the UCPath salary pull");
        var salaryRowsCopied = await BulkCopyLinkedQueryAsync(
            sourceConnectionString,
            commandText,
            [
                new SqlParameter("@remoteQuery", SqlDbType.NVarChar, -1) { Value = salarySql },
                new SqlParameter("@windowStart", SqlDbType.Date) { Value = windowStart },
                new SqlParameter("@windowEnd", SqlDbType.Date) { Value = windowEnd },
            ],
            destination,
            transaction,
            cancellationToken);
        _logger.LogInformation(
            "UCPath salary pull copied {RowCount} rows in {ElapsedSeconds} seconds",
            salaryRowsCopied,
            (int)pullTimer.Elapsed.TotalSeconds);

        pullTimer.Restart();
        _logger.LogInformation("Starting the UCPath fringe pull");
        var fringeRowsCopied = await BulkCopyLinkedQueryAsync(
            sourceConnectionString,
            commandText,
            [
                new SqlParameter("@remoteQuery", SqlDbType.NVarChar, -1) { Value = fringSql },
                new SqlParameter("@windowStart", SqlDbType.Date) { Value = windowStart },
                new SqlParameter("@windowEnd", SqlDbType.Date) { Value = windowEnd },
            ],
            destination,
            transaction,
            cancellationToken);
        _logger.LogInformation(
            "UCPath fringe pull copied {RowCount} rows in {ElapsedSeconds} seconds",
            fringeRowsCopied,
            (int)pullTimer.Elapsed.TotalSeconds);

        var totalRowsCopied = salaryRowsCopied + fringeRowsCopied;

        int purposesCorrected;
        await using (var correct = new SqlCommand(CorrectPurposeSql, destination, transaction))
        {
            correct.CommandTimeout = CommandTimeoutSeconds;
            purposesCorrected = await correct.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        _filterCacheInvalidator.InvalidateAll();

        var rowsImported = (int)totalRowsCopied;
        _logger.LogInformation("Imported {RowCount} UCPath transactions", rowsImported);
        _logger.LogInformation("Corrected the purpose on {RowCount} UCPath transactions", purposesCorrected);

        await EnrichEmployeeNamesAsync(sourceConnectionString, destination, cancellationToken);
        await EnrichJobCodesAsync(sourceConnectionString, destination, windowEnd, cancellationToken);

        return rowsImported;
    }

    private Task<long> BulkCopyLinkedQueryAsync(
        string sourceConnectionString,
        string commandText,
        IReadOnlyList<SqlParameter> parameters,
        SqlConnection destination,
        SqlTransaction transaction,
        CancellationToken cancellationToken) =>
        _linkedServer.ExecuteReaderAsync(
            sourceConnectionString,
            commandText,
            parameters,
            (reader, ct) => _bulkCopy.WriteToServerAsync(
                destination,
                transaction,
                DestinationTable,
                ColumnMappings,
                reader,
                ct),
            cancellationToken);

    private async Task EnrichEmployeeNamesAsync(string sourceConnectionString, SqlConnection destination, CancellationToken ct)
    {
        await using (var create = new SqlCommand(
            "CREATE TABLE #EmployeeNames ([EmployeeId] NVARCHAR(10) NOT NULL, [EmployeeName] NVARCHAR(100) NULL);",
            destination))
        {
            await create.ExecuteNonQueryAsync(ct);
        }

        await _linkedServer.ExecuteReaderAsync(
            sourceConnectionString,
            $"EXEC (@remoteQuery) AT [{HcmLinkedServer}];",
            [new SqlParameter("@remoteQuery", SqlDbType.NVarChar, -1) { Value = BuildNamesQuery() }],
            (reader, cancellationToken) => _bulkCopy.WriteToServerAsync(
                destination,
                null,
                "#EmployeeNames",
                EmployeeNameMappings,
                reader,
                cancellationToken),
            ct);

        await using (var update = new SqlCommand(
            """
            -- UCD_PS_NAMES_V verified one row per EMPLID (2026-07-30: 27,275 rows, 27,275
            -- distinct EMPLIDs); MAX() keeps the update deterministic if that ever changes
            UPDATE t SET [EmployeeName] = LEFT(n.[EmployeeName], 100)
            FROM [data].[UcPathTransactions] t
            JOIN (SELECT [EmployeeId], MAX([EmployeeName]) AS [EmployeeName] FROM #EmployeeNames GROUP BY [EmployeeId]) n
                ON n.[EmployeeId] = t.[EmployeeId];
            DROP TABLE #EmployeeNames;
            """, destination)
        {
            CommandTimeout = CommandTimeoutSeconds,
        })
        {
            await update.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task EnrichJobCodesAsync(
        string sourceConnectionString,
        SqlConnection destination,
        DateOnly effDtCeiling,
        CancellationToken ct)
    {
        await using (var create = new SqlCommand(
            "CREATE TABLE #PeopleSoftJobs ([EmployeeId] NVARCHAR(10), [EmpRcd] SMALLINT, [EffDt] DATETIME2(7), [EffSeq] SMALLINT, [PositionNumber] NVARCHAR(8), [TitleCode] NVARCHAR(4));",
            destination))
        {
            await create.ExecuteNonQueryAsync(ct);
        }

        await _linkedServer.ExecuteReaderAsync(
            sourceConnectionString,
            $"EXEC (@remoteQuery, @effDtCeiling) AT [{HcmLinkedServer}];",
            [
                new SqlParameter("@remoteQuery", SqlDbType.NVarChar, -1) { Value = BuildJobCodeQuery() },
                new SqlParameter("@effDtCeiling", SqlDbType.Date) { Value = effDtCeiling },
            ],
            (reader, cancellationToken) => _bulkCopy.WriteToServerAsync(
                destination,
                null,
                "#PeopleSoftJobs",
                JobCodeMappings,
                reader,
                cancellationToken),
            ct);

        await using (var update = new SqlCommand(
            """
            WITH Ranked AS (
                SELECT *,
                    ROW_NUMBER() OVER (PARTITION BY [EmployeeId], [EmpRcd], [EffDt] ORDER BY [EffSeq] DESC) AS DateRank,
                    ROW_NUMBER() OVER (PARTITION BY [EmployeeId], [EmpRcd], [PositionNumber] ORDER BY [EffDt] DESC, [EffSeq] DESC) AS PositionRank
                FROM #PeopleSoftJobs
            )
            UPDATE t
            SET [JobCode] = COALESCE(exactMatch.[TitleCode], positionMatch.[TitleCode])
            FROM [data].[UcPathTransactions] t
            LEFT JOIN (SELECT * FROM Ranked WHERE DateRank = 1) exactMatch
                ON exactMatch.[EmployeeId] = t.[EmployeeId] AND exactMatch.[EmpRcd] = t.[EmpRcd]
               AND exactMatch.[EffDt] = t.[EffDt] AND exactMatch.[EffSeq] = t.[EffSeq]
            LEFT JOIN (SELECT * FROM Ranked WHERE PositionRank = 1) positionMatch
                ON positionMatch.[EmployeeId] = t.[EmployeeId] AND positionMatch.[EmpRcd] = t.[EmpRcd]
               AND positionMatch.[PositionNumber] = t.[PositionNumber]
            WHERE t.[JobCode] IS NULL OR t.[JobCode] = '';
            DROP TABLE #PeopleSoftJobs;
            """, destination)
        {
            CommandTimeout = CommandTimeoutSeconds,
        })
        {
            await update.ExecuteNonQueryAsync(ct);
        }
    }

    public static string BuildNamesQuery() =>
        """
        SELECT EMPLID AS employee_id, NAME AS employee_name
        FROM CAES_HCMODS.UCD_PS_NAMES_V
        """;

    // PS_JOB_V columns verified against the warehouse 2026-07-30.
    public static string BuildJobCodeQuery() =>
        """
        SELECT EMPLID AS employee_id, EMPL_RCD AS emp_rcd, EFFDT AS eff_dt, EFFSEQ AS eff_seq,
            POSITION_NBR AS position_number, SUBSTR(JOBCODE, -4) AS title_code
        FROM CAES_HCMODS.PS_JOB_V
        WHERE JOBCODE <> 'CONV'
          AND JOBCODE NOT LIKE ' %'
          AND EFFDT <= ?
        """;

    // Both labor views identify the job row used for the transaction. A missing or
    // conflicting rate on that exact key stays NULL, including on corrections.
    internal const string MonthlyRateSql = """
        (SELECT CASE WHEN MIN(job.MONTHLY_RT) = MAX(job.MONTHLY_RT) THEN MIN(job.MONTHLY_RT) END
         FROM CAES_HCMODS.PS_JOB_V job
         WHERE job.EMPLID = labor.EMPLID AND job.EMPL_RCD = labor.EMPL_RCD
           AND job.EFFDT = labor.EFFDT AND job.EFFSEQ = labor.EFFSEQ)
        """;

    // Column names verified against the warehouse 2026-07-30 (ALL_TAB_COLUMNS for
    // both labor views). PAY_END_DT is the pay period end date used for the window
    // filter; UC_EARN_END_DT is imported for diagnostic display only and must
    // not replace PAY_END_DT in cycle-window or FTE calculations.
    // ACCOUNTING_PERIOD is limited to 1-13 like the 2025 process, which drops
    // the few source rows that carry a year (e.g. 2025) in that column.
    // PRODUCT carries the PPM task (probed 2026-11-30: values like TASK01 and
    // TTDFLT; blank or 000000 on rows with no PPM project). Purpose 40 is pulled
    // because some research payroll is miscoded as 40 at the source; the purpose
    // is corrected from the faculty portfolio after the pull, and rows that stay
    // on 40 are excluded by the purpose classification.
    public static string BuildSalaryQuery(
        IReadOnlyList<string> projects204,
        IReadOnlyList<string> bcbsDepartments,
        int fteDenominatorHours) =>
        $"""
        SELECT
            JOURNAL_ID || '_' || JOURNAL_LINE || '_' || UC_ADDL_SEQ || '_' || EMPLID || '_' || EMPL_RCD || '_' || ERNCD || '_' || RUN_ID AS labor_transaction_id,
            NULLIF(TRIM(OPERATING_UNIT), '') AS entity,
            NULLIF(TRIM(FUND_CODE), '') AS fund,
            NULLIF(TRIM(DEPTID_CF), '') AS financial_department,
            NULLIF(TRIM(UC_DEPTID_ROLLUP), '') AS parent_department,
            NULLIF(TRIM(ACCOUNT), '') AS account,
            NULLIF(TRIM(CLASS_FLD), '') AS purpose,
            NULLIF(TRIM(PROGRAM_CODE), '') AS program,
            NULLIF(TRIM(PROJECT_ID), '') AS project,
            NULLIF(TRIM(CHARTFIELD1), '') AS activity,
            NULLIF(TRIM(PRODUCT), '') AS task,
            NULLIF(TRIM(ERNCD), '') AS erncd,
            NULLIF(TRIM(UC_EARNCD_DESCR), '') AS ern_description,
            NULLIF(TRIM(EMPLID), '') AS employee_id,
            NULLIF(TRIM(POSITION_NBR), '') AS position_number,
            EFFDT AS eff_dt,
            NULLIF(TRIM(SUBSTR(JOBCODE, -4)), '') AS job_code,
            HOURS1 AS hours,
            MONETARY_AMOUNT AS amount,
            CASE WHEN HOURS1 <> 0 THEN MONETARY_AMOUNT / HOURS1 END AS pay_rate,
            {MonthlyRateSql} AS monthly_rate,
            HOURS1 / {fteDenominatorHours} AS calculated_fte,
            PAY_END_DT AS pay_period_end_date,
            UC_EARN_END_DT AS uc_earn_end_date,
            'S' AS fringe_benefit_salary_cd,
            UC_PCT_TOT_PAY AS paid_percent,
            UC_DRV_EFT_PCT AS ern_derived_percent,
            FISCAL_YEAR AS fiscal_year,
            TO_CHAR(ACCOUNTING_PERIOD) AS period,
            EMPL_RCD AS emp_rcd,
            EFFSEQ AS eff_seq
        FROM CAES_HCMODS.PS_UC_LL_SAL_DTL_V labor
        WHERE BUSINESS_UNIT IN ('DVCMP','UCANR')
          AND OPERATING_UNIT IN ('3310','3110')
          AND DML_IND <> 'D'
          AND ACCOUNTING_PERIOD BETWEEN 1 AND 13
          AND PAY_END_DT BETWEEN ? AND ?
          AND NULLIF(TRIM(POSITION_NBR), '') IS NOT NULL
          AND (FUND_CODE = '13U02' OR CLASS_FLD IN ('40','44','45','78'){Source204Arm(projects204)}){BcbsFilter(projects204, bcbsDepartments)}
        """;

    // Column names verified against the warehouse 2026-07-30. The fringe view has
    // no JOBCODE, hours, or percent columns; job_code is backfilled by the title
    // code enrichment step.
    public static string BuildFringeQuery(
        IReadOnlyList<string> projects204,
        IReadOnlyList<string> bcbsDepartments) =>
        $"""
        SELECT
            JOURNAL_ID || '_' || JOURNAL_LINE || '_' || UC_ADDL_SEQ || '_' || EMPLID || '_' || EMPL_RCD || '_' || 'XXX' || '_' || RUN_ID AS labor_transaction_id,
            NULLIF(TRIM(OPERATING_UNIT), '') AS entity,
            NULLIF(TRIM(FUND_CODE), '') AS fund,
            NULLIF(TRIM(DEPTID_CF), '') AS financial_department,
            NULLIF(TRIM(UC_DEPTID_ROLLUP), '') AS parent_department,
            NULLIF(TRIM(ACCOUNT), '') AS account,
            NULLIF(TRIM(CLASS_FLD), '') AS purpose,
            NULLIF(TRIM(PROGRAM_CODE), '') AS program,
            NULLIF(TRIM(PROJECT_ID), '') AS project,
            NULLIF(TRIM(CHARTFIELD1), '') AS activity,
            NULLIF(TRIM(PRODUCT), '') AS task,
            'XXX' AS erncd,
            CAST(NULL AS VARCHAR2(120)) AS ern_description,
            NULLIF(TRIM(EMPLID), '') AS employee_id,
            NULLIF(TRIM(POSITION_NBR), '') AS position_number,
            EFFDT AS eff_dt,
            CAST(NULL AS VARCHAR2(24)) AS job_code,
            0 AS hours,
            MONETARY_AMOUNT AS amount,
            CAST(NULL AS DECIMAL(17,4)) AS pay_rate,
            {MonthlyRateSql} AS monthly_rate,
            0 AS calculated_fte,
            PAY_END_DT AS pay_period_end_date,
            UC_EARN_END_DT AS uc_earn_end_date,
            'F' AS fringe_benefit_salary_cd,
            CAST(NULL AS DECIMAL(7,4)) AS paid_percent,
            CAST(NULL AS DECIMAL(7,4)) AS ern_derived_percent,
            FISCAL_YEAR AS fiscal_year,
            TO_CHAR(ACCOUNTING_PERIOD) AS period,
            EMPL_RCD AS emp_rcd,
            EFFSEQ AS eff_seq
        FROM CAES_HCMODS.PS_UC_LL_FRNG_DTL_V labor
        WHERE BUSINESS_UNIT IN ('DVCMP','UCANR')
          AND OPERATING_UNIT IN ('3310','3110')
          AND DML_IND <> 'D'
          AND ACCOUNTING_PERIOD BETWEEN 1 AND 13
          AND PAY_END_DT BETWEEN ? AND ?
          AND NULLIF(TRIM(POSITION_NBR), '') IS NOT NULL
          AND (FUND_CODE = '13U02' OR CLASS_FLD IN ('40','44','45','78'){Source204Arm(projects204)}){BcbsFilter(projects204, bcbsDepartments)}
        """;

    private static string Source204Arm(IReadOnlyList<string> projects204) =>
        projects204.Count > 0 ? $" OR PROJECT_ID IN ({ImportSql.QuoteList(projects204)})" : string.Empty;

    // BCBS department rows are only reportable on fund 13U02 or a 204 project,
    // the same rule as the AE import (and the 2025 step 7 delete). The IS NULL
    // arm keeps rows with no department: NOT IN against NULL is unknown in
    // Oracle and would otherwise drop them. It checks the trimmed value because
    // Oracle treats '' as NULL, so a space-only DEPTID_CF trims to NULL.
    private static string BcbsFilter(IReadOnlyList<string> projects204, IReadOnlyList<string> bcbsDepartments) =>
        bcbsDepartments.Count > 0
            ? $"\n          AND (TRIM(DEPTID_CF) NOT IN ({ImportSql.QuoteList(bcbsDepartments)}) OR TRIM(DEPTID_CF) IS NULL OR FUND_CODE = '13U02'{Source204Arm(projects204)})"
            : string.Empty;
}
