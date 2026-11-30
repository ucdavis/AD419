using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Server.Authorization;
using Server.Core.Data;
using Server.Core.Domain;
using Server.Models;

namespace Server.AssociationsApp;

public sealed class AssociationsAppWriter(
    AppDbContext appDb,
    IAssociationsAppSource source,
    IAssociationsAppStore store,
    AssociationsAppWriteLock writeLock,
    ILogger<AssociationsAppWriter> logger) : IAssociationsAppWriter
{
    private const int MaxErrorLength = 2000;

    public async Task<AssociationsAppWrite> WriteAsync(
        WorkflowRun run,
        ClaimsPrincipal user,
        string kind,
        bool discardManualAssociations,
        CancellationToken cancellationToken)
    {
        if (!writeLock.TryEnter())
        {
            throw new AssociationsAppWriteException("A write to the Associations app is already running.");
        }

        try
        {
            // Until this run has written, the Associations app holds last
            // year's rows, and confirming the stage has nothing of this
            // cycle's to lose. A reset is different: it is only offered once
            // people may be working in the Associations app, so it always
            // counts, even when the run has no record of a write (the stage
            // was confirmed before this feature, or a record was lost).
            var discarded = 0;
            var isReset = kind == AssociationsAppWriteKind.Reset;
            if (isReset || await HasSuccessfulWriteAsync(run, cancellationToken))
            {
                discarded = await store.CountManualAssociationsAsync(cancellationToken);
                if (discarded > 0 && !discardManualAssociations)
                {
                    throw new ManualAssociationsConfirmationRequiredException(discarded);
                }
            }

            var write = new AssociationsAppWrite
            {
                WorkflowRunId = run.Id,
                Kind = kind,
                StartedAt = DateTimeOffset.UtcNow,
                ByEntraId = user.GetEntraId(),
                ByName = Truncate(user.FindFirst("name")?.Value ?? user.Identity?.Name, 200),
                ByEmail = Truncate(
                    user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value,
                    320),
                ManualAssociationsDiscarded = discarded,
            };

            try
            {
                await RunAsync(run, write, cancellationToken);
                write.Succeeded = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                write.Error = Truncate(ex.Message, MaxErrorLength);
                write.ManualAssociationsDiscarded = 0;
                await SaveAsync(write);
                throw;
            }

            await SaveAsync(write);
            return write;
        }
        finally
        {
            writeLock.Exit();
        }
    }

    public async Task<AssociationsAppStatus> GetStatusAsync(WorkflowRun run, CancellationToken cancellationToken)
    {
        var last = await appDb.AssociationsAppWrites
            .AsNoTracking()
            .Where(write => write.WorkflowRunId == run.Id && write.Succeeded)
            .OrderByDescending(write => write.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (last is null)
        {
            return new AssociationsAppStatus(0, null);
        }

        var count = await store.CountManualAssociationsAsync(cancellationToken);
        return new AssociationsAppStatus(count, last);
    }

    private async Task RunAsync(WorkflowRun run, AssociationsAppWrite write, CancellationToken cancellationToken)
    {
        if (!FiscalYearCycle.TryParse(run.FiscalYear, out var cycle))
        {
            throw new AssociationsAppWriteException($"The fiscal year '{run.FiscalYear}' of the current cycle is not valid.");
        }

        var fiscalYear = cycle.CycleEnd.Year;
        logger.LogInformation("Writing {FiscalYear} to the Associations app ({Kind})", fiscalYear, write.Kind);

        // Reading the column definitions is also the check that the target
        // database and its tables are there.
        var columns = await store.GetTargetColumnsAsync(cancellationToken);
        var rows = await source.ReadAsync(fiscalYear, cancellationToken);
        var fit = ValueFitter.Fit(rows, columns);
        await EnsureNoExcludedProjectsAsync(fit.Tables, cancellationToken);

        var expected = new SwapExpectations(
            fiscalYear,
            AssociationsAppTables.InsertOrder.ToDictionary(table => table, table => fit.Tables[table].Rows.Count),
            ExpenseTotal: Sum(fit.Tables[AssociationsAppTables.Expenses], "Expenses"),
            ExpenseFteTotal: Sum(fit.Tables[AssociationsAppTables.Expenses], "FTE"),
            AssociationTotal: Sum(fit.Tables[AssociationsAppTables.Associations], "Expenses"),
            AssociationFteTotal: Sum(fit.Tables[AssociationsAppTables.Associations], "FTE"));

        write.OrgRFinancialDepartmentRows = expected.RowCounts[AssociationsAppTables.OrgRFinancialDepartment];
        write.ProjectRows = expected.RowCounts[AssociationsAppTables.Project];
        write.ProjXOrgRRows = expected.RowCounts[AssociationsAppTables.ProjXOrgR];
        write.ExpenseRows = expected.RowCounts[AssociationsAppTables.Expenses];
        write.AssociationRows = expected.RowCounts[AssociationsAppTables.Associations];
        write.ExpenseTotal = expected.ExpenseTotal;
        write.ExpenseFteTotal = expected.ExpenseFteTotal;
        write.AssociationTotal = expected.AssociationTotal;
        write.AssociationFteTotal = expected.AssociationFteTotal;
        write.Truncations = fit.Truncations.Count == 0
            ? null
            : Truncate(JsonSerializer.Serialize(fit.Truncations), 2000);

        await store.LoadAsync(fit.Tables, cancellationToken);
        await store.SwapAsync(expected, cancellationToken);

        try
        {
            await store.DropLoadTablesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The swap is committed. Leftover load tables are replaced by the
            // next write, so this is not worth failing the stage over.
            logger.LogWarning(ex, "The Associations app write succeeded but its load tables could not be dropped");
        }
    }

    // Projects under $100 must not be associable by hand. The views already
    // leave them out; this is the check, made here because only this side
    // has the excluded list. The load and swap copy these rows unchanged.
    private async Task EnsureNoExcludedProjectsAsync(
        IReadOnlyDictionary<string, DataTable> tables,
        CancellationToken cancellationToken)
    {
        var excluded = (await source.ReadExcludedAccessionsAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (excluded.Count == 0)
        {
            return;
        }

        foreach (var table in new[] { AssociationsAppTables.Project, AssociationsAppTables.ProjXOrgR })
        {
            foreach (DataRow row in tables[table].Rows)
            {
                var accession = Convert.ToString(row["Accession"], CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                if (excluded.Contains(accession))
                {
                    throw new AssociationsAppWriteException(
                        $"Project {accession} is under $100 and excluded from associations, but is in the rows for {table}.");
                }
            }
        }
    }

    private static decimal Sum(DataTable table, string column)
    {
        if (!table.Columns.Contains(column))
        {
            return 0m;
        }

        var total = 0m;
        foreach (DataRow row in table.Rows)
        {
            if (row[column] is not DBNull)
            {
                total += Convert.ToDecimal(row[column], CultureInfo.InvariantCulture);
            }
        }

        return total;
    }

    private Task<bool> HasSuccessfulWriteAsync(WorkflowRun run, CancellationToken cancellationToken) =>
        appDb.AssociationsAppWrites.AnyAsync(
            write => write.WorkflowRunId == run.Id && write.Succeeded,
            cancellationToken);

    // Saved with no cancellation token: a record of what happened on donbot
    // must not be lost because the request was abandoned at the last moment.
    private async Task SaveAsync(AssociationsAppWrite write)
    {
        write.CompletedAt = DateTimeOffset.UtcNow;
        appDb.AssociationsAppWrites.Add(write);
        await appDb.SaveChangesAsync(CancellationToken.None);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
