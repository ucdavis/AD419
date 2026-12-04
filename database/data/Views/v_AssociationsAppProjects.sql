CREATE VIEW [data].[v_AssociationsAppProjects]
AS
-- Rows for the Associations app's Project table on CAES-DONBOT, one per
-- accession. Column names match the donbot table. Projects under $100
-- (AutoAssociationExcludedProjects) are left out so nothing can be associated
-- to them by hand; the final report adds them back.
--
-- [data].[Projects] is at NIFA x AE grain, so a project can have several rows
-- sharing an accession. The NIFA side columns are the same on each of them;
-- GROUP BY with MIN collapses them without the duplicate rows a SELECT
-- DISTINCT over a differing column would give.
SELECT
    p.[AccessionNumber]                              AS [Accession],
    MIN(p.[NifaProjectNumber])                       AS [Project],
    CAST(0 AS BIT)                                   AS [IsInterdepartmental],
    CAST(1 AS BIT)                                   AS [isValid],
    MIN(p.[ProjectStartDate])                        AS [BeginDate],
    MIN(p.[ProjectEndDate])                          AS [TermDate],
    'A'                                              AS [StatusCd],
    MIN(p.[Title])                                   AS [Title],
    MIN(p.[ProjectDirector])                         AS [inv1],
    ''                                               AS [inv2],
    ''                                               AS [Inv3],
    CAST(MAX(CAST(p.[Is204] AS INT)) AS BIT)         AS [Is204],
    DENSE_RANK() OVER (ORDER BY p.[AccessionNumber]) AS [idProject]
FROM [data].[Projects] p
WHERE NOT EXISTS (
    SELECT 1
    FROM [data].[AutoAssociationExcludedProjects] x
    WHERE x.[AccessionNumber] = p.[AccessionNumber])
GROUP BY p.[AccessionNumber];
