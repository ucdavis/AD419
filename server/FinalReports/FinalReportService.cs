using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Server.Core.Data;
using Server.Models.FinalReports;

namespace Server.FinalReports;

public interface IFinalReportService
{
    /// <summary>
    /// The Final Reports tabs from the data pulled from the
    /// Associations app and the Field Station and CE Specialist uploads.
    /// </summary>
    Task<FinalReportDto> GetReportAsync(DateTimeOffset pulledAt, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the final data tables (one pull, replaced whole) and the uploads,
/// and leaves the arithmetic to <see cref="FinalReportCalculator"/>.
/// </summary>
public sealed class FinalReportService(
    DataDbContext dataDbContext,
    IConfiguration configuration) : IFinalReportService
{
    public async Task<FinalReportDto> GetReportAsync(DateTimeOffset pulledAt, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        // Projects is at NIFA x AE grain, so collapse to one row per accession.
        // A 204 project is one whose effective SFN is 204: Projects.Sfn carries
        // Project Identification's SFN override, and the imported Is204 flag
        // does not, as in v_TransactionInclusion.
        var projects = (await connection.QueryAsync<ProjectRow>(Command(
            """
            SELECT
                [AccessionNumber],
                MIN([NifaProjectNumber]) AS [ProjectNumber],
                MAX([ProjectDirector]) AS [ProjectDirector],
                CAST(MAX(CASE WHEN [Sfn] = '204' THEN 1 ELSE 0 END) AS BIT) AS [Is204]
            FROM [data].[Projects]
            GROUP BY [AccessionNumber]
            """, cancellationToken)))
            .Select(row => new FinalReportProject(row.AccessionNumber, row.ProjectNumber, row.ProjectDirector, row.Is204))
            .ToList();

        // Each association's dollars fall under its expense's fund SFN and
        // its FTE under the expense's job SFN, kept apart by the expense's
        // OrgR, which credits are netted within. Associations are stored as
        // float, so the sums are cast back to fixed decimals.
        var associated = (await connection.QueryAsync<AssociatedRow>(Command(
            """
            SELECT
                a.[Accession] AS [AccessionNumber],
                e.[OrgR],
                e.[Exp_SFN] AS [ExpenseSfn],
                e.[FTE_SFN] AS [FteSfn],
                CAST(SUM(a.[Expenses]) AS DECIMAL(19, 4)) AS [Expenses],
                CAST(SUM(a.[FTE]) AS DECIMAL(19, 6)) AS [Fte]
            FROM [data].[FinalAssociations] a
            JOIN [data].[FinalExpenses] e ON e.[ExpenseID] = a.[ExpenseID]
            GROUP BY a.[Accession], e.[OrgR], e.[Exp_SFN], e.[FTE_SFN]
            """, cancellationToken)))
            .SelectMany(row => Both(row.AccessionNumber, row.ExpenseSfn, row.Expenses, row.FteSfn, row.Fte, row.OrgR))
            .ToList();

        // What is left of each dean's office expense after its associations,
        // if any. The pull does not require them to be associated.
        var pool = (await connection.QueryAsync<PoolRow>(Command(
            """
            WITH Associated AS
            (
                SELECT [ExpenseID], SUM([Expenses]) AS [Expenses], SUM([FTE]) AS [FTE]
                FROM [data].[FinalAssociations]
                GROUP BY [ExpenseID]
            )
            SELECT
                e.[Exp_SFN] AS [ExpenseSfn],
                e.[FTE_SFN] AS [FteSfn],
                CAST(SUM(ISNULL(e.[Expenses], 0) - ISNULL(x.[Expenses], 0)) AS DECIMAL(19, 4)) AS [Expenses],
                CAST(SUM(ISNULL(e.[FTE], 0) - ISNULL(x.[FTE], 0)) AS DECIMAL(19, 6)) AS [Fte]
            FROM [data].[FinalExpenses] e
            LEFT JOIN Associated x ON x.[ExpenseID] = e.[ExpenseID]
            WHERE RTRIM(e.[OrgR]) IN @orgRs
            GROUP BY e.[Exp_SFN], e.[FTE_SFN]
            """, cancellationToken, new { orgRs = DeansOffice.OrgRs })))
            .SelectMany(row => new[]
            {
                new SfnAmount(AmountKind.Expenses, row.ExpenseSfn ?? string.Empty, row.Expenses),
                new SfnAmount(AmountKind.Fte, row.FteSfn ?? string.Empty, row.Fte),
            })
            .Where(row => row.Amount != 0)
            .ToList();

        // Field Station charges report under 22F with no FTE.
        var fieldStation = (await connection.QueryAsync<FieldStationRow>(Command(
            """
            SELECT [ProjectAccessionNum] AS [AccessionNumber], [FieldStationCharge] AS [Amount]
            FROM [data].[ad419_FieldStationExpenses]
            """, cancellationToken)))
            .Select(row => new ProjectSfnAmount(row.AccessionNumber, AmountKind.Expenses, "22F", row.Amount))
            .ToList();

        // Last year's formulas: dollars are the annual pay rate times FTE
        // times the CE effort, and FTE is FTE times the CE effort.
        var ceSpecialists = (await connection.QueryAsync<CeSpecialistRow>(Command(
            """
            SELECT
                [ProjectAccessionNum] AS [AccessionNumber],
                [Exp SFN] AS [ExpenseSfn],
                [FTE SFN] AS [FteSfn],
                [FullAnnualPayRate],
                [FTE],
                [PercentCeEffort]
            FROM [data].[ad419_CESpecialists]
            """, cancellationToken)))
            .SelectMany(row => Both(
                row.AccessionNumber,
                row.ExpenseSfn,
                row.FullAnnualPayRate * row.Fte * row.PercentCeEffort,
                row.FteSfn,
                row.Fte * row.PercentCeEffort))
            .ToList();

        var labels = (await connection.QueryAsync<(string Sfn, string Label)>(Command(
            "SELECT [Sfn], [Label] FROM [data].[Sfns]", cancellationToken)))
            .ToDictionary(row => row.Sfn.Trim(), row => row.Label, StringComparer.Ordinal);

        var report = FinalReportCalculator.Calculate(
            new FinalReportInputs(projects, associated, pool, fieldStation, ceSpecialists, labels),
            pulledAt);
        return report with
        {
            Reeport = FinalReportSheets.Reeport(report),
            Nrs = FinalReportSheets.Nrs(report),
            Unplaced = FinalReportSheets.Unplaced(report)
                .Select(item =>
                {
                    var column = report.Columns.Single(candidate => candidate.Key == item.Key);
                    return new UnplacedValueDto(
                        item.Project.AccessionNumber,
                        item.Project.ProjectNumber,
                        item.Project.Is204,
                        column.Kind,
                        column.Sfn,
                        item.Value);
                })
                .ToList(),
        };
    }

    // A row's dollars and FTE as two amounts, dropping a zero.
    private static IEnumerable<ProjectSfnAmount> Both(
        string accession,
        string? expenseSfn,
        decimal expenses,
        string? fteSfn,
        decimal fte,
        string? orgR = null)
    {
        if (expenses != 0)
        {
            yield return new ProjectSfnAmount(accession, AmountKind.Expenses, expenseSfn ?? string.Empty, expenses, orgR);
        }

        if (fte != 0)
        {
            yield return new ProjectSfnAmount(accession, AmountKind.Fte, fteSfn ?? string.Empty, fte, orgR);
        }
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connectionString = DataDbConnection.Resolve(configuration, dataDbContext.Database.GetConnectionString());
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static CommandDefinition Command(string sql, CancellationToken cancellationToken, object? parameters = null) =>
        new(sql, parameters, commandTimeout: DataDbConnection.ImportCommandTimeoutSeconds, cancellationToken: cancellationToken);

    private sealed record ProjectRow(string AccessionNumber, string? ProjectNumber, string? ProjectDirector, bool Is204);

    private sealed record AssociatedRow(string AccessionNumber, string? OrgR, string? ExpenseSfn, string? FteSfn, decimal Expenses, decimal Fte);

    private sealed record PoolRow(string? ExpenseSfn, string? FteSfn, decimal Expenses, decimal Fte);

    private sealed record FieldStationRow(string AccessionNumber, decimal Amount);

    private sealed record CeSpecialistRow(
        string AccessionNumber,
        string ExpenseSfn,
        string FteSfn,
        decimal FullAnnualPayRate,
        decimal Fte,
        decimal PercentCeEffort);
}
