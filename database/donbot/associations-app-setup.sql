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
-- 3) Load probe. The app sends rows to donbot as INSERT ... VALUES statements
--    of up to 1000 rows each, run whole on donbot with EXEC (...) AT, outside
--    any transaction. (A four part name INSERT through the linked server
--    would go row by row, so the app does not use one.)
--    PASS: completes and prints an elapsed time. The real load is one such
--    statement per 1000 rows of data.ExpenseSummary plus
--    data.StagedAssociations, so scale the printed time by that. The whole
--    write has to finish well inside the 230 second App Service limit.
------------------------------------------------------------------------------
DECLARE @values nvarchar(max) = STUFF((
    SELECT TOP (1000)
        N',(' + CAST(ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS nvarchar(10))
        + N', N''' + CAST(NEWID() AS nvarchar(50)) + N''')'
    FROM sys.all_objects a CROSS JOIN sys.all_objects b
    FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N'');
DECLARE @insert nvarchar(max) =
    N'INSERT INTO [<db>].dbo.Load_Probe (Id, Filler) VALUES ' + @values + N';';

EXEC ('CREATE TABLE [<db>].dbo.Load_Probe (Id int, Filler varchar(50));') AT [CAES-DONBOT];

DECLARE @started datetime2 = SYSDATETIME();
EXEC (@insert) AT [CAES-DONBOT];
PRINT CONCAT('1000 rows loaded in ', DATEDIFF(MILLISECOND, @started, SYSDATETIME()), ' ms');

EXEC ('DROP TABLE [<db>].dbo.Load_Probe;') AT [CAES-DONBOT];
GO
