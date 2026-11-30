using Server.Core.Domain;

namespace Server.Models.Workflow;

public sealed record WorkflowSnapshotResponse(
    int WorkflowRunId,
    string FiscalYear,
    DateOnly CycleStart,
    DateOnly CycleEnd,
    string CurrentStageId,
    IReadOnlyList<WorkflowStageDto> Stages);

public sealed record WorkflowStageDto(
    string Id,
    int Number,
    string Title,
    string Description,
    bool IsRequired,
    string Status,
    bool CanAccess,
    DateTimeOffset? CompletedAt,
    string? CompletedByName,
    string? CompletedByEmail);

/// <param name="DiscardManualAssociations">
/// Only read when completing Auto-Associations: says the write to the
/// Associations app may discard manual associations made there.
/// </param>
public sealed record UpdateWorkflowStageRequest(string? Status, bool DiscardManualAssociations = false)
{
    public bool IsValidStatus() =>
        Status is WorkflowStageStatus.InProgress or WorkflowStageStatus.Complete;
}
