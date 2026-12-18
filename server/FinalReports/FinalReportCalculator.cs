using Server.Models.FinalReports;

namespace Server.FinalReports;

/// <summary>
/// Builds the Final Reports tabs from the pulled associations, the dean's
/// office pool and the Field Station and CE Specialist uploads.
///
/// 1. Initial: each project's associated dollars by fund SFN and FTE by job
///    SFN.
/// 2. Credits: within each OrgR and SFN, a project whose amount is below 0
///    is set to 0, and the total of those credits is taken off the OrgR's
///    other projects in that SFN in proportion to their amounts. When the
///    credits are more than the expenses, every project in that OrgR and SFN
///    is set to 0 and the OrgR is listed.
/// 3. Proration: each SFN's dean's office pool spread over the projects that
///    have an amount under that SFN after credits, in proportion to that
///    amount.
/// 4. Final: initial after credits plus proration plus the uploads, which
///    are added as they are and are not part of the proration. Each value is
///    rounded (dollars whole, FTE to one decimal) and a value below 0 is
///    reported as 0 and listed, so totals are sums of what the report shows.
///    An upload row for an accession not on the cycle's project list (an
///    excluded project, or a typo) is left out and listed instead, since it
///    has no project number or 204 flag to report it under.
/// </summary>
public static class FinalReportCalculator
{
    public const string NoSfn = "(none)";

    private static readonly IReadOnlyDictionary<string, string> FteLabels = new Dictionary<string, string>
    {
        ["241"] = "Scientist",
        ["242"] = "Professional Support",
        ["243"] = "Technical Support",
        ["244"] = "Clerical, Labor and Other",
        ["245"] = "Postdoctoral Scholar",
        ["246"] = "Graduate Student",
        ["247"] = "Undergraduate Student",
    };

    private static readonly IReadOnlyDictionary<string, string> ExtraExpenseLabels = new Dictionary<string, string>
    {
        ["22F"] = "Field Station",
        ["SL"] = "Smith-Lever",
    };

    public static string Key(AmountKind kind, string sfn) => $"{kind}:{sfn}";

    public static decimal Round(AmountKind kind, decimal value) =>
        Math.Round(value, kind == AmountKind.Expenses ? 0 : 1, MidpointRounding.AwayFromZero);

    public static FinalReportDto Calculate(FinalReportInputs inputs, DateTimeOffset pulledAt)
    {
        var projects = new Dictionary<string, FinalReportProject>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in inputs.Projects)
        {
            projects.TryAdd(project.AccessionNumber.Trim(), project);
        }

        var initial = Sum(inputs.Associated);
        var (netted, netCredits) = NetCredits(inputs.Associated, inputs.SfnLabels);
        var credits = new Amounts();
        foreach (var ((accession, kind, sfn), value) in netted.All())
        {
            var change = value - initial.Get(accession, kind, sfn);
            if (change != 0)
            {
                credits.Add(accession, kind, sfn, change);
            }
        }

        var proration = new Amounts();
        var pools = new List<DeansOfficePoolDto>();

        var poolBySfn = inputs.DeansOfficePool
            .GroupBy(pool => (pool.Kind, Sfn: Sfn(pool.Sfn)))
            .Select(group => (group.Key.Kind, group.Key.Sfn, Amount: group.Sum(pool => pool.Amount)))
            .Where(pool => pool.Amount != 0)
            .OrderBy(pool => pool.Kind)
            .ThenBy(pool => pool.Sfn, StringComparer.Ordinal);
        foreach (var (kind, sfn, amount) in poolBySfn)
        {
            var shares = netted.Under(kind, sfn).Where(item => item.Amount != 0).ToList();
            var basis = shares.Sum(item => Math.Abs(item.Amount));
            var allocated = 0m;
            if (basis != 0)
            {
                foreach (var (accession, projectAmount) in shares)
                {
                    proration.Add(accession, kind, sfn, Math.Abs(projectAmount) * amount / basis);
                }

                allocated = amount;
            }

            pools.Add(new DeansOfficePoolDto(kind.ToString(), sfn, Label(inputs.SfnLabels, kind, sfn), amount, basis, allocated));
        }

