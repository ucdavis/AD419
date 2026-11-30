using Microsoft.AspNetCore.Mvc;
using Server.AssociationsApp;
using Server.AutoAssociations;
using Server.Models.AssociationsApp;
using Server.Models.Workflow;
using Server.Workflow;

namespace Server.Controllers;

public sealed class WorkflowController(IWorkflowService workflowService) : ApiControllerBase
{
    [HttpGet("documentation")]
    public ActionResult<IReadOnlyDictionary<string, StageDocumentationLink>> Documentation(
        [FromServices] StageDocumentationConfiguration documentation) => Ok(documentation.Stages);

    [HttpGet("snapshot")]
    public async Task<ActionResult<WorkflowSnapshotResponse>> Snapshot(
        CancellationToken cancellationToken)
    {
        var response = await workflowService.GetSnapshotAsync(User, cancellationToken);
        return Ok(response);
    }

    [HttpPut("stages/{stageId}")]
    public async Task<ActionResult<WorkflowSnapshotResponse>> SetStageStatus(
        [FromRoute] string stageId,
        UpdateWorkflowStageRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Status is null || !request.IsValidStatus())
        {
            return BadRequest("Status must be InProgress or Complete.");
        }

        WorkflowSnapshotResponse? response;
        try
        {
            response = await workflowService.SetStageStatusAsync(
                stageId,
                request.Status,
                User,
                cancellationToken,
                request.DiscardManualAssociations);
        }
        catch (AutoAssociationBuildException ex)
        {
            return Conflict(ex.Message);
        }
        catch (ManualAssociationsConfirmationRequiredException ex)
        {
            return Conflict(new ManualAssociationsConfirmationRequiredResponse(ex.Count));
        }
        catch (AssociationsAppWriteException ex)
        {
            return Conflict(ex.Message);
        }

        if (response is null)
        {
            return BadRequest("The workflow stage cannot be updated in its current state.");
        }

        return Ok(response);
    }
}
