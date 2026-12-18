# CAES-DONBOT (Associations app)

The ad419 app writes the cycle's projects, expenses and auto-associations to
the Associations app (AD419 Next) database on CAES-DONBOT when the
Auto-Associations stage is confirmed, and again when "Reset to
auto-associations" is used on the Manual Associations stage. Reset also
reopens Auto-Associations, so the build can be reviewed or rebuilt and then
confirmed again.

The Associations app has no account, and it saves associations one expense row
at a time. Expenses that differ only by account are therefore sent as one row,
under the lowest `ExpenseId` of the group
(`database/data/Views/v_AssociationsAppExpenseIds.sql`). Anything that reads
associations back must use that view to match them to `data.ExpenseSummary`.

## Reading back

Completing Manual Associations reads `AllAE_Expenses`, `Associations` and
`CurrentFiscalYear` back. The pull refuses unless the year is this cycle's and
the expenses (count, dollars and FTE) still match the last successful write,
and unless every expense that should be associated is, in full, in dollars
and FTE. It then adds associations for the expenses on projects under $100,
which the write sends locked (isAssociated 0, isAssociable 0) with their
projects left out. Auto-associations cannot be rebuilt once Auto-Associations
is complete, so these are the same projects the write left out. It then replaces `data.FinalExpenses`, `data.FinalAssociations` and
`data.FinalPulls` in the data database for the final report. ExpenseIDs there are donbot's
group ids. The read needs no access beyond what the write already has.

Nothing in this folder is deployed. There is no pipeline to donbot.

## Files

- `associations-app-setup.sql`: checks to run by hand on caes-roberto before
  the first real write (trigger check, transaction probe, load timing probe).
- `associations-app-tables.sql`: the definitions of the donbot tables the app
  touches, supplied by Rob on 2026-11-24. Tests and local development create
  stand-in tables from it. Update it here if donbot changes.
- `publish-local.sh`: creates the local stand-in database.

## One-time setup on the servers

- RPC Out enabled on the `[CAES-DONBOT]` linked server on caes-roberto.
- The app's login on caes-roberto mapped on that linked server to a donbot
  login that can read and write the target database and create and drop
  tables in it. The app creates `Load_<table>` tables there during a write and
  drops them afterwards.
- A non-production target database on donbot for the test environment, with
  the same tables.
- A manual backup of the tables before the first production write of a cycle.
  The app does not back anything up, and the write replaces last year's data.

## Configuration

`AssociationsApp:Database` is required and has no default, so an environment
cannot write to the real `ad419` database by accident. Only production is set
to `ad419`. `AssociationsApp:LinkedServer` is `CAES-DONBOT` in deployed
environments; leave it empty when the database is on the server the
connection string points at (local development and tests).
