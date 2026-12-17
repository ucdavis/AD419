namespace Server.AssociationsApp;

/// <summary>
/// A pull of the finished data from the Associations app into
/// data.FinalExpenses and data.FinalAssociations, with what it held. Stored in
/// data.FinalPulls.
/// </summary>
public sealed class FinalPull
{
    public DateTimeOffset PulledAt { get; set; }

    public string? ByName { get; set; }

    public string? ByEmail { get; set; }

    public int FiscalYear { get; set; }

    /// <summary>The AssociationsAppWrites row the expenses were checked against.</summary>
    public int AssociationsAppWriteId { get; set; }

    public int ExpenseRows { get; set; }

    /// <summary>Every row of FinalAssociations, under-$100 ones included.</summary>
    public int AssociationRows { get; set; }

    public decimal ExpenseTotal { get; set; }

    public decimal ExpenseFteTotal { get; set; }

    public decimal AssociationTotal { get; set; }

    public decimal AssociationFteTotal { get; set; }

    public int Under100ProjectCount { get; set; }

    public int Under100AssociationRows { get; set; }

    public decimal Under100Total { get; set; }
}
