using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Server.AssociationsApp;
using Server.AutoAssociations;
using Server.Controllers;
using Server.Core.Domain;
using Server.Models.AssociationsApp;
using Server.Models.Workflow;
using Server.Tests.AssociationsApp;
using Server.Tests.AutoAssociations;
using Server.Tests.OrgRReview;
using Server.Workflow;
using System.Security.Claims;
using Server.Tests.JobCodeClassifications;

namespace Server.Tests.Workflow;

public class WorkflowControllerTests
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity(
        [
            new Claim("oid", "22222222-2222-2222-2222-222222222222"),
            new Claim("name", "Shannon Taylor"),
            new Claim("preferred_username", "shannon@example.edu"),
        ],
        "Test"));

    [Fact]
    public async Task Completing_orgr_review_returns_conflict_with_the_build_message_when_the_build_is_rejected()
    {
        await using var db = TestDbContextFactory.CreateInMemory();
        await using var dataDb = TestDbContextFactory.CreateDataInMemory();
        var builder = new FakeAutoAssociationBuilder
        {
            BuildFailure = new AutoAssociationBuildException("An included transaction has no OrgR; complete the OrgR Review mappings first.", new InvalidOperationException()),
        };
        var service = new WorkflowService(db, dataDb, new FakeOrgRReviewSeeder(), builder, new FakeJobCodeClassificationService(), new Server.Tests.AssociationsApp.FakeAssociationsAppWriter(), new Server.Tests.AssociationsApp.FakeAssociationsAppPuller());
        foreach (var stage in WorkflowStages.All.Where(stage => stage.IsRequired && stage.Number < 6))
        {
            await service.SetStageStatusAsync(stage.Id, WorkflowStageStatus.Complete, User, CancellationToken.None);
        }
        var controller = new WorkflowController(service);
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = User } };

        var result = await controller.SetStageStatus(
            WorkflowStageIds.OrgRReview,
            new UpdateWorkflowStageRequest(WorkflowStageStatus.Complete),
            CancellationToken.None);

        var conflict = result.Result.Should().BeOfType<ConflictObjectResult>().Subject;
        conflict.Value.Should().Be("An included transaction has no OrgR; complete the OrgR Review mappings first.");
    }

    [Fact]
    public async Task Completing_auto_associations_returns_conflict_with_the_message_when_the_write_fails()
    {
        var (controller, writer) = await CreateAtAutoAssociationsAsync();
        writer.Failure = new AssociationsAppWriteException("Row count mismatch for Associations: expected 10, found 9.");

        var result = await controller.SetStageStatus(
            WorkflowStageIds.AutoAssociations,
            new UpdateWorkflowStageRequest(WorkflowStageStatus.Complete),
            CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>().Which.Value
            .Should().Be("Row count mismatch for Associations: expected 10, found 9.");
    }

    [Fact]
    public async Task Completing_auto_associations_returns_the_count_when_confirmation_is_needed()
    {
        var (controller, writer) = await CreateAtAutoAssociationsAsync();
        writer.Failure = new ManualAssociationsConfirmationRequiredException(3);

        var result = await controller.SetStageStatus(
            WorkflowStageIds.AutoAssociations,
            new UpdateWorkflowStageRequest(WorkflowStageStatus.Complete),
            CancellationToken.None);

        var body = result.Result.Should().BeOfType<ConflictObjectResult>().Subject.Value
            .Should().BeOfType<ManualAssociationsConfirmationRequiredResponse>().Subject;
        body.Code.Should().Be("ManualAssociationsConfirmationRequired");
        body.ManualAssociationCount.Should().Be(3);
    }

    [Fact]
    public async Task The_discard_flag_in_the_request_reaches_the_writer()
    {
        var (controller, writer) = await CreateAtAutoAssociationsAsync();

        var result = await controller.SetStageStatus(
            WorkflowStageIds.AutoAssociations,
            new UpdateWorkflowStageRequest(WorkflowStageStatus.Complete, DiscardManualAssociations: true),
            CancellationToken.None);

        result.Result.Should().BeOfType<OkObjectResult>();
        writer.Writes.Should().Equal((AssociationsAppWriteKind.Confirm, true));
    }

    [Fact]
    public async Task Completing_manual_associations_returns_conflict_with_the_message_when_the_pull_fails()
    {
        var db = TestDbContextFactory.CreateInMemory();
        var dataDb = TestDbContextFactory.CreateDataInMemory();
        var puller = new Server.Tests.AssociationsApp.FakeAssociationsAppPuller
        {
            Failure = new AssociationsAppWriteException("The Associations app has no expenses."),
        };
        var service = new WorkflowService(db, dataDb, new FakeOrgRReviewSeeder(), new FakeAutoAssociationBuilder(), new FakeJobCodeClassificationService(), new FakeAssociationsAppWriter(), puller);
        foreach (var stage in WorkflowStages.All.Where(stage => stage.IsRequired && stage.Number < 8))
        {
            await service.SetStageStatusAsync(stage.Id, WorkflowStageStatus.Complete, User, CancellationToken.None);
        }

        var controller = new WorkflowController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = User } },
        };

        var result = await controller.SetStageStatus(
            WorkflowStageIds.ManualAssociations,
            new UpdateWorkflowStageRequest(WorkflowStageStatus.Complete),
            CancellationToken.None);

        result.Result.Should().BeOfType<ConflictObjectResult>().Which.Value
            .Should().Be("The Associations app has no expenses.");
    }

    private static async Task<(WorkflowController Controller, FakeAssociationsAppWriter Writer)> CreateAtAutoAssociationsAsync()
    {
        var db = TestDbContextFactory.CreateInMemory();
        var dataDb = TestDbContextFactory.CreateDataInMemory();
        var writer = new FakeAssociationsAppWriter();
        var service = new WorkflowService(db, dataDb, new FakeOrgRReviewSeeder(), new FakeAutoAssociationBuilder(), new FakeJobCodeClassificationService(), writer, new Server.Tests.AssociationsApp.FakeAssociationsAppPuller());
        foreach (var stage in WorkflowStages.All.Where(stage => stage.IsRequired && stage.Number < 7))
        {
            await service.SetStageStatusAsync(stage.Id, WorkflowStageStatus.Complete, User, CancellationToken.None);
        }

        var controller = new WorkflowController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = User } },
        };
        return (controller, writer);
    }
}
