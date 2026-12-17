using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Server.Controllers;
using Server.Core.Data;
using Server.Core.Domain;
using Server.Core.Import;
using Server.Models.ImportRuns;
using System.Security.Claims;
using Server.Tests.AutoAssociations;
using Server.Tests.OrgRReview;
using Server.Workflow;
using Server.Tests.JobCodeClassifications;

namespace Server.Tests.Import;

public class ImportRunsControllerTests
{
    private sealed class FakeStageProvider : IImportStageProvider
    {
        public IReadOnlyList<string> StageNames => ImportStageNames.All;
        public IReadOnlyList<ImportStage> BuildStages(ImportRunContext context) =>
            StageNames.Select(name => ImportStage.FromRowCount(name, _ => Task.FromResult(0))).ToList();
    }

    private sealed class RecordingRunStarter : IImportRunStarter
    {
        public List<int> StartedRunIds { get; } = [];
        public void Start(int runId) => StartedRunIds.Add(runId);
    }

    private sealed class FakeReadinessCheck(string? blockingIssue) : IImportReadinessCheck
    {
        public Task<string?> GetBlockingIssueAsync(
            DateOnly cycleStart,
            DateOnly cycleEnd,
            CancellationToken cancellationToken) => Task.FromResult(blockingIssue);
    }