        var unrounded = new Amounts();
        unrounded.AddAll(netted);
        unrounded.AddAll(proration);
        var notOnProjectList = new List<OffListUploadDto>();
        foreach (var (upload, rows) in new[] { ("Field Station", inputs.FieldStation), ("CE Specialists", inputs.CeSpecialists) })
        {
            unrounded.AddAll(Sum(rows.Where(row => projects.ContainsKey(row.AccessionNumber.Trim()))));
            var offList = Sum(rows.Where(row => !projects.ContainsKey(row.AccessionNumber.Trim())));
            foreach (var ((accession, kind, sfn), value) in offList.All())
            {
                notOnProjectList.Add(new OffListUploadDto(accession, upload, kind.ToString(), sfn, Round(kind, value)));
            }
        }

        var final = new Amounts();
        var clamped = new List<ClampedValueDto>();
        foreach (var ((accession, kind, sfn), value) in unrounded.All())
        {
            var rounded = Round(kind, value);
            if (rounded < 0)
            {
                clamped.Add(new ClampedValueDto(accession, Project(projects, accession)?.ProjectNumber, kind.ToString(), sfn, rounded));
                continue;
            }

            final.Add(accession, kind, sfn, rounded);
        }

        // Every project on the list is reported, with or without amounts.
        var finalAccessions = projects.Keys.Concat(final.Accessions());
        var columns = unrounded.All()
            .Select(item => (item.Key.Kind, item.Key.Sfn))
            .Distinct()
            .OrderBy(column => column.Kind)
            .ThenBy(column => column.Sfn, StringComparer.Ordinal)
            .Select(column => new FinalReportColumnDto(
                Key(column.Kind, column.Sfn),
                column.Kind.ToString(),
                column.Sfn,
                Label(inputs.SfnLabels, column.Kind, column.Sfn)))
            .ToList();

