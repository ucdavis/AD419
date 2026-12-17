using System.Data;
using Server.AssociationsApp;

namespace Server.Tests.AssociationsApp;

internal sealed class FakeAssociationsAppStore : IAssociationsAppStore
{
    public List<string> Calls { get; } = [];
    public int ManualAssociationCount { get; set; }

    /// <summary>The year the target is set to. Last year's until a write changes it.</summary>
    public int? CurrentFiscalYear { get; set; } = 2025;
    public CancellationToken? LoadToken { get; private set; }
    public CancellationToken? SwapToken { get; private set; }
    public CancellationToken? DropToken { get; private set; }
    public SwapExpectations? Expected { get; private set; }
    public IReadOnlyDictionary<string, DataTable>? Loaded { get; private set; }
    public Exception? ColumnsFailure { get; set; }
    public Exception? LoadFailure { get; set; }
    public Exception? SwapFailure { get; set; }
    public Exception? DropFailure { get; set; }

    /// <summary>When set, LoadAsync waits for it, so a test can hold a write open.</summary>
    public TaskCompletionSource? LoadGate { get; set; }

    /// <summary>Completes when LoadAsync has been entered.</summary>
    public TaskCompletionSource LoadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The donbot definitions of the columns the fake source's rows use.
    public List<TargetColumn> Columns { get; } =
    [
        new(AssociationsAppTables.OrgRFinancialDepartment, "Entity", "int", null, 10, 0, true, false),
        new(AssociationsAppTables.OrgRFinancialDepartment, "OrgR", "varchar", 4, 0, 0, true, false),
        new(AssociationsAppTables.OrgRFinancialDepartment, "FiscalYear", "float", null, 53, 0, true, false),
        new(AssociationsAppTables.OrgRFinancialDepartment, "AEFinancialdepartment", "varchar", 7, 0, 0, true, false),
        new(AssociationsAppTables.Project, "Accession", "varchar", 7, 0, 0, true, false),
        new(AssociationsAppTables.Project, "Title", "varchar", 512, 0, 0, true, false),
        new(AssociationsAppTables.ProjXOrgR, "Accession", "char", 7, 0, 0, false, false),
        new(AssociationsAppTables.ProjXOrgR, "OrgR", "char", 4, 0, 0, false, false),
        new(AssociationsAppTables.Expenses, "ExpenseID", "int", null, 10, 0, false, false),
        new(AssociationsAppTables.Expenses, "Entity", "int", null, 10, 0, false, false),
        new(AssociationsAppTables.Expenses, "Fund", "varchar", 5, 0, 0, true, false),
        new(AssociationsAppTables.Expenses, "Expenses", "decimal", null, 16, 2, true, false),
        new(AssociationsAppTables.Expenses, "FTE", "decimal", null, 16, 4, true, false),
        new(AssociationsAppTables.Associations, "ExpenseID", "int", null, 10, 0, false, false),
        new(AssociationsAppTables.Associations, "OrgR", "char", 4, 0, 0, false, false),
        new(AssociationsAppTables.Associations, "Accession", "varchar", 50, 0, 0, false, false),
        new(AssociationsAppTables.Associations, "Expenses", "float", null, 53, 0, true, false),
        new(AssociationsAppTables.Associations, "FTE", "float", null, 53, 0, true, false),
    ];

    public Task<IReadOnlyList<TargetColumn>> GetTargetColumnsAsync(CancellationToken cancellationToken)
    {
        Calls.Add("columns");
        if (ColumnsFailure is not null)
        {
            throw ColumnsFailure;
        }

        return Task.FromResult<IReadOnlyList<TargetColumn>>(Columns);
    }

    public Task<int?> GetCurrentFiscalYearAsync(CancellationToken cancellationToken) =>
        Task.FromResult(CurrentFiscalYear);

    public Task<int> CountManualAssociationsAsync(CancellationToken cancellationToken)
    {
        Calls.Add("count");
        return Task.FromResult(ManualAssociationCount);
    }

    public async Task LoadAsync(IReadOnlyDictionary<string, DataTable> fittedRows, CancellationToken cancellationToken)
    {
        Calls.Add("load");
        LoadToken = cancellationToken;
        LoadEntered.TrySetResult();
        if (LoadGate is not null)
        {
            await LoadGate.Task;
        }

        if (LoadFailure is not null)
        {
            throw LoadFailure;
        }

        Loaded = fittedRows;
    }

    public Task SwapAsync(SwapExpectations expected, CancellationToken cancellationToken)
    {
        Calls.Add("swap");
        SwapToken = cancellationToken;
        if (SwapFailure is not null)
        {
            throw SwapFailure;
        }

        Expected = expected;
        CurrentFiscalYear = expected.FiscalYear;
        return Task.CompletedTask;
    }

    public Task DropLoadTablesAsync(CancellationToken cancellationToken)
    {
        Calls.Add("drop");
        DropToken = cancellationToken;
        if (DropFailure is not null)
        {
            throw DropFailure;
        }

        return Task.CompletedTask;
    }

    public AssociationsAppFinalData FinalData { get; set; } = new(new DataTable(), new DataTable());
    public Exception? ReadFailure { get; set; }

    public Task<AssociationsAppFinalData> ReadFinalDataAsync(CancellationToken cancellationToken)
    {
        Calls.Add("read");
        if (ReadFailure is not null)
        {
            throw ReadFailure;
        }

        return Task.FromResult(FinalData);
    }
}
