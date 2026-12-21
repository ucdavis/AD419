using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Server.AssociationsApp;
using Server.AutoAssociations;
using Server.Authorization;
using Server.Core.Data;
using Server.Core.Domain;
using Server.JobCodeClassifications;
using Server.Models;
using Server.Models.Workflow;
using Server.OrgRReview;

namespace Server.Workflow;

public sealed class WorkflowService(
    AppDbContext dbContext,
    DataDbContext dataDbContext,
    IOrgRReviewSeeder orgRReviewSeeder,
    IAutoAssociationBuilder autoAssociationBuilder,
    IJobCodeClassificationService jobCodeClassifications,
    IAssociationsAppWriter associationsAppWriter,
    IAssociationsAppPuller associationsAppPuller) : IWorkflowService
{
    public async Task<WorkflowRun> GetOrCreateCurrentRunAsync(
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var run = await GetCurrentRunAsync(cancellationToken);

        if (run is not null)
        {
            return run;
        }

        var cycle = FiscalYearCycle.Current();
        var now = DateTimeOffset.UtcNow;
        run = new WorkflowRun
        {
            FiscalYear = cycle.FiscalYear,
            CycleStart = cycle.CycleStart,
            CycleEnd = cycle.CycleEnd,
            CreatedAt = now,
            IsCurrent = true,
            UpdatedAt = now,
        };

        SetCreatedBy(run, user);
        SetUpdatedBy(run, user);
        dbContext.WorkflowRuns.Add(run);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return run;
        }
        catch (DbUpdateException ex) when (IsSqlServerUniquenessViolation(ex))
        {
            dbContext.Entry(run).State = EntityState.Detached;
            return await GetCurrentRunAsync(cancellationToken)
                ?? throw new InvalidOperationException("A current workflow run already exists but could not be loaded.", ex);
        }
    }

    public async Task<WorkflowSnapshotResponse> GetSnapshotAsync(
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var run = await GetOrCreateCurrentRunAsync(user, cancellationToken);
        EnsureStageStates(run, user, DateTimeOffset.UtcNow);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return CreateSnapshot(run);
        }
        catch (DbUpdateException ex) when (IsSqlServerUniquenessViolation(ex))
        {
            return await ReloadSnapshotAfterStageStateUniquenessViolationAsync(ex, cancellationToken);
        }
    }

    public async Task<WorkflowSnapshotResponse?> SetStageStatusAsync(
        string stageId,
        string status,
        ClaimsPrincipal user,
        CancellationToken cancellationToken,
        bool discardManualAssociations = false)
    {
        var definition = WorkflowStages.Find(stageId);
        if (definition is null || !definition.IsRequired || !IsValidTransitionStatus(status))
        {
            return null;
        }

        var run = await GetOrCreateCurrentRunAsync(user, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        EnsureStageStates(run, user, now);

        var states = StatesByStageId(run);
        var state = states[definition.Id];
        var previousComplete = PreviousStagesComplete(states, definition.Number);
        var canAccess = state.Status == WorkflowStageStatus.Complete || previousComplete;

        if (!canAccess)
        {
            return null;
        }

        if (status == WorkflowStageStatus.Complete)
        {
            if (!previousComplete)
            {
                return null;
            }

            if (!await CanCompleteStageAsync(definition.Id, run, cancellationToken))
            {
                return null;
            }

            if (definition.Id == WorkflowStageIds.AutoAssociations)
            {
                // Confirm and write are one action: the cycle's data goes to
                // the Associations app (AD419 Next) here. A failing write
                // throws before the stage state is saved, so the stage stays
                // unconfirmed and Manual Associations stays locked.
                await associationsAppWriter.WriteAsync(
                    run,
                    user,
                    AssociationsAppWriteKind.Confirm,
                    discardManualAssociations,
                    cancellationToken);
            }

            if (definition.Id == WorkflowStageIds.ManualAssociations)
            {
                // Manual associations are final once this stage is complete.
                // The finished data is copied here for the final report. A
                // failing pull throws before the stage state is saved, so the
                // stage stays open and Post-Association Review stays locked.
                // Once the copy is saved the stage is saved too, inside the
                // pull's lock so a Reset cannot slip in between, and whatever
                // happens to the request, so the two never disagree.
                await associationsAppPuller.PullAsync(
                    run,
                    user,
                    async () =>
                    {
                        // Another request may have reset the workflow while
                        // the pull ran (an OrgR or classification change, say).
                        // Saving these stage states would undo that reset.
                        var autoAssociationsStillComplete = await dbContext.WorkflowStageStates
                            .AsNoTracking()
                            .AnyAsync(
                                stage => stage.WorkflowRunId == run.Id
                                    && stage.StageId == WorkflowStageIds.AutoAssociations
                                    && stage.Status == WorkflowStageStatus.Complete,
                                CancellationToken.None);
                        if (!autoAssociationsStillComplete)
                        {
                            throw new AssociationsAppWriteException(
                                "Auto-Associations was reopened while the associations were being pulled, so Manual " +
                                "Associations was not completed. Complete the earlier stages again first.");
                        }

                        CompleteAndStartNext(states, state, definition, user, now);
                        Touch(run, user, now);
                        await dbContext.SaveChangesAsync(CancellationToken.None);
                    },
                    cancellationToken);
                return CreateSnapshot(run);
            }

            CompleteAndStartNext(states, state, definition, user, now);

            if (definition.Id == WorkflowStageIds.ExpenseReview)
            {
                // The OrgR Review stage opens with every included financial
                // department and NIFA department that still needs an OrgR.
                await orgRReviewSeeder.SeedReviewRowsAsync(cancellationToken);
            }

            if (definition.Id == WorkflowStageIds.OrgRReview)
            {
                // Auto-associations are built from the expense summary, which
                // needs every included row's OrgR, so the build runs here rather
                // than on Expense Review completion. A failing build throws
                // before the stage state is saved, so OrgR Review stays open.
                await autoAssociationBuilder.BuildAsync(
                    new FiscalYearCycle(run.FiscalYear, run.CycleStart, run.CycleEnd),
                    cancellationToken);
            }
        }
        else
        {
            StartStageIfNeeded(state, user, now);
            ClearCompleted(state);
            await ClearAutoAssociationsIfUpstreamAsync(definition, cancellationToken);
            ClearDownstream(states, definition.Number);
        }

        Touch(run, user, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        return CreateSnapshot(run);
    }

    public async Task ResetFromStageAsync(
        string stageId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var definition = WorkflowStages.Find(stageId)
            ?? throw new ArgumentException($"Unknown workflow stage '{stageId}'.", nameof(stageId));
        if (!definition.IsRequired)
        {
            throw new ArgumentException($"Workflow stage '{stageId}' is optional and cannot be reset.", nameof(stageId));
        }
        var run = await GetOrCreateCurrentRunAsync(user, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        EnsureStageStates(run, user, now);

        var states = StatesByStageId(run);
        var state = states[definition.Id];
        StartStageIfNeeded(state, user, now);
        ClearCompleted(state);
        await ClearAutoAssociationsIfUpstreamAsync(definition, cancellationToken);
        ClearDownstream(states, definition.Number);

        Touch(run, user, now);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private Task<WorkflowRun?> GetCurrentRunAsync(CancellationToken cancellationToken) =>
        dbContext.WorkflowRuns
            .Include(run => run.ChecklistItemStates)
            .Include(run => run.StageStates)
            .Where(run => run.IsCurrent)
            .OrderByDescending(run => run.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<WorkflowSnapshotResponse> ReloadSnapshotAfterStageStateUniquenessViolationAsync(
        DbUpdateException exception,
        CancellationToken cancellationToken)
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<WorkflowStageState>()
            .Where(entry => entry.State == EntityState.Added)
            .ToList())
        {
            entry.State = EntityState.Detached;
        }

        var run = await dbContext.WorkflowRuns
            .AsNoTracking()
            .Include(item => item.ChecklistItemStates)
            .Include(item => item.StageStates)
            .Where(item => item.IsCurrent)
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return run is not null
            ? CreateSnapshot(run)
            : throw new InvalidOperationException(
                "Workflow stage states were initialized concurrently but the current workflow run could not be loaded.",
                exception);
    }

    private static void EnsureStageStates(
        WorkflowRun run,
        ClaimsPrincipal user,
        DateTimeOffset now)
    {
        var states = run.StageStates
            .ToDictionary(state => state.StageId, StringComparer.OrdinalIgnoreCase);

        foreach (var definition in WorkflowStages.All)
        {
            if (states.ContainsKey(definition.Id))
            {
                continue;
            }

            var state = new WorkflowStageState
            {
                StageId = definition.Id,
                WorkflowRun = run,
                WorkflowRunId = run.Id,
            };
            run.StageStates.Add(state);
            states[definition.Id] = state;
        }

        var anyStarted = run.StageStates.Any(state => state.Status != WorkflowStageStatus.NotStarted);
        if (!anyStarted)
        {
            StartStage(states[WorkflowStageIds.ProjectIdentification], user, now);
        }
    }

    private static WorkflowSnapshotResponse CreateSnapshot(WorkflowRun run)
    {
        var states = StatesByStageId(run);
        var stages = WorkflowStages.All
            .Select(definition =>
            {
                var state = states[definition.Id];
                var canAccess = !definition.IsRequired
                    || state.Status == WorkflowStageStatus.Complete
                    || PreviousStagesComplete(states, definition.Number);

                return new WorkflowStageDto(
                    definition.Id,
                    definition.Number,
                    definition.Title,
                    definition.Description,
                    definition.IsRequired,
                    state.Status,
                    canAccess,
                    state.CompletedAt,
                    state.CompletedByName,
                    state.CompletedByEmail);
            })
            .ToList();

        var currentStageId = stages.FirstOrDefault(stage =>
                stage.IsRequired && stage.Status != WorkflowStageStatus.Complete)?.Id
            ?? WorkflowStageIds.FinalReports;

        return new WorkflowSnapshotResponse(
            run.Id,
            run.FiscalYear,
            run.CycleStart,
            run.CycleEnd,
            currentStageId,
            stages);
    }

    private static Dictionary<string, WorkflowStageState> StatesByStageId(WorkflowRun run) =>
        run.StageStates.ToDictionary(state => state.StageId, StringComparer.OrdinalIgnoreCase);

    private static bool PreviousStagesComplete(
        IReadOnlyDictionary<string, WorkflowStageState> states,
        int stageNumber) =>
        WorkflowStages.All
            .Where(stage => stage.IsRequired && stage.Number < stageNumber)
            .All(stage => states[stage.Id].Status == WorkflowStageStatus.Complete);

    private static bool IsValidTransitionStatus(string status) =>
        status is WorkflowStageStatus.InProgress or WorkflowStageStatus.Complete;

    private static void CompleteAndStartNext(
        IReadOnlyDictionary<string, WorkflowStageState> states,
        WorkflowStageState state,
        WorkflowStageDefinition definition,
        ClaimsPrincipal user,
        DateTimeOffset now)
    {
        CompleteStage(state, user, now);
        var next = WorkflowStages.All.FirstOrDefault(stage =>
            stage.IsRequired && stage.Number > definition.Number);
        if (next is not null && states[next.Id].Status == WorkflowStageStatus.NotStarted)
        {
            StartStage(states[next.Id], user, now);
        }
    }

    private async Task<bool> CanCompleteStageAsync(
        string stageId,
        WorkflowRun run,
        CancellationToken cancellationToken)
    {
        switch (stageId)
        {
            case WorkflowStageIds.DataClassification:
                // Blank codes that are not candidates cannot change the report.
                // The candidates view is read on its own; see
                // SegmentClassificationsController.Get.
                var blank = await dataDbContext.SegmentClassifications
                    .Where(segment => segment.IncludeInReport == null)
                    .Select(segment => new { segment.SegmentType, segment.Code })
                    .ToListAsync(cancellationToken);
                if (blank.Count > 0)
                {
                    var candidates = await dataDbContext.ClassificationCandidates
                        .Select(candidate => new { candidate.SegmentType, candidate.Code })
                        .ToListAsync(cancellationToken);
                    var candidateKeys = candidates.Select(candidate => ClassificationCandidate.Key(candidate.SegmentType, candidate.Code)).ToHashSet();
                    if (blank.Any(segment => candidateKeys.Contains(ClassificationCandidate.Key(segment.SegmentType, segment.Code))))
                    {
                        return false;
                    }
                }

                // Job codes whose payroll reports FTE or sits on State
                // Appropriations need a job SFN before the stage can complete.
                // The Job Code tab reads the same query, so the two agree.
                var hasBlockingJobCode = await jobCodeClassifications.HasBlockingAsync(
                    new FiscalYearCycle(run.FiscalYear, run.CycleStart, run.CycleEnd),
                    cancellationToken);
                return !hasBlockingJobCode;
            case WorkflowStageIds.PostAssociationReview:
            case WorkflowStageIds.FinalReports:
                // The final report is built from the pull, so there must be
                // one made against this cycle's data.
                return await associationsAppPuller.GetLatestPullAsync(run, cancellationToken) is not null;
            case WorkflowStageIds.OrgRReview:
                // Only departments classified as included in this cycle's
                // report count, matching the seed and the OrgR Review grid.
                var unmappedDepartment = await dataDbContext.OrgRFinancialDepartments
                    .Where(mapping => mapping.OrgR == null)
                    .Join(
                        dataDbContext.SegmentClassifications
                            .Where(segment => segment.SegmentType == SegmentType.FinancialDepartment
                                && segment.IncludeInReport == true),
                        mapping => mapping.FinancialDepartment,
                        segment => segment.Code,
                        (mapping, segment) => mapping)
                    .AnyAsync(cancellationToken);
                var unmappedNifa = await dataDbContext.OrgRNifaDepartments
                    .AnyAsync(mapping => mapping.OrgR == null, cancellationToken);
                return !unmappedDepartment && !unmappedNifa;
            case WorkflowStageIds.AutoAssociations:
                // The review tabs and the write to the Associations app read
                // the staging tables, which only exist after OrgR Review
                // completion ran the build.
                return await autoAssociationBuilder.BuildExistsAsync(cancellationToken);
            default:
                return true;
        }
    }

    private static void StartStageIfNeeded(
        WorkflowStageState state,
        ClaimsPrincipal user,
        DateTimeOffset startedAt)
    {
        if (state.Status != WorkflowStageStatus.InProgress)
        {
            StartStage(state, user, startedAt);
        }
    }

    private static void StartStage(
        WorkflowStageState state,
        ClaimsPrincipal user,
        DateTimeOffset startedAt)
    {
        state.Status = WorkflowStageStatus.InProgress;
        state.StartedAt = startedAt;
        state.StartedByEntraId = user.GetEntraId();
        state.StartedByName = Truncate(user.FindFirst("name")?.Value ?? user.Identity?.Name, 200);
        state.StartedByEmail = Truncate(
            user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value,
            320);
    }

    private static void CompleteStage(
        WorkflowStageState state,
        ClaimsPrincipal user,
        DateTimeOffset completedAt)
    {
        if (state.StartedAt is null)
        {
            StartStage(state, user, completedAt);
        }

        state.Status = WorkflowStageStatus.Complete;
        state.CompletedAt = completedAt;
        state.CompletedByEntraId = user.GetEntraId();
        state.CompletedByName = Truncate(user.FindFirst("name")?.Value ?? user.Identity?.Name, 200);
        state.CompletedByEmail = Truncate(
            user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value,
            320);
    }

    private static void ClearDownstream(
        IReadOnlyDictionary<string, WorkflowStageState> states,
        int stageNumber)
    {
        foreach (var definition in WorkflowStages.All.Where(stage =>
                     stage.IsRequired && stage.Number > stageNumber))
        {
            ClearStage(states[definition.Id]);
        }
    }

    private async Task ClearAutoAssociationsIfUpstreamAsync(
        WorkflowStageDefinition definition,
        CancellationToken cancellationToken)
    {
        // Reopening anything up to and including OrgR Review invalidates the
        // staging data; reopening Auto-Associations or later does not.
        var orgRReview = WorkflowStages.Find(WorkflowStageIds.OrgRReview)!;
        if (definition.Number <= orgRReview.Number)
        {
            await autoAssociationBuilder.ClearAsync(cancellationToken);
        }
    }

    private static void ClearStage(WorkflowStageState state)
    {
        state.Status = WorkflowStageStatus.NotStarted;
        state.StartedAt = null;
        state.StartedByEntraId = null;
        state.StartedByName = null;
        state.StartedByEmail = null;
        ClearCompleted(state);
    }

    private static void ClearCompleted(WorkflowStageState state)
    {
        state.CompletedAt = null;
        state.CompletedByEntraId = null;
        state.CompletedByName = null;
        state.CompletedByEmail = null;
    }

    private static void Touch(WorkflowRun run, ClaimsPrincipal user, DateTimeOffset updatedAt)
    {
        run.UpdatedAt = updatedAt;
        SetUpdatedBy(run, user);
    }

    private static void SetCreatedBy(WorkflowRun run, ClaimsPrincipal user)
    {
        run.CreatedByEntraId = user.GetEntraId();
        run.CreatedByName = Truncate(user.FindFirst("name")?.Value ?? user.Identity?.Name, 200);
        run.CreatedByEmail = Truncate(
            user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value,
            320);
    }

    private static void SetUpdatedBy(WorkflowRun run, ClaimsPrincipal user)
    {
        run.UpdatedByEntraId = user.GetEntraId();
        run.UpdatedByName = Truncate(user.FindFirst("name")?.Value ?? user.Identity?.Name, 200);
        run.UpdatedByEmail = Truncate(
            user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Email)?.Value,
            320);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }

    private static bool IsSqlServerUniquenessViolation(DbUpdateException exception) =>
        exception.GetBaseException() is SqlException sqlException
        && sqlException.Errors.Cast<SqlError>().Any(error => error.Number is 2601 or 2627);
}
