using System.Data;

namespace Server.AssociationsApp;

/// <summary>
/// The only code that talks to the Associations app database. A write is:
/// load the rows into Load_ tables (the live tables are untouched), then swap
/// them in with one transaction on that server, then drop the load tables.
/// </summary>
public interface IAssociationsAppStore
{
    /// <summary>
    /// The real column definitions of the target tables. Also the
    /// precondition check: throws <see cref="AssociationsAppWriteException"/>
    /// when the database or one of the tables is missing.
    /// </summary>
    Task<IReadOnlyList<TargetColumn>> GetTargetColumnsAsync(CancellationToken cancellationToken);

    /// <summary>Associations on expenses people can edit in the Associations app.</summary>
    Task<int> CountManualAssociationsAsync(CancellationToken cancellationToken);

    /// <param name="fittedRows">Rows already converted by <see cref="ValueFitter"/>, keyed by table name.</param>
    Task LoadAsync(IReadOnlyDictionary<string, DataTable> fittedRows, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the live rows with the loaded ones. Throws
    /// <see cref="AssociationsAppWriteException"/> and leaves the live tables
    /// as they were when a check fails.
    /// </summary>
    Task SwapAsync(SwapExpectations expected, CancellationToken cancellationToken);

    Task DropLoadTablesAsync(CancellationToken cancellationToken);
}
