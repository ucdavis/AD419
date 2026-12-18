using System.Data;
using System.Globalization;
using Server.FinalReports;

namespace Server.AssociationsApp;

/// <summary>
/// The checks on the data read back from the Associations app, and the
/// associations this app adds for expenses on projects under $100. Every
/// check throws <see cref="AssociationsAppWriteException"/> with a message
/// for the person completing Manual Associations.
///
/// Expenses here use donbot's column names (ExpenseID, OrgR, Project,
/// Expenses, FTE, isAssociated, isAssociable). A locked expense is one the
/// write sent with isAssociated 0 and isAssociable 0: it is on the AE project
/// of a project under $100, which is not in the Associations app.
/// </summary>
public static class FinalPullCalculator
{
    public const string SourceAssociationsApp = "AssociationsApp";
    public const string SourceUnder100 = "Under100";

    // Auto-association shares keep 4 decimals while the expense is rounded to
    // cents, and donbot stores associations as float.
    private const decimal Tolerance = 0.01m;

    // FTE shares are kept to 4 decimals, so a few shares can round away a
    // few ten-thousandths.
    private const decimal FteTolerance = 0.001m;
    private const int ListedIds = 10;

    /// <summary>
    /// The expenses must be the ones written: the Associations app changes
    /// nothing in AllAE_Expenses but isAssociated. The write's totals are the
    /// values as written, so they compare exactly.
    /// </summary>
    public static void CheckAgainstWrite(DataTable expenses, Server.Core.Domain.AssociationsAppWrite write)
    {
        var rows = expenses.Rows.Count;
        var total = 0m;
        var fte = 0m;
        foreach (DataRow row in expenses.Rows)
        {
            total += Decimal(row["Expenses"]);
            fte += Decimal(row["FTE"]);
        }

        if (rows == write.ExpenseRows && total == write.ExpenseTotal && fte == write.ExpenseFteTotal)
        {
            return;
        }

        throw new AssociationsAppWriteException(
            $"The Associations app expenses do not match the last write: expected {Count(write.ExpenseRows)} rows, " +
            $"{Dollars(write.ExpenseTotal)}, FTE {Fte(write.ExpenseFteTotal)}; found {Count(rows)} rows, {Dollars(total)}, " +
            $"FTE {Fte(fte)}. If they were changed there, reset from Manual Associations to write them again.");
    }

    /// <summary>
    /// A locked expense must have no association in the Associations app, and
    /// its AE project must belong to a project under $100 in this app's build.
    /// </summary>
    public static void CheckLockedExpenses(
        DataTable expenses,
        DataTable associations,
        IReadOnlyDictionary<string, IReadOnlyList<string>> under100ByAeProject)
    {
        var associated = AssociatedIds(associations);
        var projects = Under100Lookup(under100ByAeProject);
        var bad = expenses.Rows.Cast<DataRow>()
            .Where(IsLocked)
            .Where(row => associated.Contains(Id(row)) || !projects.ContainsKey(Text(row["Project"])))
            .Select(Id)
            .ToList();
        if (bad.Count == 0)
        {
            return;
        }

        throw new AssociationsAppWriteException(
            $"{Count(bad.Count)} expenses on projects under $100 do not match this app's build: they have an association " +
            "in the Associations app, or their AE project has no project under $100. " +
            $"ExpenseIDs: {Ids(bad)}. Reset from Manual Associations to write them again.");
    }

    /// <summary>
    /// The associations for the final report: every Associations app row, and
    /// for each locked expense one row per project under $100 on its AE
    /// project. A locked expense is split equally, in accession order; shares
    /// keep 4 decimals and the last takes the remainder, so they add up to the
    /// expense exactly.
    /// </summary>
    public static DataTable BuildFinalAssociations(
        DataTable expenses,
        DataTable associations,
        IReadOnlyDictionary<string, IReadOnlyList<string>> under100ByAeProject)
    {
        var result = new DataTable();
        result.Columns.Add("ExpenseID", typeof(int));
        result.Columns.Add("OrgR", typeof(string));
        result.Columns.Add("Accession", typeof(string));
        result.Columns.Add("Expenses", typeof(double));
        result.Columns.Add("FTE", typeof(double));
        result.Columns.Add("Source", typeof(string));

        foreach (DataRow row in associations.Rows)
        {
            result.Rows.Add(
                Id(row),
                Text(row["OrgR"]),
                Text(row["Accession"]),
                Convert.ToDouble(Decimal(row["Expenses"]), CultureInfo.InvariantCulture),
                Convert.ToDouble(Decimal(row["FTE"]), CultureInfo.InvariantCulture),
                SourceAssociationsApp);
        }

        var associated = AssociatedIds(associations);
        var projects = Under100Lookup(under100ByAeProject);
        foreach (var row in expenses.Rows.Cast<DataRow>().Where(IsLocked))
        {
            var id = Id(row);
            if (associated.Contains(id) || !projects.TryGetValue(Text(row["Project"]), out var accessions))
            {
                continue;
            }

            var amount = Decimal(row["Expenses"]);
            var fte = Decimal(row["FTE"]);
            for (var share = 1; share <= accessions.Count; share++)
            {
                result.Rows.Add(
                    id,
                    Text(row["OrgR"]),
                    accessions[share - 1],
                    (double)Share(amount, share, accessions.Count),
                    (double)Share(fte, share, accessions.Count),
                    SourceUnder100);
            }
        }

        return result;
    }

