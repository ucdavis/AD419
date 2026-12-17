CREATE VIEW [data].[v_AssociationsAppExpenses]
AS
-- Rows for the Associations app's AllAE_Expenses table on CAES-DONBOT, one
-- per ExpenseSummary group without account (v_AssociationsAppExpenseIds, which
-- also leaves out W106 travel). Column names match the donbot table.
--
-- Every lookup is a left join so an expense with no match is still written,
-- with a blank description. Last year's inner joins dropped such rows silently.
--
-- Flags:
--   auto-associated (any staged association)        isAssociated 1, isAssociable 0
--   on the AE project of a project under $100,
--   with no association                             isAssociated 0, isAssociable 0
--   everything else                                 isAssociated 0, isAssociable 1
SELECT
    e.[ExpenseId]                    AS [ExpenseID],
    e.[Source]                       AS [DataSource],
    e.[OrgR],
    e.[Entity],
    e.[Project],
    ISNULL(proj.[Description], '')   AS [Project_Description],
    e.[Activity],
    ISNULL(act.[Description], '')    AS [Activity_Description],
    COALESCE(pi.[Names], pgmPi.[Names], '') AS [PI_Name],
    e.[FinancialDepartment]          AS [Financial_Department],
    ISNULL(dept.[Description], '')   AS [Financial_Department_Description],
    e.[Fund],
    e.[EmployeeId]                   AS [EID],
    e.[EmployeeName]                 AS [Employee_Name],
    e.[JobCode]                      AS [TitleCd],
    ISNULL(t.[Name], '')             AS [Title_Code_Name],
    e.[ExpenseSfn]                   AS [Exp_SFN],
    ids.[AppExpenses]                AS [Expenses],
    e.[FteSfn]                       AS [FTE_SFN],
    ids.[AppFte]                     AS [FTE],
    CAST(ids.[IsAssociated] AS TINYINT) AS [isAssociated],
    CAST(CASE
        WHEN ids.[IsAssociated] = 1 THEN 0
        WHEN excluded.[AEProjectNumber] IS NOT NULL THEN 0
        ELSE 1
    END AS TINYINT) AS [isAssociable]
FROM [data].[ExpenseSummary] e
-- Only the row each group is named after.
JOIN [data].[v_AssociationsAppExpenseIds] ids
    ON ids.[ExpenseId] = e.[ExpenseId] AND ids.[AppExpenseId] = e.[ExpenseId]
LEFT JOIN [data].[ChartSegments] proj
    ON proj.[SegmentName] = 'Project' AND proj.[Code] = e.[Project]
LEFT JOIN [data].[ChartSegments] act
    ON act.[SegmentName] = 'Activity' AND act.[Code] = e.[Activity]
LEFT JOIN [data].[ChartSegments] dept
    ON dept.[SegmentName] = 'FinancialDepartment' AND dept.[Code] = e.[FinancialDepartment]
LEFT JOIN [data].[Titles] t
    ON t.[TitleCode] = e.[JobCode]
-- The PI comes from the cycle's project list first. Several NIFA projects can
-- share an AE project; take one PI list so the expense is not repeated.
LEFT JOIN (
    SELECT p.[AEProjectNumber], MIN(NULLIF(p.[PrincipalInvestigatorNames], '')) AS [Names]
    FROM [data].[Projects] p
    WHERE p.[AEProjectNumber] IS NOT NULL
    GROUP BY p.[AEProjectNumber]
) pi
    ON pi.[AEProjectNumber] = e.[Project]
-- An included expense can sit on an AE project that is not on the project
-- list, or is listed with no PI. PGM still knows the PI, so fall back to it by
-- AE project number. PGM can hold several rows for one project number. The
-- PI is piperson, the same field BuildProjects copies into the project list.
LEFT JOIN (
    SELECT pgm.[ProjectNumber], MIN(NULLIF(pgm.[PiPersons], '')) AS [Names]
    FROM [data].[PGMProjects] pgm
    WHERE pgm.[ProjectNumber] IS NOT NULL
    GROUP BY pgm.[ProjectNumber]
) pgmPi
    ON pgmPi.[ProjectNumber] = e.[Project]
LEFT JOIN (
    SELECT DISTINCT p.[AEProjectNumber]
    FROM [data].[Projects] p
    JOIN [data].[AutoAssociationExcludedProjects] x
        ON x.[AccessionNumber] = p.[AccessionNumber]
    WHERE p.[AEProjectNumber] IS NOT NULL
) excluded
    ON excluded.[AEProjectNumber] = e.[Project];
