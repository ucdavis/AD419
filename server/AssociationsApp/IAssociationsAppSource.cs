using System.Data;

namespace Server.AssociationsApp;

/// <summary>
/// Reads the rows to write to the Associations app from the local staging
/// data.
/// </summary>
public interface IAssociationsAppSource
{
    /// <summary>
    /// One table per <see cref="AssociationsAppTables.InsertOrder"/> entry,
    /// keyed by that name. Each has one column per donbot column the app
    /// writes, named as on donbot, with the row's key as its first column.
    /// </summary>
    Task<IReadOnlyDictionary<string, DataTable>> ReadAsync(int fiscalYear, CancellationToken cancellationToken);

    /// <summary>Accessions of the projects under $100, which must not reach the Associations app.</summary>
    Task<IReadOnlyList<string>> ReadExcludedAccessionsAsync(CancellationToken cancellationToken);
}