    /// <summary>
    /// After the under-$100 rows are added, every expense but the dean's
    /// office ones must be associated in full, and every association must
    /// belong to an expense.
    /// </summary>
    public static void CheckComplete(DataTable expenses, DataTable finalAssociations)
    {
        var sums = new Dictionary<int, decimal>();
        var fteSums = new Dictionary<int, decimal>();
        foreach (DataRow row in finalAssociations.Rows)
        {
            var id = Id(row);
            sums[id] = sums.GetValueOrDefault(id) + Decimal(row["Expenses"]);
            fteSums[id] = fteSums.GetValueOrDefault(id) + Decimal(row["FTE"]);
        }

        var expenseIds = expenses.Rows.Cast<DataRow>().Select(Id).ToHashSet();
        var orphans = sums.Keys.Where(id => !expenseIds.Contains(id)).Order().ToList();
        if (orphans.Count > 0)
        {
            throw new AssociationsAppWriteException(
                $"{Count(orphans.Count)} associations have no expense in the Associations app. ExpenseIDs: {Ids(orphans)}.");
        }

        // Dean's office expenses need not be associated: what is left of them
        // is prorated across projects by the final report.
        var mustAssociate = expenses.Rows.Cast<DataRow>()
            .Where(row => !DeansOffice.Includes(Text(row["OrgR"])))
            .ToList();

        // An expense written as $0.00 and 0.0000 FTE has nothing to
        // associate, so it may be left without an association.
        var unassociated = mustAssociate
            .Where(row => !sums.ContainsKey(Id(row)))
            .Where(row => Decimal(row["Expenses"]) != 0 || Decimal(row["FTE"]) != 0)
            .ToList();
        if (unassociated.Count > 0)
        {
            var byOrgR = unassociated
                .GroupBy(row => Text(row["OrgR"]))
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group =>
                    $"{(group.Key.Length == 0 ? "(none)" : group.Key)} {Count(group.Count())} " +
                    $"({Dollars(group.Sum(row => Decimal(row["Expenses"])))})");
            throw new AssociationsAppWriteException(
                $"{Count(unassociated.Count)} expenses that should be associated have no association. " +
                $"By OrgR: {string.Join(", ", byOrgR)}.");
        }

        var partial = mustAssociate
            .Where(row => Math.Abs(sums.GetValueOrDefault(Id(row)) - Decimal(row["Expenses"])) > Tolerance)
            .Select(Id)
            .ToList();
        if (partial.Count > 0)
        {
            throw new AssociationsAppWriteException(
                $"{Count(partial.Count)} expenses are not associated in full (their associations differ from the expense " +
                $"by more than $0.01). ExpenseIDs: {Ids(partial)}.");
        }

        var partialFte = mustAssociate
            .Where(row => Math.Abs(fteSums.GetValueOrDefault(Id(row)) - Decimal(row["FTE"])) > FteTolerance)
            .Select(Id)
            .ToList();
        if (partialFte.Count > 0)
        {
            throw new AssociationsAppWriteException(
                $"{Count(partialFte.Count)} expenses are not associated in full by FTE (their associations differ from the " +
                $"expense by more than 0.001 FTE). ExpenseIDs: {Ids(partialFte)}.");
        }
    }

    public static bool IsLocked(DataRow row) => Flag(row["isAssociated"]) == 0 && Flag(row["isAssociable"]) == 0;

    // Every share but the last is the amount divided equally, kept to 4
    // decimals; the last takes what is left.
    private static decimal Share(decimal amount, int share, int count)
    {
        var equal = Math.Round(amount / count, 4, MidpointRounding.AwayFromZero);
        return share < count ? equal : amount - equal * (count - 1);
    }

    private static Dictionary<string, IReadOnlyList<string>> Under100Lookup(
        IReadOnlyDictionary<string, IReadOnlyList<string>> under100ByAeProject)
    {
        var lookup = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        // AE project numbers that differ only in spacing are one project, as
        // SQL compares them, so their accessions are merged.
        foreach (var (project, accessions) in under100ByAeProject)
        {
            var key = project.Trim();
            lookup[key] = lookup.GetValueOrDefault(key, [])
                .Concat(accessions.Select(accession => accession.Trim()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToList();
        }

        return lookup;
    }

    private static HashSet<int> AssociatedIds(DataTable associations) =>
        associations.Rows.Cast<DataRow>().Select(Id).ToHashSet();

    private static int Id(DataRow row) => Convert.ToInt32(row["ExpenseID"], CultureInfo.InvariantCulture);

    private static int Flag(object value) =>
        value is DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static decimal Decimal(object value) =>
        value is DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    // donbot char columns come back padded.
    private static string Text(object value) =>
        value is DBNull ? string.Empty : Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();

    private static string Ids(IEnumerable<int> ids)
    {
        var list = ids.ToList();
        var shown = string.Join(", ", list.Take(ListedIds).Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return list.Count > ListedIds ? $"{shown} and {Count(list.Count - ListedIds)} more" : shown;
    }

    private static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Dollars(decimal value) => "$" + value.ToString("N2", CultureInfo.InvariantCulture);

    private static string Fte(decimal value) => value.ToString("N4", CultureInfo.InvariantCulture);
}
