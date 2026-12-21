using Microsoft.AspNetCore.Mvc;
using Server.AssociationsApp;
using Server.FinalReports;
using Server.Models.FinalReports;
using Server.Workflow;

namespace Server.Controllers;

// The Final Reports stage: the report built from the data pulled from the
// Associations app when Manual Associations was completed. It needs a pull
// against the cycle's latest write.
public sealed class FinalReportsController(
    IWorkflowService workflowService,
    IAssociationsAppPuller puller,
    IFinalReportService reports) : ApiControllerBase
{
    /// <summary>The report's tabs, or no content before this cycle's pull.</summary>
    [HttpGet]
    public async Task<ActionResult<FinalReportDto>> Get(CancellationToken cancellationToken)
    {
        var pull = await LatestPullAsync(cancellationToken);
        if (pull is null)
        {
            return NoContent();
        }

        return Ok(await reports.GetReportAsync(pull.PulledAt, cancellationToken));
    }

    private async Task<FinalPull?> LatestPullAsync(CancellationToken cancellationToken)
    {
        var run = await workflowService.GetOrCreateCurrentRunAsync(User, cancellationToken);
        return await puller.GetLatestPullAsync(run, cancellationToken);
    }
}
