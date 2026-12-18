using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Server.AssociationsApp;
using Server.Core.Data;
using Server.Core.Domain;
using Server.Models.AssociationsApp;
using Server.Models.Workflow;
using Server.Workflow;

namespace Server.Controllers;

// The write to the Associations app (AD419 Next) itself happens when the
// Auto-Associations stage is confirmed, and the pull back when Manual
// Associations is completed, both through WorkflowController. This controller
// reports on them and reruns the write.
public sealed class AssociationsAppController(
    IWorkflowService workflowService,
    IAssociationsAppWriter writer,
    IAssociationsAppPuller puller,
    AppDbContext appDb) : ApiControllerBase
{
    /// <summary>
    /// The copy pulled from the Associations app when Manual Associations was
    /// completed, or no content before this cycle's first pull.
    /// </summary>
    [HttpGet("pull")]
    public async Task<ActionResult<FinalPullDto>> Pull(CancellationToken cancellationToken)
    {
        var run = await workflowService.GetOrCreateCurrentRunAsync(User, cancellationToken);
        var pull = await puller.GetLatestPullAsync(run, cancellationToken);
        if (pull is null)
        {
            return NoContent();
        }

        var writeCompletedAt = await appDb.AssociationsAppWrites
            .AsNoTracking()
            .Where(write => write.Id == pull.AssociationsAppWriteId)
            .Select(write => write.CompletedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return Ok(FinalPullDto.From(pull, writeCompletedAt));
    }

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
    /// staging data, which discards every manual association made since, then
    /// reopens Auto-Associations so it can be reviewed, rebuilt and confirmed
    /// again. A failed write leaves the stages as they were.
    /// </summary>
    [HttpPost("reset")]
    public async Task<ActionResult<WorkflowSnapshotResponse>> Reset(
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

            // The write is committed, so the stages must follow it even if
            // the request is abandoned here.
            await workflowService.ResetFromStageAsync(WorkflowStageIds.AutoAssociations, User, CancellationToken.None);
            return Ok(await workflowService.GetSnapshotAsync(User, CancellationToken.None));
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
