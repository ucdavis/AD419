using System.Security.Claims;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Server.AssociationsApp;
using Server.Core.Data;
using Server.Core.Domain;

namespace Server.Tests.AssociationsApp;

public class AssociationsAppWriterTests
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity(
        [
            new Claim("oid", "22222222-2222-2222-2222-222222222222"),
            new Claim("name", "Shannon Taylor"),
            new Claim("preferred_username", "shannon@example.edu"),
        ],
        "Test"));

    [Fact]
    public async Task Successful_write_calls_store_in_order_and_records_it()
    {
        var harness = await Harness.CreateAsync();

        var write = await harness.WriteAsync(AssociationsAppWriteKind.Confirm);

        harness.Store.Calls.Should().Equal("columns", "load", "swap", "drop");
        var saved = await harness.Db.AssociationsAppWrites.SingleAsync();
        saved.Id.Should().Be(write.Id);
        saved.WorkflowRunId.Should().Be(harness.Run.Id);
        saved.Succeeded.Should().BeTrue();
        saved.Error.Should().BeNull();
        saved.Kind.Should().Be(AssociationsAppWriteKind.Confirm);
        saved.CompletedAt.Should().NotBeNull();
        saved.ByName.Should().Be("Shannon Taylor");
        saved.ByEmail.Should().Be("shannon@example.edu");
        saved.ByEntraId.Should().Be(Guid.Parse("22222222-2222-2222-2222-222222222222"));
        saved.OrgRFinancialDepartmentRows.Should().Be(1);
        saved.ProjectRows.Should().Be(1);
        saved.ProjXOrgRRows.Should().Be(1);
        saved.ExpenseRows.Should().Be(2);
        saved.AssociationRows.Should().Be(1);
        saved.ExpenseTotal.Should().Be(150.50m);
        saved.ExpenseFteTotal.Should().Be(0.25m);
        saved.AssociationTotal.Should().Be(100.5m);
        saved.AssociationFteTotal.Should().Be(0.25m);
        saved.ManualAssociationsDiscarded.Should().Be(0);
        saved.Truncations.Should().BeNull();
    }

    [Fact]
    public async Task Expectations_come_from_fitted_rows()
    {
        var harness = await Harness.CreateAsync();
        harness.Source.Expenses.Rows[1]["Expenses"] = 10.005m;

        await harness.WriteAsync();

        // decimal(16,2) on donbot: 100.50 + 10.01, not 110.505.
        harness.Store.Expected!.ExpenseTotal.Should().Be(110.51m);
        harness.Store.Expected.RowCounts.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            [AssociationsAppTables.OrgRFinancialDepartment] = 1,
            [AssociationsAppTables.Project] = 1,
            [AssociationsAppTables.ProjXOrgR] = 1,
            [AssociationsAppTables.Expenses] = 2,
            [AssociationsAppTables.Associations] = 1,
        });
        harness.Store.Loaded![AssociationsAppTables.Expenses].Rows[1]["Expenses"].Should().Be(10.01m);
    }

    [Fact]
    public async Task Fiscal_year_is_four_digits()
    {
        var harness = await Harness.CreateAsync();

        await harness.WriteAsync();

        harness.Run.FiscalYear.Should().Be("FY26");
        harness.Source.FiscalYearRead.Should().Be(2026);
        harness.Store.Expected!.FiscalYear.Should().Be(2026);
    }

    [Fact]
    public async Task Empty_staging_data_writes_zero_rows()
    {
        var harness = await Harness.CreateAsync();
        harness.Source.Associations.Rows.Clear();
        harness.Source.Expenses.Rows.Clear();

        var write = await harness.WriteAsync();

        write.Succeeded.Should().BeTrue();
        harness.Store.Expected!.AssociationTotal.Should().Be(0m);
        harness.Store.Expected.ExpenseTotal.Should().Be(0m);
        harness.Store.Expected.RowCounts[AssociationsAppTables.Associations].Should().Be(0);
    }

    [Theory]
    [InlineData("Project")]
    [InlineData("ProjXOrgR")]
    public async Task Excluded_accession_in_the_rows_fails_before_load(string table)
    {
        var harness = await Harness.CreateAsync();
        harness.Source.ExcludedAccessions.Add("1000001");
        if (table == "Project")
        {
            harness.Source.ProjXOrgR.Rows.Clear();
        }
        else
        {
            harness.Source.Project.Rows.Clear();
        }

        var act = () => harness.WriteAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("1000001", table);
        harness.Store.Calls.Should().NotContain("load");
    }

    [Fact]
    public async Task Validation_failure_changes_nothing_and_is_recorded()
    {
        var harness = await Harness.CreateAsync();
        harness.Source.Expenses.Rows[0]["Fund"] = "123456";

        var act = () => harness.WriteAsync();

        var error = (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which;
        error.Message.Should().ContainAll("Fund", "123456");
        harness.Store.Calls.Should().Equal("columns");
        var saved = await harness.Db.AssociationsAppWrites.SingleAsync();
        saved.Succeeded.Should().BeFalse();
        saved.Error.Should().Be(error.Message);
        saved.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Swap_failure_is_recorded_and_rethrown()
    {
        var harness = await Harness.CreateAsync();
        var failure = new AssociationsAppWriteException("Row count mismatch for Associations: expected 2, found 1.");
        harness.Store.SwapFailure = failure;

        var act = () => harness.WriteAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which.Should().BeSameAs(failure);
        harness.Store.Calls.Should().Equal("columns", "load", "swap");
        var saved = await harness.Db.AssociationsAppWrites.SingleAsync();
        saved.Succeeded.Should().BeFalse();
        saved.Error.Should().Be(failure.Message);
    }

    [Fact]
    public async Task A_long_error_is_cut_to_fit_the_record()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.LoadFailure = new AssociationsAppWriteException(new string('x', 5000));

        var act = () => harness.WriteAsync();

        await act.Should().ThrowAsync<AssociationsAppWriteException>();
        (await harness.Db.AssociationsAppWrites.SingleAsync()).Error.Should().HaveLength(2000);
    }

    [Fact]
    public async Task Failing_to_drop_load_tables_does_not_fail_the_write()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.DropFailure = new AssociationsAppWriteException("cannot drop");

        var write = await harness.WriteAsync();

        write.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task First_write_of_a_run_does_not_ask_for_confirmation()
    {
        var harness = await Harness.CreateAsync();
        // Last year's rows: never flagged isAssociable 0, so all count as manual.
        harness.Store.ManualAssociationCount = 500;

        var write = await harness.WriteAsync(discard: false);

        write.Succeeded.Should().BeTrue();
        write.ManualAssociationsDiscarded.Should().Be(0);
        harness.Store.Calls.Should().NotContain("count");
    }

    [Fact]
    public async Task First_write_asks_when_the_target_already_holds_this_cycle()
    {
        // This app has no record of a write (another environment wrote, the
        // app database was restored, or a record was lost), but the target
        // says it is on this cycle's year, so its associations are this
        // cycle's work.
        var harness = await Harness.CreateAsync();
        harness.Store.CurrentFiscalYear = 2026;
        harness.Store.ManualAssociationCount = 500;

        var act = () => harness.WriteAsync(discard: false);

        (await act.Should().ThrowAsync<ManualAssociationsConfirmationRequiredException>()).Which.Count.Should().Be(500);
        harness.Store.Calls.Should().Equal("count");

        var write = await harness.WriteAsync(discard: true);
        write.ManualAssociationsDiscarded.Should().Be(500);
    }

    [Fact]
    public async Task Once_the_load_is_done_the_write_cannot_be_cancelled()
    {
        // An abandoned request must not stop the swap part way, where nobody
        // would know whether donbot committed.
        var harness = await Harness.CreateAsync();
        using var cancellation = new CancellationTokenSource();

        await harness.Writer.WriteAsync(harness.Run, User, AssociationsAppWriteKind.Confirm, false, cancellation.Token);

        harness.Store.LoadToken!.Value.CanBeCanceled.Should().BeTrue();
        harness.Store.SwapToken!.Value.CanBeCanceled.Should().BeFalse();
        harness.Store.DropToken!.Value.CanBeCanceled.Should().BeFalse();
    }

    [Fact]
    public async Task Source_totals_are_recorded_next_to_the_written_ones()
    {
        var harness = await Harness.CreateAsync();
        harness.Source.Expenses.Rows[1]["Expenses"] = 10.005m;
        harness.Source.Expenses.Rows[1]["FTE"] = 0.00004m;

        var write = await harness.WriteAsync();

        write.SourceExpenseTotal.Should().Be(110.505m);
        write.ExpenseTotal.Should().Be(110.51m);
        write.SourceExpenseFteTotal.Should().Be(0.25004m);
        write.ExpenseFteTotal.Should().Be(0.25m);
        write.SourceAssociationTotal.Should().Be(100.5m);
        write.SourceAssociationFteTotal.Should().Be(0.25m);
    }

    [Fact]
    public async Task A_failed_first_write_does_not_start_the_confirmation_rule()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.SwapFailure = new AssociationsAppWriteException("nope");
        await ((Func<Task>)(() => harness.WriteAsync())).Should().ThrowAsync<AssociationsAppWriteException>();
        harness.Store.SwapFailure = null;
        harness.Store.ManualAssociationCount = 500;
        harness.Store.Calls.Clear();

        var write = await harness.WriteAsync(discard: false);

        write.Succeeded.Should().BeTrue();
        harness.Store.Calls.Should().NotContain("count");
    }

    [Fact]
    public async Task Later_write_requires_the_discard_flag()
    {
        var harness = await Harness.CreateAsync();
        await harness.WriteAsync();
        harness.Store.ManualAssociationCount = 3;
        harness.Store.Calls.Clear();

        var act = () => harness.WriteAsync(AssociationsAppWriteKind.Reset, discard: false);

        (await act.Should().ThrowAsync<ManualAssociationsConfirmationRequiredException>()).Which.Count.Should().Be(3);
        harness.Store.Calls.Should().Equal("count");
        // Asking for confirmation is not an attempted write.
        (await harness.Db.AssociationsAppWrites.CountAsync()).Should().Be(1);

        var write = await harness.WriteAsync(AssociationsAppWriteKind.Reset, discard: true);

        write.Succeeded.Should().BeTrue();
        write.Kind.Should().Be(AssociationsAppWriteKind.Reset);
        write.ManualAssociationsDiscarded.Should().Be(3);
    }

    [Fact]
    public async Task Reset_asks_even_when_the_run_has_no_write_record()
    {
        // Stage 7 was confirmed before this feature existed, or the record of
        // a committed write was lost. A reset still replaces live rows people
        // may have worked on, so it must not go through unasked.
        var harness = await Harness.CreateAsync();
        harness.Store.ManualAssociationCount = 500;

        var act = () => harness.WriteAsync(AssociationsAppWriteKind.Reset, discard: false);

        (await act.Should().ThrowAsync<ManualAssociationsConfirmationRequiredException>()).Which.Count.Should().Be(500);
        harness.Store.Calls.Should().Equal("count");

        var write = await harness.WriteAsync(AssociationsAppWriteKind.Reset, discard: true);
        write.ManualAssociationsDiscarded.Should().Be(500);
    }

    [Fact]
    public async Task Later_write_with_no_manual_associations_needs_no_flag()
    {
        var harness = await Harness.CreateAsync();
        await harness.WriteAsync();
        harness.Store.ManualAssociationCount = 0;

        var write = await harness.WriteAsync(discard: false);

        write.Succeeded.Should().BeTrue();
        write.ManualAssociationsDiscarded.Should().Be(0);
    }

    [Fact]
    public async Task A_successful_record_for_another_run_does_not_count()
    {
        var harness = await Harness.CreateAsync();
        var otherRun = new WorkflowRun { FiscalYear = "FY25", IsCurrent = false };
        harness.Db.WorkflowRuns.Add(otherRun);
        harness.Db.AssociationsAppWrites.Add(new AssociationsAppWrite { WorkflowRun = otherRun, Succeeded = true });
        await harness.Db.SaveChangesAsync();
        harness.Store.ManualAssociationCount = 500;

        var write = await harness.WriteAsync(discard: false);

        write.Succeeded.Should().BeTrue();
        harness.Store.Calls.Should().NotContain("count");
    }

    [Fact]
    public async Task Second_concurrent_write_is_refused()
    {
        var harness = await Harness.CreateAsync();
        var other = await Harness.CreateAsync(harness.WriteLock);
        harness.Store.LoadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = harness.WriteAsync();
        await harness.Store.LoadEntered.Task;

        var second = () => other.WriteAsync();
        (await second.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Be("A write to the Associations app is already running.");
        other.Store.Calls.Should().BeEmpty();

        harness.Store.LoadGate.SetResult();
        (await first).Succeeded.Should().BeTrue();

        // The lock is released, also after the refusal.
        (await other.WriteAsync()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task The_lock_is_released_after_a_failed_write()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.LoadFailure = new AssociationsAppWriteException("boom");
        await ((Func<Task>)(() => harness.WriteAsync())).Should().ThrowAsync<AssociationsAppWriteException>();
        harness.Store.LoadFailure = null;

        (await harness.WriteAsync()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task Missing_database_setting_gives_a_clear_error()
    {
        var harness = await Harness.CreateAsync();
        AssociationsAppWriteException? configError = null;
        try
        {
            new AssociationsAppOptions().Validate();
        }
        catch (AssociationsAppWriteException ex)
        {
            configError = ex;
        }

        harness.Store.ColumnsFailure = configError;

        var act = () => harness.WriteAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Contain("AssociationsApp:Database");
        (await harness.Db.AssociationsAppWrites.SingleAsync()).Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task Truncation_counts_are_recorded()
    {
        var harness = await Harness.CreateAsync();
        harness.Source.Project.Rows[0]["Title"] = new string('t', 600);

        var write = await harness.WriteAsync();

        write.Truncations.Should().Be("{\"Project.Title\":1}");
    }

    [Fact]
    public async Task GetStatus_returns_zero_before_the_first_write()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.ManualAssociationCount = 500;

        var status = await harness.Writer.GetStatusAsync(harness.Run, CancellationToken.None);

        status.ManualAssociationCount.Should().Be(0);
        status.LastSuccessfulWrite.Should().BeNull();
        harness.Store.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task GetStatus_returns_count_and_last_write_after_one()
    {
        var harness = await Harness.CreateAsync();
        await harness.WriteAsync();
        harness.Store.ManualAssociationCount = 4;
        var second = await harness.WriteAsync(AssociationsAppWriteKind.Reset, discard: true);
        harness.Store.ManualAssociationCount = 7;

        var status = await harness.Writer.GetStatusAsync(harness.Run, CancellationToken.None);

        status.ManualAssociationCount.Should().Be(7);
        status.LastSuccessfulWrite!.Id.Should().Be(second.Id);
    }

    [Fact]
    public async Task Write_records_the_projects_under_100_of_the_build()
    {
        var harness = await Harness.CreateAsync();
        harness.FinalData.Under100["GLABC0001"] = ["1000005", "1000006"];

        var write = await harness.WriteAsync();

        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(write.Under100Projects!)!
            .Should().ContainKey("GLABC0001").WhoseValue.Should().Equal("1000005", "1000006");
    }

    private sealed class Harness
    {
        public required AppDbContext Db { get; init; }
        public required WorkflowRun Run { get; init; }
        public required FakeAssociationsAppStore Store { get; init; }
        public required FakeAssociationsAppSource Source { get; init; }
        public required AssociationsAppWriteLock WriteLock { get; init; }
        public required AssociationsAppWriter Writer { get; init; }
        public required FakeFinalDataStore FinalData { get; init; }

        public static async Task<Harness> CreateAsync(AssociationsAppWriteLock? writeLock = null)
        {
            var db = TestDbContextFactory.CreateInMemory();
            var run = new WorkflowRun
            {
                FiscalYear = "FY26",
                CycleStart = new DateOnly(2025, 10, 1),
                CycleEnd = new DateOnly(2026, 9, 30),
                IsCurrent = true,
            };
            db.WorkflowRuns.Add(run);
            await db.SaveChangesAsync();

            var store = new FakeAssociationsAppStore();
            var source = new FakeAssociationsAppSource();
            writeLock ??= new AssociationsAppWriteLock();
            var finalData = new FakeFinalDataStore();
            return new Harness
            {
                FinalData = finalData,
                Db = db,
                Run = run,
                Store = store,
                Source = source,
                WriteLock = writeLock,
                Writer = new AssociationsAppWriter(db, source, store, finalData, writeLock, NullLogger<AssociationsAppWriter>.Instance),
            };
        }

        public Task<AssociationsAppWrite> WriteAsync(string kind = AssociationsAppWriteKind.Confirm, bool discard = false) =>
            Writer.WriteAsync(Run, User, kind, discard, CancellationToken.None);
    }
}
