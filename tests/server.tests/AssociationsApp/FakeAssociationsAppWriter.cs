using System.Security.Claims;
using Server.AssociationsApp;
using Server.Core.Domain;

namespace Server.Tests.AssociationsApp;

internal sealed class FakeAssociationsAppWriter : IAssociationsAppWriter
{
    public List<(string Kind, bool Discard)> Writes { get; } = [];
    public Exception? Failure { get; set; }
    public AssociationsAppStatus Status { get; set; } = new(0, null);

    public Task<AssociationsAppWrite> WriteAsync(
        WorkflowRun run,
        ClaimsPrincipal user,
        string kind,
        bool discardManualAssociations,
        CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Writes.Add((kind, discardManualAssociations));
        var write = new AssociationsAppWrite
        {
            WorkflowRunId = run.Id,
            Kind = kind,
            Succeeded = true,
            CompletedAt = DateTimeOffset.UtcNow,
            ExpenseRows = 2,
            AssociationRows = 1,
        };
        Status = new AssociationsAppStatus(0, write);
        return Task.FromResult(write);
    }

    public Exception? StatusFailure { get; set; }

    public Task<AssociationsAppStatus> GetStatusAsync(WorkflowRun run, CancellationToken cancellationToken)
    {
        if (StatusFailure is not null)
        {
            throw StatusFailure;
        }

        return Task.FromResult(Status);
    }
}
