using System.Data;

namespace Server.AssociationsApp;

/// <summary>
/// The Associations app's expenses and associations as they are once manual
/// associations are finished. Column names are donbot's: Expenses has every
/// AllAE_Expenses column, Associations has ExpenseID, OrgR, Accession,
/// Expenses and FTE.
/// </summary>
public sealed record AssociationsAppFinalData(DataTable Expenses, DataTable Associations);
