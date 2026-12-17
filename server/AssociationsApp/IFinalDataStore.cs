using System.Data;

namespace Server.AssociationsApp;

/// <summary>
/// The data database side of the pull: the under-$100 projects of this
/// cycle's build, and the final copy of the Associations app data.
/// </summary>
public interface IFinalDataStore
{
    /// <summary>
    /// AE project number to the accessions of the projects under $100 on it
    /// (data.AutoAssociationExcludedProjects joined to data.Projects).
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadUnder100ProjectsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Replaces FinalExpenses, FinalAssociations and FinalPulls in one
    /// transaction. On any failure the previous copy stays.
    /// </summary>
    /// <param name="expenses">Rows with donbot's AllAE_Expenses column names.</param>
    /// <param name="finalAssociations">Rows from <see cref="FinalPullCalculator.BuildFinalAssociations"/>.</param>
    /// <exception cref="AssociationsAppWriteException">The copy could not be saved.</exception>
    Task SaveAsync(DataTable expenses, DataTable finalAssociations, FinalPull pull, CancellationToken cancellationToken);

    /// <summary>When the latest auto-association build ran, or null with no build.</summary>
    Task<DateTimeOffset?> ReadBuiltAtAsync(CancellationToken cancellationToken);

    /// <summary>The saved pull, if it was checked against one of these writes.</summary>
    Task<FinalPull?> GetLatestPullAsync(IReadOnlyCollection<int> writeIds, CancellationToken cancellationToken);
}
