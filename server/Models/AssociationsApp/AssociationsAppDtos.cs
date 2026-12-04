using Server.Core.Domain;

namespace Server.Models.AssociationsApp;

public sealed record AssociationsAppWriteDto(
    string Kind,
    DateTimeOffset? CompletedAt,
    string? ByName,
    int ProjectRows,
    int ProjXOrgRRows,
    int ExpenseRows,
    int AssociationRows,
    decimal ExpenseTotal,
    decimal ExpenseFteTotal,
    decimal AssociationTotal,
    decimal AssociationFteTotal,
    int ManualAssociationsDiscarded)
{
    public static AssociationsAppWriteDto From(AssociationsAppWrite write) =>
        new(
            write.Kind,
            write.CompletedAt,
            write.ByName,
            write.ProjectRows,
            write.ProjXOrgRRows,
            write.ExpenseRows,
            write.AssociationRows,
            write.ExpenseTotal,
            write.ExpenseFteTotal,
            write.AssociationTotal,
            write.AssociationFteTotal,
            write.ManualAssociationsDiscarded);
}

/// <param name="ManualAssociationCount">Manual associations a rewrite would discard.</param>
/// <param name="LastWrite">The latest successful write of the current cycle, if any.</param>
public sealed record AssociationsAppStatusResponse(int ManualAssociationCount, AssociationsAppWriteDto? LastWrite);

public sealed record ResetAssociationsAppRequest(bool DiscardManualAssociations);

/// <summary>
/// Body of the 409 returned when a write would discard manual associations
/// and the request did not say that is intended.
/// </summary>
public sealed record ManualAssociationsConfirmationRequiredResponse(int ManualAssociationCount)
{
    public const string ConfirmationRequiredCode = "ManualAssociationsConfirmationRequired";

    public string Code { get; } = ConfirmationRequiredCode;
}
