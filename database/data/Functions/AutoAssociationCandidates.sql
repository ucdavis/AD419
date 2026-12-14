CREATE FUNCTION [data].[AutoAssociationCandidates]
(
    @cycleStart DATE,
    @cycleEnd DATE
)
RETURNS TABLE
AS
RETURN
(
    -- Every association the rules would make from the current ExpenseSummary
    -- against the eligible projects: the cycle project list minus
    -- AutoAssociationExcludedProjects. Called once by BuildAutoAssociations
    -- after AutoAssociationExcludedProjects is filled. Rules run in order (204,
    -- 20x, 220, the one-off Override, then the 20x pro-rate of what 20x left);
    -- an expense taken by an earlier rule is skipped by later ones. Summary rows with a
    -- RuleExclusion never participate. The NOT EXISTS chain between rules is
    -- defensive: v_TransactionSfn gives fund 13U02 an unconditional 220, so a
    -- row can never qualify for both 204 and 220. Field Station and CE
    -- Specialist uploads never enter the rules.
    WITH Eligible AS
    (
        SELECT p.[AccessionNumber], p.[UcpEmployeeId], p.[Sfn], p.[AEProjectNumber]
        FROM [data].[Projects] p
        WHERE NOT EXISTS
        (
            SELECT 1 FROM [data].[AutoAssociationExcludedProjects] x
            WHERE x.[AccessionNumber] = p.[AccessionNumber]
        )
    ),
    Summary AS
    (
        SELECT * FROM [data].[ExpenseSummary] WHERE [RuleExclusion] IS NULL
    ),
    -- Rule 204: expense on a 204 AE project goes to that project's NIFA
    -- project(s). One AE project on several NIFA projects is split equally.
    Projects204 AS
    (
        SELECT e.[AEProjectNumber], e.[AccessionNumber],
               COUNT(*) OVER (PARTITION BY e.[AEProjectNumber]) AS [AccessionCount]
        FROM (SELECT DISTINCT [AEProjectNumber], [AccessionNumber] FROM Eligible WHERE [Sfn] = '204' AND [AEProjectNumber] IS NOT NULL) e
    ),
    Rule204 AS
    (
        SELECT s.[ExpenseId], CAST(N'204' AS NVARCHAR(10)) AS [Rule], s.[OrgR], s.[Project] AS [AeProject], m.[AccessionNumber],
               s.[ExpenseSfn], s.[Expenses] / m.[AccessionCount] AS [Expenses], s.[Fte] / m.[AccessionCount] AS [Fte], s.[FteSfn]
        FROM Summary s
        JOIN Projects204 m ON m.[AEProjectNumber] = s.[Project]
        WHERE s.[Source] IN (N'AE', N'UCPath') AND s.[ExpenseSfn] = '204'
    ),
    -- Rule 20x: 201/202/205 expenses follow the employee to their own projects
    -- of the same SFN, divided equally.
    ProjectsBySfn AS
    (
        SELECT e.[UcpEmployeeId], e.[Sfn], e.[AccessionNumber],
               COUNT(*) OVER (PARTITION BY e.[UcpEmployeeId], e.[Sfn]) AS [ProjectCount]
        FROM (SELECT DISTINCT [UcpEmployeeId], [Sfn], [AccessionNumber] FROM Eligible WHERE [Sfn] IN ('201', '202', '205') AND [UcpEmployeeId] IS NOT NULL) e
    ),
    Rule20x AS
    (
        SELECT s.[ExpenseId], CAST(N'20x' AS NVARCHAR(10)) AS [Rule], s.[OrgR], s.[Project] AS [AeProject], m.[AccessionNumber],
               s.[ExpenseSfn], s.[Expenses] / m.[ProjectCount] AS [Expenses], s.[Fte] / m.[ProjectCount] AS [Fte], s.[FteSfn]
        FROM Summary s
        JOIN ProjectsBySfn m ON m.[UcpEmployeeId] = s.[EmployeeId] AND m.[Sfn] = s.[ExpenseSfn]
        WHERE s.[Source] IN (N'AE', N'UCPath') AND s.[ExpenseSfn] IN ('201', '202', '205')
          AND NOT EXISTS (SELECT 1 FROM Rule204 r WHERE r.[ExpenseId] = s.[ExpenseId])
    ),
    -- Rule 220: 13U02 PI expenses (FTE line 241) across all the PI's projects.
    ProjectsAll AS
    (
        SELECT e.[UcpEmployeeId], e.[AccessionNumber],
               COUNT(*) OVER (PARTITION BY e.[UcpEmployeeId]) AS [ProjectCount]
        FROM (SELECT DISTINCT [UcpEmployeeId], [AccessionNumber] FROM Eligible WHERE [UcpEmployeeId] IS NOT NULL) e
    ),
    Rule220 AS
    (
        SELECT s.[ExpenseId], CAST(N'220' AS NVARCHAR(10)) AS [Rule], s.[OrgR], s.[Project] AS [AeProject], m.[AccessionNumber],
               CAST('220' AS NVARCHAR(10)) AS [ExpenseSfn], s.[Expenses] / m.[ProjectCount] AS [Expenses], s.[Fte] / m.[ProjectCount] AS [Fte], s.[FteSfn]
        FROM Summary s
        JOIN ProjectsAll m ON m.[UcpEmployeeId] = s.[EmployeeId]
        WHERE s.[Source] IN (N'AE', N'UCPath') AND s.[Fund] = '13U02' AND s.[FteSfn] = '241'
          AND NOT EXISTS (SELECT 1 FROM Rule204 r WHERE r.[ExpenseId] = s.[ExpenseId])
          AND NOT EXISTS (SELECT 1 FROM Rule20x r WHERE r.[ExpenseId] = s.[ExpenseId])
    ),
    -- Override: a one-off rule agreed with the department for the 2025-26
    -- cycle (federal fiscal year 2026) only; any other cycle skips it.
    -- Expenses on AE project GLABAE0726, financial department 9ABAE02, funds
    -- 21015 and 21016, that no earlier rule took, go in full to
    -- CA-D-BAE-2958-RR (accession 7011977). Skipped when that project is not
    -- eligible (not on the project list, or excluded under $100).
    RuleOverride AS
    (
        SELECT s.[ExpenseId], CAST(N'Override' AS NVARCHAR(10)) AS [Rule], s.[OrgR], s.[Project] AS [AeProject], m.[AccessionNumber],
               s.[ExpenseSfn], s.[Expenses], s.[Fte], s.[FteSfn]
        FROM Summary s
        JOIN (SELECT DISTINCT [AccessionNumber] FROM Eligible WHERE [AccessionNumber] = '7011977') m ON 1 = 1
        WHERE @cycleStart = '2025-10-01' AND @cycleEnd = '2026-09-30'
          AND s.[Source] IN (N'AE', N'UCPath')
          AND s.[Project] = 'GLABAE0726'
          AND s.[FinancialDepartment] = '9ABAE02'
          AND s.[Fund] IN ('21015', '21016')
          AND NOT EXISTS (SELECT 1 FROM Rule204 r WHERE r.[ExpenseId] = s.[ExpenseId])
          AND NOT EXISTS (SELECT 1 FROM Rule20x r WHERE r.[ExpenseId] = s.[ExpenseId])
          AND NOT EXISTS (SELECT 1 FROM Rule220 r WHERE r.[ExpenseId] = s.[ExpenseId])
    ),
    -- Rule 20x pro-rate: a 201/202 row no earlier rule took is split across the
    -- projects rule 20x placed money on with the same fund SFN, financial
    -- department and fund, weighted by each project's rule 20x dollars there.
    -- When rule 20x placed nothing on that fund and department, the row falls
    -- back to the projects rule 20x placed money on with the same fund SFN and
    -- fund, in any department, weighted the same way. Both levels are labeled
    -- 20xProrate. Only projects with a positive total count, so no weight is
    -- negative. Dollars and FTE both follow the dollar weights. Both weights
    -- are cast to DECIMAL(19, 4) and the multiply comes first, so SQL Server
    -- keeps at least 6 decimal places before the final cast.
    ProrateLeftover AS
    (
        SELECT s.*
        FROM Summary s
        WHERE s.[Source] IN (N'AE', N'UCPath') AND s.[ExpenseSfn] IN ('201', '202')
          AND NOT EXISTS (SELECT 1 FROM Rule204 r WHERE r.[ExpenseId] = s.[ExpenseId])
          AND NOT EXISTS (SELECT 1 FROM Rule20x r WHERE r.[ExpenseId] = s.[ExpenseId])
          AND NOT EXISTS (SELECT 1 FROM Rule220 r WHERE r.[ExpenseId] = s.[ExpenseId])
          AND NOT EXISTS (SELECT 1 FROM RuleOverride r WHERE r.[ExpenseId] = s.[ExpenseId])
    ),
    ProrateWeights AS
    (
        SELECT w.[ExpenseSfn], w.[FinancialDepartment], w.[Fund], w.[AccessionNumber], w.[Weight],
               CAST(SUM(w.[Weight]) OVER (PARTITION BY w.[ExpenseSfn], w.[FinancialDepartment], w.[Fund]) AS DECIMAL(19, 4)) AS [GroupWeight]
        FROM
        (
            SELECT s.[ExpenseSfn], s.[FinancialDepartment], s.[Fund], r.[AccessionNumber],
                   CAST(SUM(r.[Expenses]) AS DECIMAL(19, 4)) AS [Weight]
            FROM Rule20x r
            JOIN Summary s ON s.[ExpenseId] = r.[ExpenseId]
            WHERE s.[ExpenseSfn] IN ('201', '202')
            GROUP BY s.[ExpenseSfn], s.[FinancialDepartment], s.[Fund], r.[AccessionNumber]
            -- Test the rounded weight: a positive total under 0.00005 rounds to
            -- 0 and would otherwise divide a group by zero.
            HAVING CAST(SUM(r.[Expenses]) AS DECIMAL(19, 4)) > 0
        ) w
    ),
    Rule20xProrate AS
    (
        SELECT s.[ExpenseId], CAST(N'20xProrate' AS NVARCHAR(10)) AS [Rule], s.[OrgR], s.[Project] AS [AeProject], w.[AccessionNumber],
               s.[ExpenseSfn], s.[Expenses] * w.[Weight] / w.[GroupWeight] AS [Expenses], s.[Fte] * w.[Weight] / w.[GroupWeight] AS [Fte], s.[FteSfn]
        FROM ProrateLeftover s
        JOIN ProrateWeights w
            ON w.[ExpenseSfn] = s.[ExpenseSfn] AND w.[FinancialDepartment] = s.[FinancialDepartment] AND w.[Fund] = s.[Fund]
    ),
    ProrateFundWeights AS
    (
        SELECT w.[ExpenseSfn], w.[Fund], w.[AccessionNumber], w.[Weight],
               CAST(SUM(w.[Weight]) OVER (PARTITION BY w.[ExpenseSfn], w.[Fund]) AS DECIMAL(19, 4)) AS [GroupWeight]
        FROM
        (
            SELECT s.[ExpenseSfn], s.[Fund], r.[AccessionNumber],
                   CAST(SUM(r.[Expenses]) AS DECIMAL(19, 4)) AS [Weight]
            FROM Rule20x r
            JOIN Summary s ON s.[ExpenseId] = r.[ExpenseId]
            WHERE s.[ExpenseSfn] IN ('201', '202')
            GROUP BY s.[ExpenseSfn], s.[Fund], r.[AccessionNumber]
            HAVING CAST(SUM(r.[Expenses]) AS DECIMAL(19, 4)) > 0
        ) w
    ),
    Rule20xProrateFund AS
    (
        SELECT s.[ExpenseId], CAST(N'20xProrate' AS NVARCHAR(10)) AS [Rule], s.[OrgR], s.[Project] AS [AeProject], w.[AccessionNumber],
               s.[ExpenseSfn], s.[Expenses] * w.[Weight] / w.[GroupWeight] AS [Expenses], s.[Fte] * w.[Weight] / w.[GroupWeight] AS [Fte], s.[FteSfn]
        FROM ProrateLeftover s
        JOIN ProrateFundWeights w
            ON w.[ExpenseSfn] = s.[ExpenseSfn] AND w.[Fund] = s.[Fund]
        WHERE NOT EXISTS
        (
            SELECT 1 FROM ProrateWeights d
            WHERE d.[ExpenseSfn] = s.[ExpenseSfn] AND d.[FinancialDepartment] = s.[FinancialDepartment] AND d.[Fund] = s.[Fund]
        )
    )
    SELECT [ExpenseId], [Rule], [OrgR], [AeProject], [AccessionNumber], [ExpenseSfn],
           CAST([Expenses] AS DECIMAL(19, 4)) AS [Expenses], CAST([Fte] AS DECIMAL(9, 6)) AS [Fte], [FteSfn]
    FROM
    (
        SELECT * FROM Rule204
        UNION ALL SELECT * FROM Rule20x
        UNION ALL SELECT * FROM Rule220
        UNION ALL SELECT * FROM RuleOverride
        UNION ALL SELECT * FROM Rule20xProrate
        UNION ALL SELECT * FROM Rule20xProrateFund
    ) candidates
);
