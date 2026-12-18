using Microsoft.AspNetCore.Mvc;
using Server.AssociationsApp;
using Server.FinalReports;
using Server.Models.FinalReports;
using Server.Workflow;

namespace Server.Controllers;

// The Final Reports stage: the report built from the data pulled from the
// Associations app when Manual Associations was completed, and the workbook
// for NIFA. Both need a pull against the cycle's latest write.
public sealed class FinalReportsController(
    IWorkflowService workflowService,
    IAssociationsAppPuller puller,
    IFinalReportService reports) : ApiControllerBase
{
    /// <summary>The three tabs, or no content before this cycle's pull.</summary>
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

    /// <summary>The workbook, Internal (with PI) or for ANR (without).</summary>
    [HttpGet("workbook")]
    public async Task<IActionResult> Workbook([FromQuery] string? audience, CancellationToken cancellationToken)
    {
        FinalReportAudience parsed;
        if (string.IsNullOrEmpty(audience))
        {
            parsed = FinalReportAudience.Internal;
        }
        else if (!Enum.TryParse(audience, ignoreCase: true, out parsed) || !Enum.IsDefined(parsed))
        {
            return BadRequest("Audience must be Internal or Anr.");
        }

        var pull = await LatestPullAsync(cancellationToken);
        if (pull is null)
        {
            return Conflict("Nothing has been pulled from the Associations app for this cycle yet.");
        }

        var report = await reports.GetReportAsync(pull.PulledAt, cancellationToken);
        return File(
            FinalReportWorkbook.Build(report, parsed),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            FinalReportWorkbook.FileName(parsed, pull.FiscalYear));
    }

    private async Task<FinalPull?> LatestPullAsync(CancellationToken cancellationToken)
    {
        var run = await workflowService.GetOrCreateCurrentRunAsync(User, cancellationToken);
        return await puller.GetLatestPullAsync(run, cancellationToken);
    }
}
