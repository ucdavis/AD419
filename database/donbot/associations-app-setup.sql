/*
Checks for the ad419 app's write to the Associations app database on CAES-DONBOT.

Run manually in SSMS on caes-roberto, as the login the app uses there (or one
with the same linked server mapping). The app never runs this file. It writes
through the [CAES-DONBOT] linked server on caes-roberto, loading rows into
Load_ tables and then swapping them into the live tables in one transaction
that runs entirely on donbot. These checks confirm the linked server allows
that before the first real write.

Each section runs on its own. Replace <db> with the NON-PRODUCTION target
database (for example ad419_rmtest) in sections 2 and 3. Nothing here changes
the live Associations app tables.

Prerequisites, set up once by a sysadmin:
  - RPC Out enabled on the [CAES-DONBOT] linked server:
      EXEC sp_serveroption 'CAES-DONBOT', 'rpc out', 'true';
  - The app's login mapped on that linked server to a donbot login that can
    read and write the target database and create and drop tables in it.
*/

------------------------------------------------------------------------------
-- 1) Trigger check. The table definitions are recorded in
--    associations-app-tables.sql. This lists anything the app's inserts and
--    deletes would fire, and the database compatibility level. Expected: no
--    trigger rows. Tell the developers if there are any.
------------------------------------------------------------------------------
EXEC ('
SELECT t.name AS TableName, tr.name AS TriggerName, tr.is_disabled
FROM ad419.sys.triggers tr
JOIN ad419.sys.tables t ON t.object_id = tr.parent_id
WHERE t.name IN (''Project'', ''ProjXOrgR'', ''AllAE_Expenses'', ''Associations'',
                 ''OrgR_x_FinancialDepartment'', ''CurrentFiscalYear'');

SELECT name, compatibility_level FROM sys.databases WHERE name = ''ad419'';
') AT [CAES-DONBOT];
GO

------------------------------------------------------------------------------
-- 2) Transaction probe. A transaction that starts and ends inside one batch
--    on donbot must run as a local transaction.
--    PASS: completes with no error.
--    FAIL: any error mentioning MSDTC or a distributed transaction. The app's
--    all-or-nothing swap cannot work as designed if this fails.
--    Do not run this inside BEGIN TRAN on caes-roberto.
------------------------------------------------------------------------------
EXEC ('
SET XACT_ABORT ON;
BEGIN TRAN;
CREATE TABLE [<db>].dbo.Load_Probe (Id int);
INSERT [<db>].dbo.Load_Probe VALUES (1);
COMMIT;
DROP TABLE [<db>].dbo.Load_Probe;
') AT [CAES-DONBOT];
GO

------------------------------------------------------------------------------
-- 3) Load probe. The app copies rows to donbot with a plain INSERT through
--    the linked server, outside any transaction.
--    PASS: completes with no MSDTC error. Report the elapsed time printed for
--    the INSERT. The real load is roughly the row count of data.ExpenseSummary
--    plus data.StagedAssociations, so scale the 5000 row time by that.
------------------------------------------------------------------------------
SELECT TOP (5000)
    ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS Id,
    CAST(NEWID() AS varchar(50)) AS Filler
INTO #probe
FROM sys.all_objects a CROSS JOIN sys.all_objects b;

EXEC ('CREATE TABLE [<db>].dbo.Load_Probe (Id int, Filler varchar(50));') AT [CAES-DONBOT];

SET STATISTICS TIME ON;
INSERT INTO [CAES-DONBOT].[<db>].dbo.Load_Probe (Id, Filler)
SELECT Id, Filler FROM #probe;
SET STATISTICS TIME OFF;

EXEC ('DROP TABLE [<db>].dbo.Load_Probe;') AT [CAES-DONBOT];
DROP TABLE #probe;
GO
