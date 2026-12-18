namespace Server.FinalReports;

public enum AmountKind
{
    Expenses,
    Fte,
}

/// <summary>A project on the cycle's project list, one row per accession.</summary>
public sealed record FinalReportProject(
    string AccessionNumber,
    string? ProjectNumber,
    string? ProjectDirector,
    bool Is204);

/// <summary>
/// An amount on a project under one SFN: dollars under a fund SFN, or FTE
/// under a job SFN. OrgR is the expense's OrgR for an association, which
/// credits are netted within, and null for an upload.
/// </summary>
public sealed record ProjectSfnAmount(string AccessionNumber, AmountKind Kind, string Sfn, decimal Amount, string? OrgR = null);

/// <summary>Dean's office dollars or FTE under one SFN left for proration.</summary>
public sealed record SfnAmount(AmountKind Kind, string Sfn, decimal Amount);

public sealed record FinalReportInputs(
    IReadOnlyList<FinalReportProject> Projects,
    IReadOnlyList<ProjectSfnAmount> Associated,
    IReadOnlyList<SfnAmount> DeansOfficePool,
    IReadOnlyList<ProjectSfnAmount> FieldStation,
    IReadOnlyList<ProjectSfnAmount> CeSpecialists,
    IReadOnlyDictionary<string, string> SfnLabels);
