namespace Server.FinalReports;

/// <summary>
/// The dean's office OrgRs. Their expenses go to the Associations app like
/// any other, but whatever is left unassociated is prorated across projects
/// by the final report rather than required to be associated.
/// </summary>
public static class DeansOffice
{
    public static readonly IReadOnlyList<string> OrgRs = ["ADNO", "ACL1", "ACL2", "ACL3", "ACL4", "ACL5"];

    private static readonly HashSet<string> OrgRSet = new(OrgRs, StringComparer.OrdinalIgnoreCase);

    // donbot char columns come back padded.
    public static bool Includes(string? orgR) => orgR is not null && OrgRSet.Contains(orgR.Trim());
}