    private static async Task<WorkflowRun> SeedWorkflowRunAsync(AppDbContext db)
    {
        var run = new WorkflowRun
        {
            FiscalYear = "FY25",
            CycleStart = new DateOnly(2024, 10, 1),
            CycleEnd = new DateOnly(2025, 9, 30),
            IsCurrent = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.WorkflowRuns.Add(run);
        await db.SaveChangesAsync();
        return run;
    }

    private static ImportRunsController CreateController(
        AppDbContext db,
        DataDbContext dataDb,
        RecordingRunStarter starter,
        string? blockingIssue = null)
    {
        var controller = new ImportRunsController(
            db,
            new FakeStageProvider(),
            starter,
            new FakeReadinessCheck(blockingIssue),
            new WorkflowService(db, dataDb, new FakeOrgRReviewSeeder(), new FakeAutoAssociationBuilder(), new FakeJobCodeClassificationService(), new Server.Tests.AssociationsApp.FakeAssociationsAppWriter(), new Server.Tests.AssociationsApp.FakeAssociationsAppPuller()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("name", "Rob Martinsen"), new Claim("preferred_username", "rob@ucdavis.edu")],
                    "test")),
            },
        };
        return controller;
    }

    [Fact]
    public async Task Start_creates_run_with_all_pending_stages_and_starts_it()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        await SeedWorkflowRunAsync(db);
        var starter = new RecordingRunStarter();
        var controller = CreateController(db, dataDb, starter);

        var result = await controller.Start(CancellationToken.None);

        var dto = result.Value!;
        dto.Status.Should().Be(ImportRunStatus.Running);
        dto.CycleStart.Should().Be(new DateOnly(2024, 10, 1));
        dto.CycleEnd.Should().Be(new DateOnly(2025, 9, 30));
        dto.Stages.Should().HaveCount(14);
        dto.Stages.Should().OnlyContain(s => s.Status == ImportStageStatus.Pending);
        dto.Stages.Select(s => s.Name).Should().ContainInOrder(ImportStageNames.All);
        starter.StartedRunIds.Should().Equal(dto.Id);
        (await db.ImportRuns.Include(r => r.Stages).SingleAsync()).Stages.Should().HaveCount(14);
    }

    [Fact]
    public async Task Start_returns_409_when_a_run_is_already_running()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        db.ImportRuns.Add(new ImportRun
        {
            CycleStart = new DateOnly(2024, 10, 1),
            CycleEnd = new DateOnly(2025, 9, 30),
            Status = ImportRunStatus.Running,
            StartedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        await SeedWorkflowRunAsync(db);
        var starter = new RecordingRunStarter();
        var controller = CreateController(db, dataDb, starter);

        var result = await controller.Start(CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>();
        starter.StartedRunIds.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_returns_409_when_project_identification_is_not_ready()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        var starter = new RecordingRunStarter();
        await SeedWorkflowRunAsync(db);
        var controller = CreateController(
            db,
            dataDb,
            starter,
            "Unresolved project issues exist; resolve them in Project Identification first.");

        var result = await controller.Start(CancellationToken.None);

        var conflict = result.Result.Should().BeOfType<ConflictObjectResult>().Subject;
        conflict.Value.Should().Be("Unresolved project issues exist; resolve them in Project Identification first.");
        starter.StartedRunIds.Should().BeEmpty();
        (await db.ImportRuns.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Start_returns_409_when_no_fiscal_period_is_confirmed()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        var starter = new RecordingRunStarter();
        var controller = CreateController(db, dataDb, starter);

        var result = await controller.Start(CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>();
        starter.StartedRunIds.Should().BeEmpty();
    }

    [Fact]
    public async Task Start_resets_workflow_from_data_import()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        await SeedWorkflowRunAsync(db);
        var workflowService = new WorkflowService(db, dataDb, new FakeOrgRReviewSeeder(), new FakeAutoAssociationBuilder(), new FakeJobCodeClassificationService(), new Server.Tests.AssociationsApp.FakeAssociationsAppWriter(), new Server.Tests.AssociationsApp.FakeAssociationsAppPuller());
        await workflowService.SetStageStatusAsync(
            WorkflowStageIds.ProjectIdentification,
            WorkflowStageStatus.Complete,
            User(),
            CancellationToken.None);
        await workflowService.SetStageStatusAsync(
            WorkflowStageIds.DataImport,
            WorkflowStageStatus.Complete,
            User(),
            CancellationToken.None);
        await workflowService.SetStageStatusAsync(
            WorkflowStageIds.DataClassification,
            WorkflowStageStatus.Complete,
            User(),
            CancellationToken.None);
        var controller = CreateController(db, dataDb, new RecordingRunStarter());

        await controller.Start(CancellationToken.None);

        var snapshot = await workflowService.GetSnapshotAsync(User(), CancellationToken.None);
        snapshot.CurrentStageId.Should().Be(WorkflowStageIds.DataImport);
        snapshot.Stages.Single(stage => stage.Id == WorkflowStageIds.ProjectIdentification)
            .Status.Should().Be(WorkflowStageStatus.Complete);
        snapshot.Stages.Single(stage => stage.Id == WorkflowStageIds.DataImport)
            .Status.Should().Be(WorkflowStageStatus.InProgress);
        snapshot.Stages.Single(stage => stage.Id == WorkflowStageIds.DataClassification)
            .Status.Should().Be(WorkflowStageStatus.NotStarted);
    }

    [Fact]
    public async Task Current_returns_latest_run_or_204()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        var controller = CreateController(db, dataDb, new RecordingRunStarter());

        (await controller.Current(CancellationToken.None)).Result.Should().BeOfType<NoContentResult>();

        await SeedWorkflowRunAsync(db);
        db.ImportRuns.AddRange(
            new ImportRun { CycleStart = new(2023, 10, 1), CycleEnd = new(2024, 9, 30), Status = ImportRunStatus.Succeeded, StartedAt = DateTimeOffset.UtcNow.AddDays(-2) },
            new ImportRun { CycleStart = new(2024, 10, 1), CycleEnd = new(2025, 9, 30), Status = ImportRunStatus.Failed, StartedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        var dto = (await controller.Current(CancellationToken.None)).Value!;
        dto.Status.Should().Be(ImportRunStatus.Failed);
        dto.CycleStart.Should().Be(new DateOnly(2024, 10, 1));
    }

    [Fact]
    public async Task Current_returns_latest_run_for_current_workflow_cycle()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        await SeedWorkflowRunAsync(db);
        db.ImportRuns.AddRange(
            new ImportRun { CycleStart = new(2024, 10, 1), CycleEnd = new(2025, 9, 30), Status = ImportRunStatus.Succeeded, StartedAt = DateTimeOffset.UtcNow.AddDays(-2) },
            new ImportRun { CycleStart = new(2023, 10, 1), CycleEnd = new(2024, 9, 30), Status = ImportRunStatus.Failed, StartedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var controller = CreateController(db, dataDb, new RecordingRunStarter());

        var dto = (await controller.Current(CancellationToken.None)).Value!;

        dto.Status.Should().Be(ImportRunStatus.Succeeded);
        dto.CycleStart.Should().Be(new DateOnly(2024, 10, 1));
        dto.CycleEnd.Should().Be(new DateOnly(2025, 9, 30));
    }

    private static ClaimsPrincipal User() => new(new ClaimsIdentity(
        [new Claim("name", "Rob Martinsen"), new Claim("preferred_username", "rob@ucdavis.edu")],
        "test"));
}
