CREATE VIEW [data].[v_AssociationsAppProjXOrgR]
AS
-- Rows for the Associations app's ProjXOrgR table on CAES-DONBOT: each OrgR
-- screen a project appears on, for the same projects v_AssociationsAppProjects
-- writes. v_ProjXOrgR can return a pair twice (default and appointment), so
-- the pairs are made distinct here.
SELECT DISTINCT
    x.[AccessionNumber] AS [Accession],
    x.[OrgR]
FROM [data].[v_ProjXOrgR] x
WHERE NOT EXISTS (
    SELECT 1
    FROM [data].[AutoAssociationExcludedProjects] e
    WHERE e.[AccessionNumber] = x.[AccessionNumber]);
