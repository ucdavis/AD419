CREATE PROCEDURE [data].[BuildAutoAssociations]
    @cycleStart DATE,
    @cycleEnd   DATE
AS
BEGIN
    SET NOCOUNT ON;
    -- Any failure rolls back the whole build so staging is never half built.
    SET XACT_ABORT ON;

    -- Builds the expense summary and the staged auto-associations for the
    -- current cycle, replacing whatever was there. Field Station and CE
    -- Specialist uploads are not part of this build; final reports add them.
    -- Called when OrgR Review completes; cleared when an upstream stage
    -- reopens (AutoAssociationBuilder).

    IF @cycleStart IS NULL OR @cycleEnd IS NULL
        THROW 50000, '@cycleStart and @cycleEnd are required.', 1;
    IF @cycleStart > @cycleEnd
        THROW 50000, '@cycleStart must not be after @cycleEnd.', 1;
    IF NOT EXISTS (SELECT 1 FROM [data].[Projects])
        THROW 50000, 'Projects is empty; run the Data Import before building auto-associations.', 1;

    BEGIN TRAN;

    DELETE FROM [data].[StagedAssociations];
    DELETE FROM [data].[AutoAssociationExcludedProjects];
    DELETE FROM [data].[ExpenseSummary];
    DELETE FROM [data].[AutoAssociationBuilds];

    -- Included transactions in the cycle window, grouped like last year's
    -- ad419_Transactions_Summary plus account. A UCPath row's FTE counts only
    -- when its ERN code is classified included (dollars always count). AE rows
    -- carry no FTE.
    -- A row is dropped only when it has neither dollars nor FTE. FTE stays
    -- even when its dollars net to zero (a payment and its correction).
    -- This is a change in FTE methodology from last year's summary, which
    -- dropped every row whose dollars netted to zero and its FTE with it.
    -- Adding account to the grain made that rule drop FTE whenever a payment
    -- and its correction shared an account apart from the rest of the pay, so
    -- FTE is now kept on its own terms. A kept row can have 0 dollars.
    SELECT
        x.[Source], x.[OrgR], x.[Entity], x.[Project], x.[Activity], x.[Fund], x.[FinancialDepartment], x.[Account],
        x.[EmployeeId], x.[EmployeeName], x.[JobCode], x.[ExpenseSfn], x.[FteSfn],
        SUM(x.[Amount]) AS [Expenses], SUM(x.[Fte]) AS [Fte]
    INTO #Summary
    FROM
    (
        SELECT
            CAST(N'AE' AS NVARCHAR(12)) AS [Source], o.[OrgR], a.[Entity], a.[Project], a.[Activity], a.[Fund], a.[FinancialDepartment], a.[Account],
            CAST(NULL AS NVARCHAR(10)) AS [EmployeeId], CAST(NULL AS NVARCHAR(100)) AS [EmployeeName], CAST(NULL AS NVARCHAR(4)) AS [JobCode],
            i.[ExpenseSfn], i.[FteSfn],
            COALESCE(a.[Amount], 0) AS [Amount], CAST(0 AS DECIMAL(9, 6)) AS [Fte]
        FROM [data].[AETransactions] a
        JOIN [data].[v_TransactionInclusion] i ON i.[Source] = N'AE' AND i.[AeTransactionId] = a.[Id]
        LEFT JOIN [data].[v_TransactionOrgR] o ON o.[Source] = N'AE' AND o.[AeTransactionId] = a.[Id]
        WHERE i.[Included] = 1
          AND TRY_CONVERT(DATE, CONCAT('01-', a.[PeriodName]), 6) BETWEEN @cycleStart AND @cycleEnd

        UNION ALL

        SELECT
            CAST(N'UCPath' AS NVARCHAR(12)), o.[OrgR], u.[Entity], u.[Project], u.[Activity], u.[Fund], u.[FinancialDepartment], u.[Account],
            u.[EmployeeId], u.[EmployeeName], u.[JobCode],
            i.[ExpenseSfn], i.[FteSfn],
            u.[Amount], CASE WHEN i.[ErnIncludeInReport] = 1 THEN u.[CalculatedFte] ELSE CAST(0 AS DECIMAL(9, 6)) END
        FROM [data].[UcPathTransactions] u
        JOIN [data].[v_TransactionInclusion] i ON i.[Source] = N'UCPath' AND i.[LaborTransactionId] = u.[LaborTransactionId]
        LEFT JOIN [data].[v_TransactionOrgR] o ON o.[Source] = N'UCPath' AND o.[LaborTransactionId] = u.[LaborTransactionId]
        WHERE i.[Included] = 1
          AND CAST(u.[PayPeriodEndDate] AS DATE) BETWEEN @cycleStart AND @cycleEnd
    ) x
    GROUP BY x.[Source], x.[OrgR], x.[Entity], x.[Project], x.[Activity], x.[Fund], x.[FinancialDepartment], x.[Account],
             x.[EmployeeId], x.[EmployeeName], x.[JobCode], x.[ExpenseSfn], x.[FteSfn]
    HAVING SUM(x.[Amount]) <> 0 OR SUM(x.[Fte]) <> 0;

    -- Every included row must already have an OrgR (the OrgR Review gate
    -- guarantees it); fail closed rather than insert a NULL.
    IF EXISTS (SELECT 1 FROM #Summary WHERE [OrgR] IS NULL)
        THROW 50000, 'An included transaction has no OrgR; complete the OrgR Review mappings first.', 1;

    INSERT INTO [data].[ExpenseSummary]
        ([Source], [OrgR], [Entity], [Project], [Activity], [Fund], [FinancialDepartment], [Account],
         [EmployeeId], [EmployeeName], [JobCode], [ExpenseSfn], [FteSfn], [Expenses], [Fte])
    SELECT [Source], [OrgR], [Entity], [Project], [Activity], [Fund], [FinancialDepartment], [Account],
           [EmployeeId], [EmployeeName], [JobCode], [ExpenseSfn], [FteSfn], [Expenses], [Fte]
    FROM #Summary;

    DROP TABLE #Summary;

    -- A 204 expense whose AE project is not on any 204 NIFA project cannot be
    -- associated. v_TransactionInclusion already excludes these rows
    -- (Sfn204NotOnProjectList), so this flag is a backstop that should match
    -- nothing. A 204 row with no AE project at all is left unflagged.
    UPDATE s
    SET [RuleExclusion] = N'Misclassified204'
    FROM [data].[ExpenseSummary] s
    WHERE s.[Source] IN (N'AE', N'UCPath')
      AND s.[ExpenseSfn] = '204'
      AND s.[Project] IS NOT NULL
      AND NOT EXISTS
      (
          SELECT 1 FROM [data].[Projects] p
          WHERE p.[Sfn] = '204' AND p.[AEProjectNumber] = s.[Project]
      );

    -- W106 travel: Multi-State travel on funds 21013 to 21016 with no AE
    -- project (0000000000) is reported to NIFA outside the report, by email. It
    -- stays in the summary so the W106 Travel tab can list it, but no rule
    -- associates it and the final report leaves it out
    -- (v_AssociationsAppExpenses). AE rows only: payroll on these funds is not
    -- travel and stays in the report with its FTE.
    UPDATE s
    SET [RuleExclusion] = N'W106Travel'
    FROM [data].[ExpenseSummary] s
    WHERE s.[RuleExclusion] IS NULL
      AND s.[Source] = N'AE'
      AND s.[Fund] IN ('21013', '21014', '21015', '21016')
      AND s.[Project] = '0000000000';

    -- Under-$100 rule, 204 projects only. A 204 NIFA project's total is the
    -- included expenses on its AE projects (AE and UCPath alike). Under $100,
    -- including $0, it gets no associations at all: not its own 204 expenses
    -- and no share of its PI's 13U02 proration. Non-204 projects have no
    -- expenses of their own (everything reaches them by proration), so the
    -- rule does not apply to them. An AE project shared by two 204 NIFA
    -- projects counts in full for each; that is accepted.
    INSERT INTO [data].[AutoAssociationExcludedProjects] ([AccessionNumber], [NifaProjectNumber], [Total])
    SELECT p.[AccessionNumber], MIN(p.[NifaProjectNumber]), COALESCE(SUM(t.[Expenses]), 0)
    FROM (SELECT DISTINCT [AccessionNumber], [NifaProjectNumber], [AEProjectNumber] FROM [data].[Projects] WHERE [Sfn] = '204') p
    LEFT JOIN
    (
        SELECT s.[Project], SUM(s.[Expenses]) AS [Expenses]
        FROM [data].[ExpenseSummary] s
        WHERE s.[Project] IS NOT NULL
        GROUP BY s.[Project]
    ) t ON t.[Project] = p.[AEProjectNumber]
    GROUP BY p.[AccessionNumber]
    HAVING COALESCE(SUM(t.[Expenses]), 0) < 100;

    -- Run the rules; the function skips the excluded projects.
    INSERT INTO [data].[StagedAssociations]
        ([ExpenseId], [Rule], [OrgR], [AeProject], [AccessionNumber], [ExpenseSfn], [Expenses], [Fte], [FteSfn])
    SELECT [ExpenseId], [Rule], [OrgR], [AeProject], [AccessionNumber], [ExpenseSfn], [Expenses], [Fte], [FteSfn]
    FROM [data].[AutoAssociationCandidates]();

    INSERT INTO [data].[AutoAssociationBuilds]
        ([CycleStart], [CycleEnd], [SummaryRows], [AssociationRows], [ExcludedProjects], [Misclassified204Rows])
    SELECT
        @cycleStart,
        @cycleEnd,
        (SELECT COUNT(*) FROM [data].[ExpenseSummary]),
        (SELECT COUNT(*) FROM [data].[StagedAssociations]),
        (SELECT COUNT(*) FROM [data].[AutoAssociationExcludedProjects]),
        (SELECT COUNT(*) FROM [data].[ExpenseSummary] WHERE [RuleExclusion] = N'Misclassified204');

    COMMIT;

    SELECT [BuildId], [SummaryRows], [AssociationRows], [ExcludedProjects], [Misclassified204Rows]
    FROM [data].[AutoAssociationBuilds];
END
