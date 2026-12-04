namespace Server.AssociationsApp;

/// <summary>
/// The Associations app tables the write replaces, all in schema dbo. See
/// database/donbot/associations-app-tables.sql for their definitions.
/// </summary>
public static class AssociationsAppTables
{
    public const string OrgRFinancialDepartment = "OrgR_x_FinancialDepartment";
    public const string Project = "Project";
    public const string ProjXOrgR = "ProjXOrgR";
    public const string Expenses = "AllAE_Expenses";
    public const string Associations = "Associations";

    /// <summary>Single row table holding the year the Associations app works in. Updated, never loaded.</summary>
    public const string CurrentFiscalYear = "CurrentFiscalYear";

    public static readonly IReadOnlyList<string> InsertOrder =
    [
        OrgRFinancialDepartment,
        Project,
        ProjXOrgR,
        Expenses,
        Associations,
    ];

    public static string LoadName(string table) => $"Load_{table}";
}
