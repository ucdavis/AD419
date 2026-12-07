CREATE VIEW [data].[v_AssociationsAppAssociations]
AS
-- Rows for the Associations app's Associations table on CAES-DONBOT, one per
-- staged auto-association. Column names match the donbot table.
SELECT
    s.[ExpenseId]       AS [ExpenseID],
    s.[OrgR],
    s.[AccessionNumber] AS [Accession],
    s.[Expenses],
    s.[Fte]             AS [FTE]
FROM [data].[StagedAssociations] s;
