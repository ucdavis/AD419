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
/// The dean's office amount under one SFN and how it was spread. Basis is
/// the sum over projects of the absolute value of their amount under the SFN.
/// When it is 0 nothing could take the pool and Allocated is 0.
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
/// A final value the workbook has no column for on the project's sheet
/// (NRS_UCD, or REEport for 204 projects).
/// </summary>
public sealed record UnplacedValueDto(
    string AccessionNumber,
    string? ProjectNumber,
    bool Is204,
    string Kind,
    string Sfn,
    decimal Value);

public sealed record FinalReportDto(
    DateTimeOffset PulledAt,
    IReadOnlyList<FinalReportColumnDto> Columns,
    IReadOnlyList<FinalReportProjectDto> Initial,
    IReadOnlyList<DeansOfficePoolDto> Pools,
    IReadOnlyList<FinalReportProjectDto> Proration,
    IReadOnlyList<FinalReportProjectDto> Final,
    IReadOnlyList<ClampedValueDto> Clamped)
{
    public IReadOnlyList<UnplacedValueDto> Unplaced { get; init; } = [];
}