        return new FinalReportDto(
            pulledAt,
            columns,
            Rows(initial, initial.Accessions(), projects),
            Rows(credits, credits.Accessions(), projects),
            netCredits,
            pools,
            Rows(proration, proration.Accessions(), projects),
            Rows(final, finalAccessions, projects),
            clamped
                .OrderBy(item => item.ProjectNumber ?? item.AccessionNumber, StringComparer.Ordinal)
                .ThenBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Sfn, StringComparer.Ordinal)
                .ToList())
        {
            NotOnProjectList = notOnProjectList
                .OrderBy(item => item.AccessionNumber, StringComparer.Ordinal)
                .ThenBy(item => item.Upload, StringComparer.Ordinal)
                .ThenBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Sfn, StringComparer.Ordinal)
                .ToList(),
        };
    }

    // Nets credits within each OrgR and SFN. Projects below 0 go to 0 and
    // their total comes off the projects above 0 in proportion to their
    // amounts, so none of them goes below 0 either. If the credits are more
    // than the expenses, all go to 0 and the OrgR is listed.
    private static (Amounts Netted, List<NetCreditDto> NetCredits) NetCredits(
        IEnumerable<ProjectSfnAmount> associated,
        IReadOnlyDictionary<string, string> sfnLabels)
    {
        var netted = new Amounts();
        var netCredits = new List<NetCreditDto>();
        var groups = associated
            .GroupBy(row => (row.Kind, Sfn: Sfn(row.Sfn), OrgR: OrgR(row.OrgR)))
            .OrderBy(group => group.Key.Kind)
            .ThenBy(group => group.Key.Sfn, StringComparer.Ordinal)
            .ThenBy(group => group.Key.OrgR, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var (kind, sfn, orgR) = group.Key;
            var byProject = Sum(group).All().Select(item => (item.Key.Accession, Amount: item.Value)).ToList();
            var expenses = byProject.Where(item => item.Amount > 0).Sum(item => item.Amount);
            var net = byProject.Sum(item => item.Amount);
            if (net < 0)
            {
                netCredits.Add(new NetCreditDto(orgR, kind.ToString(), sfn, Label(sfnLabels, kind, sfn), net, byProject.Count));
            }

            foreach (var (accession, amount) in byProject)
            {
                var kept = net <= 0 || amount <= 0 ? 0m : amount * net / expenses;
                netted.Add(accession, kind, sfn, kept);
            }
        }

        return (netted, netCredits);
    }

    private static string OrgR(string? orgR) => orgR?.Trim().ToUpperInvariant() ?? string.Empty;

    private static List<FinalReportProjectDto> Rows(
        Amounts amounts,
        IEnumerable<string> accessions,
        IReadOnlyDictionary<string, FinalReportProject> projects)
    {
        return accessions
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(accession =>
            {
                var project = Project(projects, accession);
                var values = amounts.For(accession);
                return new FinalReportProjectDto(
                    project?.AccessionNumber.Trim() ?? accession,
                    project?.ProjectNumber,
                    project?.ProjectDirector,
                    project?.Is204 ?? false,
                    values.ToDictionary(item => Key(item.Kind, item.Sfn), item => item.Amount),
                    values.Where(item => item.Kind == AmountKind.Expenses).Sum(item => item.Amount),
                    values.Where(item => item.Kind == AmountKind.Fte).Sum(item => item.Amount));
            })
            .OrderBy(row => row.ProjectNumber ?? row.AccessionNumber, StringComparer.Ordinal)
            .ThenBy(row => row.AccessionNumber, StringComparer.Ordinal)
            .ToList();
    }

    private static FinalReportProject? Project(IReadOnlyDictionary<string, FinalReportProject> projects, string accession) =>
        projects.TryGetValue(accession, out var project) ? project : null;

    private static Amounts Sum(IEnumerable<ProjectSfnAmount> rows)
    {
        var amounts = new Amounts();
        foreach (var row in rows)
        {
            amounts.Add(row.AccessionNumber.Trim(), row.Kind, Sfn(row.Sfn), row.Amount);
        }

        return amounts;
    }

    private static string Sfn(string? sfn) => string.IsNullOrWhiteSpace(sfn) ? NoSfn : sfn.Trim();

    private static string Label(IReadOnlyDictionary<string, string> sfnLabels, AmountKind kind, string sfn)
    {
        if (kind == AmountKind.Fte)
        {
            return FteLabels.TryGetValue(sfn, out var fteLabel) ? fteLabel : string.Empty;
        }

        return sfnLabels.TryGetValue(sfn, out var label) ? label
            : ExtraExpenseLabels.TryGetValue(sfn, out var extra) ? extra
            : string.Empty;
    }

    // Amounts keyed by project, kind and SFN, with accessions compared
    // without case.
    private sealed class Amounts
    {
        private readonly Dictionary<(string Accession, AmountKind Kind, string Sfn), decimal> values = new(new KeyComparer());

        public void Add(string accession, AmountKind kind, string sfn, decimal amount)
        {
            var key = (accession, kind, sfn);
            values[key] = values.GetValueOrDefault(key) + amount;
        }

        public void AddAll(Amounts other)
        {
            foreach (var ((accession, kind, sfn), amount) in other.values)
            {
                Add(accession, kind, sfn, amount);
            }
        }

        public IEnumerable<KeyValuePair<(string Accession, AmountKind Kind, string Sfn), decimal>> All() => values;

        public decimal Get(string accession, AmountKind kind, string sfn) =>
            values.GetValueOrDefault((accession, kind, sfn));

        public IEnumerable<string> Accessions() => values.Keys.Select(key => key.Accession);

        public IEnumerable<(string Accession, decimal Amount)> Under(AmountKind kind, string sfn) =>
            values.Where(item => item.Key.Kind == kind && item.Key.Sfn == sfn)
                .Select(item => (item.Key.Accession, item.Value));

        public List<(AmountKind Kind, string Sfn, decimal Amount)> For(string accession) =>
            values.Where(item => string.Equals(item.Key.Accession, accession, StringComparison.OrdinalIgnoreCase))
                .Select(item => (item.Key.Kind, item.Key.Sfn, item.Value))
                .ToList();
    }

    private sealed class KeyComparer : IEqualityComparer<(string Accession, AmountKind Kind, string Sfn)>
    {
        public bool Equals((string Accession, AmountKind Kind, string Sfn) x, (string Accession, AmountKind Kind, string Sfn) y) =>
            string.Equals(x.Accession, y.Accession, StringComparison.OrdinalIgnoreCase)
            && x.Kind == y.Kind
            && string.Equals(x.Sfn, y.Sfn, StringComparison.Ordinal);

        public int GetHashCode((string Accession, AmountKind Kind, string Sfn) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Accession), obj.Kind, obj.Sfn);
    }
}
