using System.Security.Claims;
using Server.AssociationsApp;
using Server.Core.Domain;

namespace Server.Tests.AssociationsApp;

internal sealed class FakeAssociationsAppPuller : IAssociationsAppPuller
{
    public List<int> Pulls { get; } = [];
    public Dictionary<int, FinalPull> LatestByRun { get; } = [];
    public Exception? Failure { get; set; }

    // Runs after the copy is saved, before the stage is.
    public Action? BeforeStageSave { get; set; }

    public async Task<FinalPull> PullAsync(
        WorkflowRun run,
        ClaimsPrincipal user,
        Func<Task> afterSave,
        CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Pulls.Add(run.Id);
        var pull = new FinalPull { PulledAt = DateTimeOffset.UtcNow, FiscalYear = 2026 };
        LatestByRun[run.Id] = pull;
        BeforeStageSave?.Invoke();
        await afterSave();
        return pull;
    }

    public Task<FinalPull?> GetLatestPullAsync(WorkflowRun run, CancellationToken cancellationToken) =>
        Task.FromResult(LatestByRun.GetValueOrDefault(run.Id));
}
