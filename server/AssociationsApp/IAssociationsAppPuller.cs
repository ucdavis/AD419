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
    Task<FinalPull> PullAsync(WorkflowRun run, ClaimsPrincipal user, CancellationToken cancellationToken);
}
