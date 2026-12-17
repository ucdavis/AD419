using System.Security.Claims;
using Server.AssociationsApp;
using Server.Core.Domain;

namespace Server.Tests.AssociationsApp;

internal sealed class FakeAssociationsAppPuller : IAssociationsAppPuller
{
    public List<int> Pulls { get; } = [];
    public Exception? Failure { get; set; }

    public Task<FinalPull> PullAsync(WorkflowRun run, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Pulls.Add(run.Id);
        return Task.FromResult(new FinalPull { PulledAt = DateTimeOffset.UtcNow, FiscalYear = 2026 });
    }
}
