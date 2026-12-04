CREATE VIEW [data].[v_AssociationsAppOrgRFinancialDepartments]
AS
-- Rows for the Associations app's OrgR_x_FinancialDepartment table on
-- CAES-DONBOT: the reviewed financial department to OrgR mapping. Column
-- names match the donbot table. FiscalYear is not known here; the app adds
-- the cycle's year when it writes. Departments still waiting for an OrgR are
-- left out.
SELECT
    3110                    AS [Entity],
    ''                      AS [Org],
    ''                      AS [Org1],
    m.[OrgR],
    m.[FinancialDepartment] AS [AEFinancialdepartment]
FROM [data].[OrgRFinancialDepartments] m
WHERE m.[OrgR] IS NOT NULL;
