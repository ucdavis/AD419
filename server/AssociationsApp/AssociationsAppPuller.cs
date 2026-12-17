using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Server.Core.Data;
using Server.Core.Domain;
using Server.Models;

namespace Server.AssociationsApp;

public sealed class AssociationsAppPuller(
    AppDbContext appDb,
    IAssociationsAppStore store,
    IFinalDataStore finalData,
    AssociationsAppWriteLock writeLock,
    ILogger<AssociationsAppPuller> logger) : IAssociationsAppPuller
{
    public async Task<FinalPull> PullAsync(WorkflowRun run, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        // A write running at the same time would change what is read.
        if (!writeLock.TryEnter())
        {
            throw new AssociationsAppWriteException("A write to or pull from the Associations app is already running.");
        }

        try
        {
            return await RunAsync(run, user, cancellationToken);
        }
        finally
        {
            writeLock.Exit();
        }
    }

    private async Task<FinalPull> RunAsync(WorkflowRun run, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var write = await appDb.AssociationsAppWrites
            .AsNoTracking()
            .Where(item => item.WorkflowRunId == run.Id && item.Succeeded)
            .OrderByDescending(item => item.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new AssociationsAppWriteException(
                "No write to the Associations app is on record for this cycle, so there is nothing to pull.");

        if (!FiscalYearCycle.TryParse(run.FiscalYear, out var cycle))
        {
            throw new AssociationsAppWriteException($"The fiscal year '{run.FiscalYear}' of the current cycle is not valid.");
        }

        var fiscalYear = cycle.CycleEnd.Year;
        var targetYear = await store.GetCurrentFiscalYearAsync(cancellationToken);
        if (targetYear != fiscalYear)
        {
            var found = targetYear?.ToString(CultureInfo.InvariantCulture) ?? "none";
            throw new AssociationsAppWriteException(
                $"The Associations app is set to fiscal year {found}, not {fiscalYear}. " +
                "Reset from Manual Associations to write this cycle's data again.");
        }

        logger.LogInformation("Pulling {FiscalYear} from the Associations app", fiscalYear);
        var data = await store.ReadFinalDataAsync(cancellationToken);
        if (data.Expenses.Rows.Count == 0)
        {
            throw new AssociationsAppWriteException("The Associations app has no expenses.");
        }

        FinalPullCalculator.CheckAgainstWrite(data.Expenses, write);
        var under100 = await finalData.ReadUnder100ProjectsAsync(cancellationToken);
        FinalPullCalculator.CheckLockedExpenses(data.Expenses, data.Associations, under100);
        var associations = FinalPullCalculator.BuildFinalAssociations(data.Expenses, data.Associations, under100);
        FinalPullCalculator.CheckComplete(data.Expenses, associations);

        var under100Rows = associations.Rows.Cast<DataRow>()
            .Where(row => (string)row["Source"] == FinalPullCalculator.SourceUnder100)
            .ToList();
        var pull = new FinalPull
        {
            PulledAt = DateTimeOffset.UtcNow,
            ByName = user.FindFirst("name")?.Value ?? user.Identity?.Name,
            ByEmail = user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value,
            FiscalYear = fiscalYear,
            AssociationsAppWriteId = write.Id,
            ExpenseRows = data.Expenses.Rows.Count,
            ExpenseTotal = Sum(data.Expenses.Rows.Cast<DataRow>(), "Expenses"),
            ExpenseFteTotal = Sum(data.Expenses.Rows.Cast<DataRow>(), "FTE"),
            AssociationRows = associations.Rows.Count,
            AssociationTotal = Sum(associations.Rows.Cast<DataRow>(), "Expenses"),
            AssociationFteTotal = Sum(associations.Rows.Cast<DataRow>(), "FTE"),
            Under100ProjectCount = under100Rows.Select(row => (string)row["Accession"]).Distinct().Count(),
            Under100AssociationRows = under100Rows.Count,
            Under100Total = Sum(under100Rows, "Expenses"),
        };

        // Saved whole or not at all, so the request is not left to cancel it
        // part way.
        await finalData.SaveAsync(data.Expenses, associations, pull, CancellationToken.None);
        logger.LogInformation(
            "Pulled {Expenses} expenses and {Associations} associations from the Associations app",
            pull.ExpenseRows,
            pull.AssociationRows);
        return pull;
    }

    // Float association amounts go through decimal, as the checks do.
    private static decimal Sum(IEnumerable<DataRow> rows, string column) =>
        rows.Sum(row => row[column] is DBNull ? 0m : Convert.ToDecimal(row[column], CultureInfo.InvariantCulture));
}
