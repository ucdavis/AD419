using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Server.Core.Data;
using Server.ExpenseReview;
using Server.Models.AutoAssociations;

namespace Server.AutoAssociations;

/// <summary>
/// Read-only reports over the auto-association staging tables. The tables hold
/// one cycle (rebuilt whole by BuildAutoAssociations), so nothing here filters
/// by date. Lists are summary sized; the client pages them.
/// </summary>
public sealed class AutoAssociationReportService(
    DataDbContext dataDbContext,
    IConfiguration configuration) : IAutoAssociationReportService
{
    // One row per NIFA project. Projects is at NIFA x AE grain, so collapse.
    private const string ProjectInfoCte = """
        WITH ProjectInfo AS
        (
            SELECT
                [AccessionNumber],
                MIN([NifaProjectNumber]) AS [NifaProjectNumber],
                MAX([Title]) AS [Title],
                MAX([ProjectDirector]) AS [ProjectDirector],
                MIN([Sfn]) AS [Sfn]
            FROM [data].[Projects]
            GROUP BY [AccessionNumber]
        )
        """;

    public async Task<AutoAssociationBuildDto?> GetBuildAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<AutoAssociationBuildRow>(Command(
            """
            SELECT TOP (1) [BuildId], [CycleStart], [CycleEnd], [BuiltAt],
                   [SummaryRows], [AssociationRows], [ExcludedProjects], [Misclassified204Rows]
            FROM [data].[AutoAssociationBuilds]
            ORDER BY [BuildId] DESC
            """, cancellationToken));
        if (row is null)
        {
            return null;
        }

        return new AutoAssociationBuildDto(
            row.BuildId,
            DateOnly.FromDateTime(row.CycleStart),
            DateOnly.FromDateTime(row.CycleEnd),
            // BuiltAt is stored as UTC (SYSUTCDATETIME), but Dapper reads it back with an unspecified kind.
            new DateTimeOffset(DateTime.SpecifyKind(row.BuiltAt, DateTimeKind.Utc)),
            row.SummaryRows,
            row.AssociationRows,
            row.ExcludedProjects,
            row.Misclassified204Rows);
    }

    private sealed record AutoAssociationBuildRow(int BuildId, DateTime CycleStart, DateTime CycleEnd, DateTime BuiltAt, int SummaryRows, int AssociationRows, int ExcludedProjects, int Misclassified204Rows);

    public async Task<Rule204ReportDto> GetRule204Async(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var projects = (await connection.QueryAsync<AssociatedProjectDto>(Command(
            ProjectInfoCte + """
            , AeProjects AS
            (
                SELECT d.[AccessionNumber], STRING_AGG(d.[AeProject], ', ') WITHIN GROUP (ORDER BY d.[AeProject]) AS [AeProjects]
                FROM (SELECT DISTINCT [AccessionNumber], [AeProject] FROM [data].[StagedAssociations] WHERE [Rule] = N'204') d
                GROUP BY d.[AccessionNumber]
            )
            SELECT
                s.[AccessionNumber],
                p.[NifaProjectNumber],
                p.[Title],
                p.[ProjectDirector],
                ae.[AeProjects],
                SUM(s.[Expenses]) AS [Expenses],
                SUM(s.[Fte]) AS [Fte]
            FROM [data].[StagedAssociations] s
            LEFT JOIN ProjectInfo p ON p.[AccessionNumber] = s.[AccessionNumber]
            LEFT JOIN AeProjects ae ON ae.[AccessionNumber] = s.[AccessionNumber]
            WHERE s.[Rule] = N'204'
            GROUP BY s.[AccessionNumber], p.[NifaProjectNumber], p.[Title], p.[ProjectDirector], ae.[AeProjects]
            ORDER BY s.[AccessionNumber]
            """, cancellationToken))).ToList();

        // A 204 expense stays unassociated when it is misclassified (no 204
        // project owns its AE project), when every 204 project owning its AE
        // project is excluded under $100, or otherwise.
        var unassociated = (await connection.QueryAsync<UnassociatedExpenseDto>(Command(
            """
            SELECT
                e.[ExpenseId], e.[Source], e.[Project], e.[Fund], e.[Account], e.[FinancialDepartment], e.[OrgR],
                e.[EmployeeId], e.[EmployeeName], e.[ExpenseSfn], e.[FteSfn], e.[Expenses], e.[Fte],
                CASE
                    WHEN e.[RuleExclusion] = N'Misclassified204' THEN N'Misclassified204'
                    WHEN e.[Project] IS NULL THEN N'NoAeProject'
                    WHEN EXISTS
                    (
                        SELECT 1 FROM [data].[Projects] p
                        WHERE p.[Sfn] = '204' AND p.[AEProjectNumber] = e.[Project]
                    )
                    AND NOT EXISTS
                    (
                        SELECT 1 FROM [data].[Projects] p
                        WHERE p.[Sfn] = '204' AND p.[AEProjectNumber] = e.[Project]
                          AND NOT EXISTS (SELECT 1 FROM [data].[AutoAssociationExcludedProjects] x WHERE x.[AccessionNumber] = p.[AccessionNumber])
                    ) THEN N'ProjectExcluded'
                    ELSE N'NoRuleMatched'
                END AS [Reason],
                CAST(NULL AS INT) AS [ProratedProjectCount]
            FROM [data].[ExpenseSummary] e
            WHERE e.[ExpenseSfn] = '204'
              AND (e.[RuleExclusion] IS NULL OR e.[RuleExclusion] <> N'W106Travel')
              AND NOT EXISTS (SELECT 1 FROM [data].[StagedAssociations] s WHERE s.[ExpenseId] = e.[ExpenseId])
            ORDER BY e.[Project], e.[ExpenseId]
            """, cancellationToken))).ToList();

        var misclassified = unassociated.Where(row => row.Reason == "Misclassified204").ToList();
        return new Rule204ReportDto(projects, unassociated, misclassified);
    }

    public async Task<Rule20xReportDto> GetRule20xAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        // A rule 20x share belongs to the expense's employee. A pro-rated
        // share belongs to the PI who owns the receiving project, which is
        // always one of the projects rule 20x placed money on. An Override
        // share also belongs to the receiving project's PI and counts with
        // the rule 20x amounts, since it is placed on the project in full.
        var pis = (await connection.QueryAsync<Rule20xPiRow>(Command(
            """
            WITH ProjectPis AS
            (
                SELECT [AccessionNumber], MIN([UcpEmployeeId]) AS [UcpEmployeeId]
                FROM [data].[Projects]
                GROUP BY [AccessionNumber]
            ),
            Shares AS
            (
                SELECT s.[ExpenseSfn], e.[EmployeeId], e.[EmployeeName], s.[AccessionNumber], s.[Rule], s.[Expenses], s.[Fte]
                FROM [data].[StagedAssociations] s
                JOIN [data].[ExpenseSummary] e ON e.[ExpenseId] = s.[ExpenseId]
                WHERE s.[Rule] = N'20x'

                UNION ALL

                SELECT s.[ExpenseSfn], p.[UcpEmployeeId], CAST(NULL AS NVARCHAR(100)), s.[AccessionNumber], s.[Rule], s.[Expenses], s.[Fte]
                FROM [data].[StagedAssociations] s
                JOIN ProjectPis p ON p.[AccessionNumber] = s.[AccessionNumber]
                WHERE s.[Rule] IN (N'20xProrate', N'Override')
            )
            SELECT
                [ExpenseSfn] AS [Sfn],
                [EmployeeId],
                MAX([EmployeeName]) AS [EmployeeName],
                COUNT(DISTINCT CASE WHEN [Rule] IN (N'20x', N'Override') THEN [AccessionNumber] END) AS [ProjectCount],
                SUM(CASE WHEN [Rule] IN (N'20x', N'Override') THEN [Expenses] ELSE 0 END) AS [Expenses],
                SUM(CASE WHEN [Rule] = N'20xProrate' THEN [Expenses] ELSE 0 END) AS [ProratedExpenses],
                SUM([Expenses]) AS [TotalExpenses],
                SUM(CASE WHEN [Rule] IN (N'20x', N'Override') THEN [Fte] ELSE 0 END) AS [Fte],
                SUM(CASE WHEN [Rule] = N'20xProrate' THEN [Fte] ELSE 0 END) AS [ProratedFte],
                SUM([Fte]) AS [TotalFte]
            FROM Shares
            GROUP BY [ExpenseSfn], [EmployeeId]
            ORDER BY [ExpenseSfn], [EmployeeId]
            """, cancellationToken))).ToList();

        var projectCounts = (await connection.QueryAsync<SfnCountRow>(Command(
            """
            SELECT [ExpenseSfn] AS [Sfn], COUNT(DISTINCT [AccessionNumber]) AS [ProjectCount]
            FROM [data].[StagedAssociations]
            WHERE [Rule] IN (N'20x', N'Override')
            GROUP BY [ExpenseSfn]
            """, cancellationToken))).ToDictionary(row => row.Sfn, row => row.ProjectCount);

        var labels = (await connection.QueryAsync<SfnLabelRow>(Command(
            "SELECT [Sfn], [Label] FROM [data].[Sfns] WHERE [Sfn] IN ('201', '202', '205')", cancellationToken)))
            .ToDictionary(row => row.Sfn, row => row.Label);

        var sfns = new List<Rule20xSfnDto>();
        foreach (var sfn in new[] { "201", "202", "205" })
        {
            var sfnPis = pis
                .Where(row => row.Sfn == sfn)
                .Select(row => new Rule20xPiDto(
                    row.EmployeeId, row.EmployeeName, row.ProjectCount,
                    row.Expenses, row.ProratedExpenses, row.TotalExpenses,
                    row.Fte, row.ProratedFte, row.TotalFte))
                .ToList();
            sfns.Add(new Rule20xSfnDto(
                sfn,
                labels.GetValueOrDefault(sfn),
                sfnPis.Sum(row => row.Expenses),
                sfnPis.Sum(row => row.ProratedExpenses),
                sfnPis.Sum(row => row.TotalExpenses),
                sfnPis.Sum(row => row.Fte),
                sfnPis.Sum(row => row.ProratedFte),
                sfnPis.Sum(row => row.TotalFte),
                projectCounts.GetValueOrDefault(sfn),
                sfnPis));
        }

        // Rule 20x follows the employee; a 201/202/205 expense is left over
        // when the summary row has no employee (AE rows never do) or the
        // employee owns no project of that SFN. A 201/202 leftover is then
        // pro-rated when rule 20x placed money on the same fund and financial
        // department, or failing that on the same fund; it stays listed here with the number of projects it
        // went to (0: no match, still unassociated). 205 is never pro-rated,
        // so its count is null. Rows with no match come first.
        var unassociated = (await connection.QueryAsync<UnassociatedExpenseDto>(Command(
            """
            SELECT
                e.[ExpenseId], e.[Source], e.[Project], e.[Fund], e.[Account], e.[FinancialDepartment], e.[OrgR],
                e.[EmployeeId], e.[EmployeeName], e.[ExpenseSfn], e.[FteSfn], e.[Expenses], e.[Fte],
                CASE
                    WHEN e.[EmployeeId] IS NULL THEN N'NoEmployee'
                    WHEN NOT EXISTS
                    (
                        SELECT 1 FROM [data].[Projects] p
                        WHERE p.[UcpEmployeeId] = e.[EmployeeId] AND p.[Sfn] = e.[ExpenseSfn]
                    ) THEN N'NoProject'
                    ELSE N'NoRuleMatched'
                END AS [Reason],
                pr.[ProratedProjectCount]
            FROM [data].[ExpenseSummary] e
            CROSS APPLY
            (
                SELECT CASE
                    WHEN e.[ExpenseSfn] IN ('201', '202') THEN
                        (SELECT COUNT(*) FROM [data].[StagedAssociations] s WHERE s.[ExpenseId] = e.[ExpenseId] AND s.[Rule] = N'20xProrate')
                END AS [ProratedProjectCount]
            ) pr
            WHERE e.[ExpenseSfn] IN ('201', '202', '205')
              AND e.[RuleExclusion] IS NULL
              AND NOT EXISTS (SELECT 1 FROM [data].[StagedAssociations] s WHERE s.[ExpenseId] = e.[ExpenseId] AND s.[Rule] <> N'20xProrate')
            ORDER BY e.[ExpenseSfn], CASE WHEN pr.[ProratedProjectCount] = 0 THEN 0 ELSE 1 END, e.[EmployeeId], e.[ExpenseId]
            """, cancellationToken))).ToList();

        return new Rule20xReportDto(sfns, unassociated);
    }

    public async Task<Rule220ReportDto> GetRule220Async(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var projects = (await connection.QueryAsync<AssociatedProjectDto>(Command(
            ProjectInfoCte + """
            SELECT
                s.[AccessionNumber],
                p.[NifaProjectNumber],
                p.[Title],
                p.[ProjectDirector],
                CAST(NULL AS NVARCHAR(MAX)) AS [AeProjects],
                SUM(s.[Expenses]) AS [Expenses],
                SUM(s.[Fte]) AS [Fte]
            FROM [data].[StagedAssociations] s
            LEFT JOIN ProjectInfo p ON p.[AccessionNumber] = s.[AccessionNumber]
            WHERE s.[Rule] = N'220'
            GROUP BY s.[AccessionNumber], p.[NifaProjectNumber], p.[Title], p.[ProjectDirector]
            ORDER BY s.[AccessionNumber]
            """, cancellationToken))).ToList();

        // Every included SFN 220 expense that rule 220 did not take: AE rows
        // (no employee), payroll on an FTE line other than 241, employees
        // with no project or only excluded 204 projects. They all wait for
        // manual association.
        var unassociated = (await connection.QueryAsync<UnassociatedExpenseDto>(Command(
            """
            SELECT
                e.[ExpenseId], e.[Source], e.[Project], e.[Fund], e.[Account], e.[FinancialDepartment], e.[OrgR],
                e.[EmployeeId], e.[EmployeeName], e.[ExpenseSfn], e.[FteSfn], e.[Expenses], e.[Fte],
                CASE
                    WHEN e.[EmployeeId] IS NULL THEN N'NoEmployee'
                    WHEN e.[FteSfn] IS NULL OR e.[FteSfn] <> '241' THEN N'NoFteLine'
                    WHEN NOT EXISTS (SELECT 1 FROM [data].[Projects] p WHERE p.[UcpEmployeeId] = e.[EmployeeId]) THEN N'NoProject'
                    WHEN NOT EXISTS
                    (
                        SELECT 1 FROM [data].[Projects] p
                        WHERE p.[UcpEmployeeId] = e.[EmployeeId]
                          AND NOT EXISTS (SELECT 1 FROM [data].[AutoAssociationExcludedProjects] x WHERE x.[AccessionNumber] = p.[AccessionNumber])
                    ) THEN N'ProjectExcluded'
                    ELSE N'NoRuleMatched'
                END AS [Reason],
                CAST(NULL AS INT) AS [ProratedProjectCount]
            FROM [data].[ExpenseSummary] e
            WHERE e.[ExpenseSfn] = '220'
              AND (e.[RuleExclusion] IS NULL OR e.[RuleExclusion] <> N'W106Travel')
              AND NOT EXISTS (SELECT 1 FROM [data].[StagedAssociations] s WHERE s.[ExpenseId] = e.[ExpenseId])
            ORDER BY e.[EmployeeId], e.[ExpenseId]
            """, cancellationToken))).ToList();

        return new Rule220ReportDto(projects, unassociated);
    }

    private sealed record Rule20xPiRow(string Sfn, string EmployeeId, string? EmployeeName, int ProjectCount, decimal Expenses, decimal ProratedExpenses, decimal TotalExpenses, decimal Fte, decimal ProratedFte, decimal TotalFte);

    private sealed record SfnCountRow(string Sfn, int ProjectCount);

    private sealed record SfnLabelRow(string Sfn, string? Label);

    public async Task<IReadOnlyList<ExcludedProjectDto>> GetExcludedProjectsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<ExcludedProjectDto>(Command(
            ProjectInfoCte + """
            SELECT
                x.[AccessionNumber],
                x.[NifaProjectNumber],
                p.[Title],
                p.[ProjectDirector],
                (
                    SELECT STRING_AGG(ae.[AEProjectNumber], ', ') WITHIN GROUP (ORDER BY ae.[AEProjectNumber])
                    FROM (SELECT DISTINCT [AEProjectNumber] FROM [data].[Projects] WHERE [AccessionNumber] = x.[AccessionNumber] AND [AEProjectNumber] IS NOT NULL) ae
                ) AS [AeProjects],
                x.[Total]
            FROM [data].[AutoAssociationExcludedProjects] x
            LEFT JOIN ProjectInfo p ON p.[AccessionNumber] = x.[AccessionNumber]
            ORDER BY x.[AccessionNumber]
            """, cancellationToken));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<FteOverOneDto>> GetFteOverOneAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<FteOverOneDto>(Command(
            """
            SELECT [EmployeeId], MAX([EmployeeName]) AS [EmployeeName], SUM([Fte]) AS [Fte]
            FROM [data].[ExpenseSummary]
            WHERE [Source] = N'UCPath' AND [EmployeeId] IS NOT NULL
            GROUP BY [EmployeeId]
            HAVING SUM([Fte]) > 1.1
            ORDER BY SUM([Fte]) DESC, [EmployeeId]
            """, cancellationToken));
        return rows.ToList();
    }

    // PI payroll that v_TransactionSfn moved from FTE line 242 to 241. The
    // summary stores only the adjusted line, so a moved row is one on 241
    // whose title's staff type line is 242; the PI rule is the only way that
    // happens, as long as Titles and StaffTypes are unchanged since the
    // build. Review only.
    public async Task<IReadOnlyList<PiFteAdjustmentDto>> GetPiFteAdjustmentsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        // Column order matches the record's constructor; Dapper maps by position.
        var rows = await connection.QueryAsync<PiFteAdjustmentDto>(Command(
            """
            SELECT
                e.[EmployeeId],
                MAX(e.[EmployeeName]) AS [EmployeeName],
                e.[JobCode],
                MAX(ti.[Name]) AS [TitleName],
                st.[FteSfn] AS [TitleFteSfn],
                e.[FteSfn],
                SUM(e.[Expenses]) AS [Expenses],
                SUM(e.[Fte]) AS [Fte],
                COUNT(*) AS [RowCount]
            FROM [data].[ExpenseSummary] e
            JOIN [data].[Titles] ti ON ti.[TitleCode] = e.[JobCode]
            JOIN [data].[StaffTypes] st ON st.[StaffTypeCode] = ti.[StaffTypeCode]
            WHERE e.[FteSfn] = '241' AND st.[FteSfn] = '242'
            GROUP BY e.[EmployeeId], e.[JobCode], st.[FteSfn], e.[FteSfn]
            ORDER BY MAX(e.[EmployeeName]), e.[EmployeeId], e.[JobCode]
            """, cancellationToken));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<PreAssociationTotalDto>> GetPreAssociationTotalsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<PreAssociationTotalDto>(Command(
            """
            SELECT
                e.[OrgR],
                e.[FinancialDepartment],
                NULLIF(cs.[Description], '') AS [FinancialDepartmentName],
                e.[ExpenseSfn],
                sf.[Label] AS [SfnLabel],
                e.[FteSfn],
                SUM(e.[Expenses]) AS [Expenses],
                SUM(e.[Fte]) AS [Fte]
            FROM [data].[ExpenseSummary] e
            LEFT JOIN [data].[ChartSegments] cs ON cs.[SegmentName] = 'FinancialDepartment' AND cs.[Code] = e.[FinancialDepartment]
            LEFT JOIN [data].[Sfns] sf ON sf.[Sfn] = e.[ExpenseSfn]
            -- W106 travel is reported outside the report.
            WHERE e.[RuleExclusion] IS NULL OR e.[RuleExclusion] <> N'W106Travel'
            GROUP BY e.[OrgR], e.[FinancialDepartment], cs.[Description], e.[ExpenseSfn], sf.[Label], e.[FteSfn]
            ORDER BY e.[OrgR], e.[FinancialDepartment], e.[ExpenseSfn], e.[FteSfn]
            """, cancellationToken));
        return rows.ToList();
    }

    // W106 travel: the summary rows the build set aside (Multi-State funds
    // 21013 to 21016 with no AE project) and the included cycle transactions
    // behind them, for the email that reports them outside the report. The
    // transactions are the members of those flagged rows, matched on the
    // summary's grouping keys, so the list always reconciles with the total
    // the build set aside: a build made before the W106 rule lists nothing,
    // and rows imported after the build are not listed until it is rebuilt.
    public async Task<W106TravelReportDto> GetW106TravelAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var total = await connection.ExecuteScalarAsync<decimal>(Command(
            """
            SELECT COALESCE(SUM([Expenses]), 0)
            FROM [data].[ExpenseSummary]
            WHERE [RuleExclusion] = N'W106Travel'
            """, cancellationToken));

        var transactions = (await connection.QueryAsync<W106TravelTransactionRow>(Command(
            $$"""
            DECLARE @cycleStart DATE, @cycleEnd DATE;
            SELECT TOP (1) @cycleStart = [CycleStart], @cycleEnd = [CycleEnd]
            FROM [data].[AutoAssociationBuilds]
            ORDER BY [BuildId] DESC;

            SELECT
                N'AE' AS [Source],
                CAST(a.[Id] AS NVARCHAR(125)) AS [TransactionId],
                CAST(a.[JournalAcctDate] AS DATETIME2) AS [Date],
                a.[PeriodName] AS [AccountingPeriod],
                a.[Fund], a.[FinancialDepartment], a.[Account], a.[AccountDescription], a.[Activity],
                CAST(NULL AS NVARCHAR(100)) AS [EmployeeName],
                a.[JournalLineDescription] AS [Description],
                COALESCE(a.[Amount], 0) AS [Amount]
            FROM [data].[AETransactions] a
            JOIN [data].[v_TransactionInclusion] i ON i.[Source] = N'AE' AND i.[AeTransactionId] = a.[Id]
            LEFT JOIN [data].[v_TransactionOrgR] o ON o.[Source] = N'AE' AND o.[AeTransactionId] = a.[Id]
            WHERE i.[Included] = 1
              AND TRY_CONVERT(DATE, CONCAT('01-', a.[PeriodName]), 6) BETWEEN @cycleStart AND @cycleEnd
              AND EXISTS
              (
                  SELECT 1 FROM [data].[ExpenseSummary] e
                  WHERE e.[RuleExclusion] = N'W106Travel' AND e.[Source] = N'AE'
                    AND {{W106MembershipSql("a", employee: false)}}
              )

            UNION ALL

            SELECT
                N'UCPath',
                u.[LaborTransactionId],
                u.[PayPeriodEndDate],
                FORMAT(ucPeriod.[PeriodStart], 'MMM-yy', 'en-US'),
                u.[Fund], u.[FinancialDepartment], u.[Account], CAST(NULL AS NVARCHAR(400)), u.[Activity],
                u.[EmployeeName],
                u.[ErnDescription],
                u.[Amount]
            FROM [data].[UcPathTransactions] u
            -- Accounting period from the posting fiscal year and period, as Expense
            -- Review shows it; PayPeriodEndDate stays the transaction date.
            OUTER APPLY
            (
                SELECT {{ExpenseReviewPeriodSql.UcPathPeriodStart("u.[FiscalYear]", "TRY_CONVERT(INT, NULLIF(u.[Period], ''))")}} AS [PeriodStart]
            ) ucPeriod
            JOIN [data].[v_TransactionInclusion] i ON i.[Source] = N'UCPath' AND i.[LaborTransactionId] = u.[LaborTransactionId]
            LEFT JOIN [data].[v_TransactionOrgR] o ON o.[Source] = N'UCPath' AND o.[LaborTransactionId] = u.[LaborTransactionId]
            WHERE i.[Included] = 1
              AND CAST(u.[PayPeriodEndDate] AS DATE) BETWEEN @cycleStart AND @cycleEnd
              AND EXISTS
              (
                  SELECT 1 FROM [data].[ExpenseSummary] e
                  WHERE e.[RuleExclusion] = N'W106Travel' AND e.[Source] = N'UCPath'
                    AND {{W106MembershipSql("u", employee: true)}}
              )
            ORDER BY [Fund], [Date], [TransactionId];
            """, cancellationToken)))
            .Select(row => new W106TravelTransactionDto(
                row.Source,
                row.TransactionId,
                row.Date is null ? null : DateOnly.FromDateTime(row.Date.Value),
                row.AccountingPeriod,
                row.Fund,
                row.FinancialDepartment,
                row.Account,
                row.AccountDescription,
                row.Activity,
                row.EmployeeName,
                row.Description,
                row.Amount))
            .ToList();

        return new W106TravelReportDto(total, transactions);
    }

    // A transaction belongs to a summary row when it shares every grouping key
    // BuildAutoAssociations groups by. Account is NULL on summary rows from a
    // build made before account joined the grain.
    private static string W106MembershipSql(string alias, bool employee)
    {
        var fields = new List<(string Summary, string Transaction)>
        {
            ("OrgR", "o.[OrgR]"), ("Entity", $"{alias}.[Entity]"), ("Project", $"{alias}.[Project]"),
            ("Activity", $"{alias}.[Activity]"), ("Fund", $"{alias}.[Fund]"),
            ("FinancialDepartment", $"{alias}.[FinancialDepartment]"),
            ("ExpenseSfn", "i.[ExpenseSfn]"), ("FteSfn", "i.[FteSfn]"),
        };
        if (employee)
        {
            fields.Add(("EmployeeId", $"{alias}.[EmployeeId]"));
            fields.Add(("EmployeeName", $"{alias}.[EmployeeName]"));
            fields.Add(("JobCode", $"{alias}.[JobCode]"));
        }

        var conditions = fields.Select(field =>
            $"(e.[{field.Summary}] = {field.Transaction} OR (e.[{field.Summary}] IS NULL AND {field.Transaction} IS NULL))");
        return string.Join("\n AND ", conditions.Append($"(e.[Account] = {alias}.[Account] OR e.[Account] IS NULL)"));
    }

    private sealed record W106TravelTransactionRow(string Source, string TransactionId, DateTime? Date, string? AccountingPeriod, string? Fund, string? FinancialDepartment, string? Account, string? AccountDescription, string? Activity, string? EmployeeName, string? Description, decimal Amount);

    internal async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connectionString = DataDbConnection.Resolve(configuration, dataDbContext.Database.GetConnectionString());
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    internal static CommandDefinition Command(string sql, CancellationToken cancellationToken, object? parameters = null) =>
        new(sql, parameters, commandTimeout: DataDbConnection.ImportCommandTimeoutSeconds, cancellationToken: cancellationToken);
}
