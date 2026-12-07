namespace Server.AssociationsApp;

/// <summary>
/// What the live Associations app tables must hold after the swap, computed
/// from the rows that were loaded. The swap checks these before it commits.
/// </summary>
/// <param name="FiscalYear">Four digit fiscal year, such as 2026.</param>
/// <param name="RowCounts">Keyed by <see cref="AssociationsAppTables"/> names.</param>
public sealed record SwapExpectations(
    int FiscalYear,
    IReadOnlyDictionary<string, int> RowCounts,
    decimal ExpenseTotal,
    decimal ExpenseFteTotal,
    decimal AssociationTotal,
    decimal AssociationFteTotal);
