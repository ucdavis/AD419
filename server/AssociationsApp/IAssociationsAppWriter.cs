using System.Security.Claims;
using Server.Core.Domain;

namespace Server.AssociationsApp;

/// <param name="ManualAssociationCount">
/// Associations people have made in the Associations app since this cycle's
/// data was written. Zero until the run has a successful write, because
/// before that the Associations app still holds last year's rows.
/// </param>
public sealed record AssociationsAppStatus(int ManualAssociationCount, AssociationsAppWrite? LastSuccessfulWrite);

/// <summary>
/// A write would discard manual associations and the caller has not said
/// that is intended. Nothing was changed.
/// </summary>
public sealed class ManualAssociationsConfirmationRequiredException(int count)
    : Exception($"{count} manual associations would be discarded.")
{
    public int Count { get; } = count;
}

/// <summary>
/// Writes the cycle's projects, expenses and auto-associations to the
/// Associations app. Confirming the Auto-Associations stage and "Reset to
/// auto-associations" both go through here.
/// </summary>
public interface IAssociationsAppWriter
{
    /// <exception cref="AssociationsAppWriteException">The write failed; the live tables are unchanged.</exception>
    /// <exception cref="ManualAssociationsConfirmationRequiredException">
    /// Manual associations exist and <paramref name="discardManualAssociations"/> is false.
    /// </exception>
    Task<AssociationsAppWrite> WriteAsync(
        WorkflowRun run,
        ClaimsPrincipal user,
        string kind,
        bool discardManualAssociations,
        CancellationToken cancellationToken);

    Task<AssociationsAppStatus> GetStatusAsync(WorkflowRun run, CancellationToken cancellationToken);
}
