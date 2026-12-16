CREATE VIEW [data].[v_AssociationsAppExpenseIds]
AS
-- Maps each ExpenseSummary row to the expense it belongs to on CAES-DONBOT.
-- ExpenseSummary keeps one row per account, but the Associations app has no
-- account and does its work once per expense row, so rows that differ only by
-- account are sent as one. AppExpenseId is the lowest ExpenseId of the
-- group; AppExpenses and AppFte are the group's totals.
--
-- The PARTITION BY is the ExpenseSummary grain in BuildAutoAssociations
-- without account, plus two things that must not mix in one app row:
-- RuleExclusion, and whether the row has an association. The rules do not look
-- at account, so a group is normally all associated or all not. If one is
-- split, merging it would lock the unassociated part against editing.
--
-- Unassociated groups with no dollars and no FTE are left out, as last year's
-- summary did. An associated group always stays: its accounts could be on
-- different projects, whose shares must not disappear because they net to zero.
-- W106 travel rows are reported outside the report and are left out too.
SELECT g.[ExpenseId], g.[AppExpenseId], g.[AppExpenses], g.[AppFte], g.[IsAssociated]
FROM
(
    SELECT
        e.[ExpenseId],
        a.[IsAssociated],
        MIN(e.[ExpenseId]) OVER (PARTITION BY
            e.[Source], e.[OrgR], e.[Entity], e.[Project], e.[Activity], e.[Fund], e.[FinancialDepartment],
            e.[EmployeeId], e.[EmployeeName], e.[JobCode], e.[ExpenseSfn], e.[FteSfn],
            e.[RuleExclusion], a.[IsAssociated]) AS [AppExpenseId],
        SUM(e.[Expenses]) OVER (PARTITION BY
            e.[Source], e.[OrgR], e.[Entity], e.[Project], e.[Activity], e.[Fund], e.[FinancialDepartment],
            e.[EmployeeId], e.[EmployeeName], e.[JobCode], e.[ExpenseSfn], e.[FteSfn],
            e.[RuleExclusion], a.[IsAssociated]) AS [AppExpenses],
        SUM(e.[Fte]) OVER (PARTITION BY
            e.[Source], e.[OrgR], e.[Entity], e.[Project], e.[Activity], e.[Fund], e.[FinancialDepartment],
            e.[EmployeeId], e.[EmployeeName], e.[JobCode], e.[ExpenseSfn], e.[FteSfn],
            e.[RuleExclusion], a.[IsAssociated]) AS [AppFte]
    FROM [data].[ExpenseSummary] e
    CROSS APPLY
    (
        SELECT CASE WHEN EXISTS (SELECT 1 FROM [data].[StagedAssociations] s WHERE s.[ExpenseId] = e.[ExpenseId])
                    THEN 1 ELSE 0 END AS [IsAssociated]
    ) a
    WHERE e.[RuleExclusion] IS NULL OR e.[RuleExclusion] <> N'W106Travel'
) g
WHERE g.[IsAssociated] = 1 OR g.[AppExpenses] <> 0 OR g.[AppFte] <> 0;
