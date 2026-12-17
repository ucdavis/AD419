using Server.AutoAssociations;
using Server.Models;

namespace Server.Tests.AutoAssociations;

internal sealed class FakeAutoAssociationBuilder : IAutoAssociationBuilder
{
    public List<FiscalYearCycle> Builds { get; } = [];
    public int Clears { get; private set; }
    public Exception? BuildFailure { get; set; }
    public bool BuildExists { get; set; } = true;

    // Runs while the build runs.
    public Action? OnBuild { get; set; }

    public Task BuildAsync(FiscalYearCycle cycle, CancellationToken cancellationToken)
    {
        if (BuildFailure is not null)
        {
            throw BuildFailure;
        }

        OnBuild?.Invoke();
        Builds.Add(cycle);
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        Clears++;
        return Task.CompletedTask;
    }

    public Task<bool> BuildExistsAsync(CancellationToken cancellationToken) => Task.FromResult(BuildExists);
}
