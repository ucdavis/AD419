namespace Server.Models.FinalReports;

/// <summary>
/// One SFN column of the project tables. Key is the property name in each
/// project row's Values, "Expenses:201" or "Fte:241", since a fund SFN and a
/// job SFN could share a code.
/// </summary>
public sealed record FinalReportColumnDto(string Key, string Kind, string Sfn, string Label);

public sealed record FinalReportProjectDto(
    string AccessionNumber,
    string? ProjectNumber,
    string? ProjectDirector,
    bool Is204,
    IReadOnlyDictionary<string, decimal> Values,
    decimal TotalExpenses,
    decimal TotalFte);

/// <summary>
/// An OrgR whose credits under one SFN are more than its expenses. Every
/// project's amount from that OrgR under the SFN is reported as 0, and Net
/// (below 0) is left out of the report.
/// </summary>
public sealed record NetCreditDto(string OrgR, string Kind, string Sfn, string Label, decimal Net, int Projects);

/// <summary>
/// The dean's office amount under one SFN and how it was spread. Basis is
/// the sum over projects of their amount under the SFN after credits are
/// netted. When it is 0 nothing could take the pool and Allocated is 0.
/// </summary>
public sealed record DeansOfficePoolDto(string Kind, string Sfn, string Label, decimal Pool, decimal Basis, decimal Allocated);

/// <summary>A final value below 0 after rounding, reported as 0.</summary>
public sealed record ClampedValueDto(
    string AccessionNumber,
    string? ProjectNumber,
    string Kind,
    string Sfn,
    decimal Value);

/// <summary>
/// A final value the NIFA sheets have no column for on the project's sheet
/// (NRS_UCD, or REEport for 204 projects).
/// </summary>
public sealed record UnplacedValueDto(
    string AccessionNumber,
    string? ProjectNumber,
    bool Is204,
    string Kind,
    string Sfn,
    decimal Value);

/// <summary>
/// A Field Station or CE Specialist upload value for an accession that is
/// not on the cycle's project list. It is left out of the final report.
/// Value is rounded like a final value.
/// </summary>
public sealed record OffListUploadDto(
    string AccessionNumber,
    string Upload,
    string Kind,
    string Sfn,
    decimal Value);

/// <summary>
/// One column of a NIFA sheet. IsEmpty marks an n/a or blank sub-column,
/// which has no SFNs and is always empty.
/// </summary>
public sealed record FinalReportSheetColumnDto(string Header, string Code, bool IsFte, bool IsEmpty);

/// <summary>
/// One project on a NIFA sheet. Values line up with the sheet's columns and
/// are null for an empty column. ProjectDirector is null on REEport, which
/// has no PI column.
/// </summary>
public sealed record FinalReportSheetRowDto(
    string AccessionNumber,
    string? ProjectNumber,
    string? ProjectDirector,
    IReadOnlyList<decimal?> Values);

/// <summary>A NIFA sheet: NRS_UCD in the FY2025 layout, or REEport with one column per SFN.</summary>
public sealed record FinalReportSheetDto(
    bool HasPi,
    IReadOnlyList<FinalReportSheetColumnDto> Columns,
    IReadOnlyList<FinalReportSheetRowDto> Rows)
{
    public static readonly FinalReportSheetDto Empty = new(false, [], []);
}

public sealed record FinalReportDto(
    DateTimeOffset PulledAt,
    IReadOnlyList<FinalReportColumnDto> Columns,
    IReadOnlyList<FinalReportProjectDto> Initial,
    IReadOnlyList<FinalReportProjectDto> Credits,
    IReadOnlyList<NetCreditDto> NetCredits,
    IReadOnlyList<DeansOfficePoolDto> Pools,
    IReadOnlyList<FinalReportProjectDto> Proration,
    IReadOnlyList<FinalReportProjectDto> Final,
    IReadOnlyList<ClampedValueDto> Clamped)
{
    public IReadOnlyList<UnplacedValueDto> Unplaced { get; init; } = [];

    public IReadOnlyList<OffListUploadDto> NotOnProjectList { get; init; } = [];

    public FinalReportSheetDto Reeport { get; init; } = FinalReportSheetDto.Empty;

    public FinalReportSheetDto Nrs { get; init; } = FinalReportSheetDto.Empty;
}
