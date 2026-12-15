CREATE VIEW [data].[v_TransactionOrgR]
AS
-- OrgR assignment per imported transaction. This is the single place the
-- assignment rules live; the expense summary and CAES-DONBOT write-back read
-- from here. Inclusion is not applied; consumers filter included rows.
--
-- UCPath: title code (JobCode) 1010 is Associate Deans and is always ADNO so
-- it feeds the admin proration at final report time. Everything else uses the
-- financial department mapping. AE has no title code and uses the mapping
-- only. Unmapped departments yield NULL, except on a 204 project:
--
-- A row on the AE project of a 204 project in the cycle project list falls
-- back to the project's OrgR when its financial department has none. 204
-- rows are included whatever their department (v_TransactionInclusion,
-- FinancialDeptExempt), so their department may never have been seeded for
-- OrgR Review. The project's OrgR is its NIFA department segment (characters
-- 6-8) through OrgRNifaDepartments, as in v_ProjXOrgR. An AE project on
-- several 204 projects with different OrgRs takes the lowest. A 204 project
-- is one whose effective SFN (Projects.Sfn) is 204, as in v_TransactionInclusion.
WITH Project204OrgR AS
(
    SELECT p.[AEProjectNumber], MIN(n.[OrgR]) AS [OrgR]
    FROM [data].[Projects] p
    JOIN [data].[OrgRNifaDepartments] n
        ON n.[NifaDepartment] = SUBSTRING(p.[NifaProjectNumber], 6, 3)
    WHERE p.[Sfn] = '204'
      AND p.[AEProjectNumber] IS NOT NULL
      AND n.[OrgR] IS NOT NULL
    GROUP BY p.[AEProjectNumber]
)
--
-- LaborTransactionId and AeTransactionId carry the native keys so consumers
-- can join on an indexed column; TransactionId is the text form.
SELECT
    N'UCPath' AS [Source],
    CAST(u.[LaborTransactionId] AS NVARCHAR(125)) AS [TransactionId],
    u.[LaborTransactionId] AS [LaborTransactionId], CAST(NULL AS BIGINT) AS [AeTransactionId],
    u.[FinancialDepartment],
    u.[JobCode],
    CASE WHEN u.[JobCode] = '1010' THEN N'ADNO' ELSE COALESCE(f.[OrgR], p.[OrgR]) END AS [OrgR]
FROM [data].[UcPathTransactions] u
LEFT JOIN [data].[OrgRFinancialDepartments] f
    ON f.[FinancialDepartment] = u.[FinancialDepartment]
LEFT JOIN Project204OrgR p
    ON p.[AEProjectNumber] = u.[Project]

UNION ALL

SELECT
    N'AE' AS [Source],
    CAST(a.[Id] AS NVARCHAR(125)) AS [TransactionId],
    CAST(NULL AS NVARCHAR(125)) AS [LaborTransactionId], a.[Id] AS [AeTransactionId],
    a.[FinancialDepartment],
    CAST(NULL AS NVARCHAR(4)) AS [JobCode],
    COALESCE(f.[OrgR], p.[OrgR]) AS [OrgR]
FROM [data].[AETransactions] a
LEFT JOIN [data].[OrgRFinancialDepartments] f
    ON f.[FinancialDepartment] = a.[FinancialDepartment]
LEFT JOIN Project204OrgR p
    ON p.[AEProjectNumber] = a.[Project];
