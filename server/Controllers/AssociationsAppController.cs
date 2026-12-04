using Microsoft.AspNetCore.Mvc;
using Server.AssociationsApp;
using Server.Core.Domain;
using Server.Models.AssociationsApp;
using Server.Workflow;

namespace Server.Controllers;

// The write to the Associations app (AD419 Next) itself happens when the
// Auto-Associations stage is confirmed, through WorkflowController. This
// controller reports on it and reruns it.
public sealed class AssociationsAppController(
    IWorkflowService workflowService,
    IAssociationsAppWriter writer) : ApiControllerBase
{
    [HttpGet("status")]
    public async Task<ActionResult<AssociationsAppStatusResponse>> Status(CancellationToken cancellationToken)
    {
        var run = await workflowService.GetOrCreateCurrentRunAsync(User, cancellationToken);
        try
        {
            return Ok(await StatusResponseAsync(run, cancellationToken));
        }
        catch (AssociationsAppWriteException ex)
        {
            return Conflict(ex.Message);
        }
    }

    /// <summary>
    /// "Reset to auto-associations": reruns the write from the current
    /// staging data, which discards every manual association made since.
    /// Stage states do not change.
    /// </summary>
    [HttpPost("reset")]
    public async Task<ActionResult<AssociationsAppStatusResponse>> Reset(
        ResetAssociationsAppRequest request,
        CancellationToken cancellationToken)
    {
        var run = await workflowService.GetOrCreateCurrentRunAsync(User, cancellationToken);
        var autoAssociations = run.StageStates.SingleOrDefault(state => state.StageId == WorkflowStageIds.AutoAssociations);
        var manualAssociations = run.StageStates.SingleOrDefault(state => state.StageId == WorkflowStageIds.ManualAssociations);
        var canReset = autoAssociations?.Status == WorkflowStageStatus.Complete
            && manualAssociations?.Status == WorkflowStageStatus.InProgress;
        if (!canReset)
        {
            return Conflict("Reset is only available while Manual Associations is in progress.");
        }

        try
        {
            await writer.WriteAsync(
                run,
                User,
                AssociationsAppWriteKind.Reset,
                request.DiscardManualAssociations,
                cancellationToken);
            return Ok(await StatusResponseAsync(run, cancellationToken));
        }
        catch (ManualAssociationsConfirmationRequiredException ex)
        {
            return Conflict(new ManualAssociationsConfirmationRequiredResponse(ex.Count));
        }
        catch (AssociationsAppWriteException ex)
        {
            return Conflict(ex.Message);
        }
    }

    private async Task<AssociationsAppStatusResponse> StatusResponseAsync(
        WorkflowRun run,
        CancellationToken cancellationToken)
    {
        var status = await writer.GetStatusAsync(run, cancellationToken);
        var lastWrite = status.LastSuccessfulWrite is null
            ? null
            : AssociationsAppWriteDto.From(status.LastSuccessfulWrite);
        return new AssociationsAppStatusResponse(status.ManualAssociationCount, lastWrite);
    }
}
