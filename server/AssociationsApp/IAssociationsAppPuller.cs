using System.Security.Claims;
using Server.Core.Domain;

namespace Server.AssociationsApp;

/// <summary>
/// Copies the finished expenses and associations from the Associations app
/// into the data database for the final report, when Manual Associations is
/// completed.
/// </summary>
public interface IAssociationsAppPuller
{
    /// <exception cref="AssociationsAppWriteException">
    /// A check failed or the copy could not be made; the previous copy is unchanged.
    /// </exception>
    /// <param name="afterSave">
    /// Runs once the copy is saved, still holding the lock that keeps a write
    /// or Reset out, so the caller can record the stage as complete first.
    /// </param>
    Task<FinalPull> PullAsync(
        WorkflowRun run,
        ClaimsPrincipal user,
        Func<Task> afterSave,
        CancellationToken cancellationToken);

    /// <summary>The saved copy, if it was pulled against one of this run's writes.</summary>
    Task<FinalPull?> GetLatestPullAsync(WorkflowRun run, CancellationToken cancellationToken);
}
