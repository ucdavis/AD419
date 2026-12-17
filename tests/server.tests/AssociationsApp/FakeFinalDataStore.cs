using System.Data;
using Server.AssociationsApp;

namespace Server.Tests.AssociationsApp;

internal sealed class FakeFinalDataStore : IFinalDataStore
{
    public Dictionary<string, IReadOnlyList<string>> Under100 { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<(DataTable Expenses, DataTable Associations, FinalPull Pull)> Saves { get; } = [];
    public FinalPull? Latest { get; set; }
    public Exception? SaveFailure { get; set; }
    public DateTimeOffset? BuiltAt { get; set; }

    public Task<DateTimeOffset?> ReadBuiltAtAsync(CancellationToken cancellationToken) => Task.FromResult(BuiltAt);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadUnder100ProjectsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(Under100);

    public Task SaveAsync(DataTable expenses, DataTable finalAssociations, FinalPull pull, CancellationToken cancellationToken)
    {
        if (SaveFailure is not null)
        {
            throw SaveFailure;
        }

        Saves.Add((expenses, finalAssociations, pull));
        Latest = pull;
        return Task.CompletedTask;
    }

    public Task<FinalPull?> GetLatestPullAsync(IReadOnlyCollection<int> writeIds, CancellationToken cancellationToken) =>
        Task.FromResult(Latest is not null && writeIds.Contains(Latest.AssociationsAppWriteId) ? Latest : null);
}
