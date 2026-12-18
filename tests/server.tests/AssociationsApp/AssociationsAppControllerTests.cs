using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Server.AssociationsApp;
using Server.Controllers;
using Server.Core.Data;
using Server.Core.Domain;
using Server.Models.AssociationsApp;
using Server.Models.Workflow;
using Server.Tests.AutoAssociations;
using Server.Tests.JobCodeClassifications;
using Server.Tests.OrgRReview;
using Server.Workflow;

namespace Server.Tests.AssociationsApp;

public class AssociationsAppControllerTests
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity(
        [
            new Claim("oid", "22222222-2222-2222-2222-222222222222"),
            new Claim("name", "Shannon Taylor"),
            new Claim("preferred_username", "shannon@example.edu"),
        ],
        "Test"));

    [Fact]
    public async Task Status_returns_zero_and_null_before_any_write()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.OrgRReview);

        var result = await harness.Controller.Status(CancellationToken.None);

        var response = result.Result.Should().BeOfType<OkObjectResult>().Subject.Value
            .Should().BeOfType<AssociationsAppStatusResponse>().Subject;
        response.ManualAssociationCount.Should().Be(0);
        response.LastWrite.Should().BeNull();
    }

    [Fact]
    public async Task Status_returns_count_and_last_write()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);
        harness.Writer.Status = harness.Writer.Status with { ManualAssociationCount = 12 };

        var result = await harness.Controller.Status(CancellationToken.None);

        var response = result.Result.Should().BeOfType<OkObjectResult>().Subject.Value
            .Should().BeOfType<AssociationsAppStatusResponse>().Subject;
        response.ManualAssociationCount.Should().Be(12);
        response.LastWrite!.Kind.Should().Be(AssociationsAppWriteKind.Confirm);
        response.LastWrite.ExpenseRows.Should().Be(2);
        response.LastWrite.AssociationRows.Should().Be(1);
    }

    [Fact]
    public async Task Status_returns_conflict_when_the_associations_app_cannot_be_read()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);
        harness.Writer.StatusFailure = new AssociationsAppWriteException("The Associations app database could not be updated on CAES-DONBOT: timeout");

        var result = await harness.Controller.Status(CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>().Which.Value
            .Should().Be("The Associations app database could not be updated on CAES-DONBOT: timeout");
    }

    [Theory]
    [InlineData(WorkflowStageIds.OrgRReview)] // stage 7 not complete
    [InlineData(WorkflowStageIds.ManualAssociations)] // stage 8 complete
    public async Task Reset_is_refused_unless_stage_8_is_in_progress(string completedThrough)
    {
        await using var harness = await Harness.CreateAsync(completedThrough);
        var writesBefore = harness.Writer.Writes.Count;

        var result = await harness.Controller.Reset(new ResetAssociationsAppRequest(true), CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>().Which.Value
            .Should().Be("Reset is only available while Manual Associations is in progress.");
        harness.Writer.Writes.Should().HaveCount(writesBefore);
    }

    [Fact]
    public async Task Reset_writes_then_reopens_auto_associations()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);

        var result = await harness.Controller.Reset(new ResetAssociationsAppRequest(true), CancellationToken.None);

        harness.Writer.Writes.Should().Equal(
            (AssociationsAppWriteKind.Confirm, false),
            (AssociationsAppWriteKind.Reset, true));
        var snapshot = result.Result.Should().BeOfType<OkObjectResult>().Subject.Value
            .Should().BeOfType<WorkflowSnapshotResponse>().Subject;
        snapshot.CurrentStageId.Should().Be(WorkflowStageIds.AutoAssociations);
        var states = await harness.Db.WorkflowStageStates.AsNoTracking().ToListAsync();
        states.Single(s => s.StageId == WorkflowStageIds.OrgRReview).Status.Should().Be(WorkflowStageStatus.Complete);
        var autoAssociations = states.Single(s => s.StageId == WorkflowStageIds.AutoAssociations);
        autoAssociations.Status.Should().Be(WorkflowStageStatus.InProgress);
        autoAssociations.CompletedAt.Should().BeNull();
        states.Single(s => s.StageId == WorkflowStageIds.ManualAssociations).Status.Should().Be(WorkflowStageStatus.NotStarted);
        // The build is kept, so the stage can be confirmed again as it is.
        harness.Builder.Clears.Should().Be(0);
    }

    [Fact]
    public async Task Reset_without_flag_returns_confirmation_required()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);
        harness.Writer.Failure = new ManualAssociationsConfirmationRequiredException(7);

        var result = await harness.Controller.Reset(new ResetAssociationsAppRequest(false), CancellationToken.None);

        var body = result.Result.Should().BeOfType<ConflictObjectResult>().Subject.Value
            .Should().BeOfType<ManualAssociationsConfirmationRequiredResponse>().Subject;
        body.Code.Should().Be("ManualAssociationsConfirmationRequired");
        body.ManualAssociationCount.Should().Be(7);
        var states = await harness.Db.WorkflowStageStates.AsNoTracking().ToListAsync();
        states.Single(s => s.StageId == WorkflowStageIds.ManualAssociations).Status.Should().Be(WorkflowStageStatus.InProgress);
    }

    [Fact]
    public async Task Reset_failure_returns_409_with_message_and_leaves_stage_states_unchanged()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);
        harness.Writer.Failure = new AssociationsAppWriteException("Row count mismatch for Associations: expected 10, found 9.");

        var result = await harness.Controller.Reset(new ResetAssociationsAppRequest(true), CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>().Which.Value
            .Should().Be("Row count mismatch for Associations: expected 10, found 9.");
        var states = await harness.Db.WorkflowStageStates.AsNoTracking().ToListAsync();
        states.Single(s => s.StageId == WorkflowStageIds.AutoAssociations).Status.Should().Be(WorkflowStageStatus.Complete);
        states.Single(s => s.StageId == WorkflowStageIds.ManualAssociations).Status.Should().Be(WorkflowStageStatus.InProgress);
    }

    [Fact]
    public async Task Pull_returns_no_content_without_a_pull()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);

        var result = await harness.Controller.Pull(CancellationToken.None);

        result.Result.Should().BeOfType<NoContentResult>();
    }

    [Fact]
    public async Task Pull_returns_the_latest_pull_with_its_write()
    {
        await using var harness = await Harness.CreateAsync(WorkflowStageIds.AutoAssociations);
        var completedAt = new DateTimeOffset(2026, 12, 16, 23, 2, 0, TimeSpan.Zero);
        var run = await harness.Db.WorkflowRuns.SingleAsync();
        var write = new AssociationsAppWrite { WorkflowRunId = run.Id, Succeeded = true, CompletedAt = completedAt };
        harness.Db.AssociationsAppWrites.Add(write);
        await harness.Db.SaveChangesAsync();
        harness.Puller.LatestByRun[run.Id] = new FinalPull
        {
            PulledAt = new DateTimeOffset(2026, 12, 17, 22, 14, 0, TimeSpan.Zero),
            ByName = "Shannon Taylor",
            FiscalYear = 2026,
            AssociationsAppWriteId = write.Id,
            ExpenseRows = 40449,
            ExpenseTotal = 123.45m,
            AssociationRows = 5102,
            AssociationTotal = 120.45m,
            Under100ProjectCount = 12,
            Under100AssociationRows = 61,
            Under100Total = 612.34m,
        };

        var result = await harness.Controller.Pull(CancellationToken.None);

        var pull = result.Result.Should().BeOfType<OkObjectResult>().Subject.Value
            .Should().BeOfType<FinalPullDto>().Subject;
        pull.ByName.Should().Be("Shannon Taylor");
        pull.ExpenseRows.Should().Be(40449);
        pull.Under100ProjectCount.Should().Be(12);
        pull.Under100Total.Should().Be(612.34m);
        pull.WriteCompletedAt.Should().Be(completedAt);
    }

    private sealed class Harness : IAsyncDisposable
    {
        public required AppDbContext Db { get; init; }
        public required DataDbContext DataDb { get; init; }
        public required FakeAssociationsAppWriter Writer { get; init; }
        public required FakeAssociationsAppPuller Puller { get; init; }
        public required FakeAutoAssociationBuilder Builder { get; init; }
        public required AssociationsAppController Controller { get; init; }

        public static async Task<Harness> CreateAsync(string completedThrough)
        {
            var db = TestDbContextFactory.CreateInMemory();
            var dataDb = TestDbContextFactory.CreateDataInMemory();
            var writer = new FakeAssociationsAppWriter();
            var puller = new FakeAssociationsAppPuller();
            var builder = new FakeAutoAssociationBuilder();
            var service = new WorkflowService(db, dataDb, new FakeOrgRReviewSeeder(), builder, new FakeJobCodeClassificationService(), writer, puller);
            foreach (var stage in WorkflowStages.All.Where(stage => stage.IsRequired))
            {
                await service.SetStageStatusAsync(stage.Id, WorkflowStageStatus.Complete, User, CancellationToken.None);
                if (stage.Id == completedThrough)
                {
                    break;
                }
            }

            var controller = new AssociationsAppController(service, writer, puller, db)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = User } },
            };
            return new Harness { Db = db, DataDb = dataDb, Writer = writer, Puller = puller, Builder = builder, Controller = controller };
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await DataDb.DisposeAsync();
        }
    }
}
