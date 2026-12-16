CREATE VIEW [data].[v_AssociationsAppAssociations]
AS
-- Rows for the Associations app's Associations table on CAES-DONBOT, one per
-- expense and project. Staged auto-associations are per account; they are
-- added up under the expense v_AssociationsAppExpenses sends. Column names
-- match the donbot table.
SELECT
    ids.[AppExpenseId]  AS [ExpenseID],
    s.[OrgR],
    s.[AccessionNumber] AS [Accession],
    SUM(s.[Expenses])   AS [Expenses],
    SUM(s.[Fte])        AS [FTE]
FROM [data].[StagedAssociations] s
JOIN [data].[v_AssociationsAppExpenseIds] ids
    ON ids.[ExpenseId] = s.[ExpenseId]
GROUP BY ids.[AppExpenseId], s.[OrgR], s.[AccessionNumber];
