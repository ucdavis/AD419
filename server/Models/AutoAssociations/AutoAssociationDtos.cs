namespace Server.Models.AutoAssociations;

public sealed record AutoAssociationReportResponse<T>(string FiscalYear, DateOnly CycleStart, DateOnly CycleEnd, T Data);
public sealed record AutoAssociationBuildDto(int BuildId, DateOnly CycleStart, DateOnly CycleEnd, DateTimeOffset BuiltAt, int SummaryRows, int AssociationRows, int ExcludedProjects, int Misclassified204Rows);
public sealed record ExcludedProjectDto(string AccessionNumber, string NifaProjectNumber, string? Title, string? ProjectDirector, string? AeProjects, decimal Total);
public sealed record FteOverOneDto(string EmployeeId, string? EmployeeName, decimal Fte);
/// <summary>PI payroll the FTE line rule moved: TitleFteSfn is the line the title gives (242), FteSfn the line it reports on (241).</summary>
public sealed record PiFteAdjustmentDto(string EmployeeId, string? EmployeeName, string JobCode, string? TitleName, string TitleFteSfn, string FteSfn, decimal Expenses, decimal Fte, int RowCount);
public sealed record PreAssociationTotalDto(string OrgR, string? FinancialDepartment, string? FinancialDepartmentName, string? ExpenseSfn, string? SfnLabel, string? FteSfn, decimal Expenses, decimal Fte);
public sealed record AssociatedProjectDto(string AccessionNumber, string NifaProjectNumber, string? Title, string? ProjectDirector, string? AeProjects, decimal Expenses, decimal Fte);
/// <summary>ExpenseSfn is the fund SFN and FteSfn the job SFN. Account is null on rows from a build made before account joined the summary. Reason is one of: Misclassified204, ProjectExcluded, NoRuleMatched, NoEmployee, NoProject, NoFteLine, NoAeProject. ProratedProjectCount is null where no rule pro-rates the row (204, 205, 220); on a 201 or 202 row it is the number of projects rule 20xProrate split it across, 0 when nothing matched.</summary>
public sealed record UnassociatedExpenseDto(int ExpenseId, string Source, string? Project, string? Fund, string? Account, string? FinancialDepartment, string OrgR, string? EmployeeId, string? EmployeeName, string? ExpenseSfn, string? FteSfn, decimal Expenses, decimal Fte, string Reason, int? ProratedProjectCount);
public sealed record Rule204ReportDto(IReadOnlyList<AssociatedProjectDto> Projects, IReadOnlyList<UnassociatedExpenseDto> Unassociated, IReadOnlyList<UnassociatedExpenseDto> Misclassified);
/// <summary>Expenses and Fte are what rule 20x placed by PI; the Prorated amounts are rule 20xProrate shares on the PI's projects.</summary>
public sealed record Rule20xPiDto(string EmployeeId, string? EmployeeName, int ProjectCount, decimal Expenses, decimal ProratedExpenses, decimal TotalExpenses, decimal Fte, decimal ProratedFte, decimal TotalFte);
public sealed record Rule20xSfnDto(string Sfn, string? Label, decimal Expenses, decimal ProratedExpenses, decimal TotalExpenses, decimal Fte, decimal ProratedFte, decimal TotalFte, int ProjectCount, IReadOnlyList<Rule20xPiDto> Pis);
public sealed record Rule20xReportDto(IReadOnlyList<Rule20xSfnDto> Sfns, IReadOnlyList<UnassociatedExpenseDto> Unassociated);
/// <summary>One included cycle transaction behind the W106 travel rows. Date is the AE journal accounting date or the UCPath pay period end date. Description is the AE journal line description, or the earnings code description on UCPath.</summary>
public sealed record W106TravelTransactionDto(string Source, string TransactionId, DateOnly? Date, string? AccountingPeriod, string? Fund, string? FinancialDepartment, string? Account, string? AccountDescription, string? Activity, string? EmployeeName, string? Description, decimal Amount);
/// <summary>Total is what the build set aside (ExpenseSummary rows flagged W106Travel); it matches the sum of the transactions.</summary>
public sealed record W106TravelReportDto(decimal Total, IReadOnlyList<W106TravelTransactionDto> Transactions);
public sealed record Rule220ReportDto(IReadOnlyList<AssociatedProjectDto> Projects, IReadOnlyList<UnassociatedExpenseDto> Unassociated);
