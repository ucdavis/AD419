using System.Data;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Server.AssociationsApp;
using Server.Core.Data;
using Server.Core.Domain;

namespace Server.Tests.AssociationsApp;

public sealed class AssociationsAppPullerTests
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity(
        [
            new Claim("oid", "22222222-2222-2222-2222-222222222222"),
            new Claim("name", "Shannon Taylor"),
            new Claim("preferred_username", "shannon@example.edu"),
        ],
        "Test"));

    [Fact]
    public async Task Pull_saves_the_copy_and_returns_the_record()
    {
        var harness = await Harness.CreateAsync();
        // A later failed write is not what the expenses are checked against.
        harness.Db.AssociationsAppWrites.Add(new AssociationsAppWrite { WorkflowRunId = harness.Run.Id, Succeeded = false, ExpenseRows = 99 });
        await harness.Db.SaveChangesAsync();

        var pull = await harness.PullAsync();

        harness.FinalData.Saves.Should().ContainSingle();
        var (expenses, associations, saved) = harness.FinalData.Saves[0];
        saved.Should().BeSameAs(pull);
        expenses.Rows.Count.Should().Be(2);
        associations.Rows.Count.Should().Be(2);
        pull.AssociationsAppWriteId.Should().Be(harness.Write.Id);
        pull.FiscalYear.Should().Be(2026);
        pull.ByName.Should().Be("Shannon Taylor");
        pull.ByEmail.Should().Be("shannon@example.edu");
        pull.ExpenseRows.Should().Be(2);
        pull.ExpenseTotal.Should().Be(15.00m);
        pull.ExpenseFteTotal.Should().Be(0.5m);
        pull.AssociationRows.Should().Be(2);
        pull.AssociationTotal.Should().Be(15.00m);
        pull.AssociationFteTotal.Should().Be(0.5m);
        pull.Under100ProjectCount.Should().Be(1);
        pull.Under100AssociationRows.Should().Be(1);
        pull.Under100Total.Should().Be(5.00m);
    }

    [Fact]
    public async Task Pull_splits_locked_expenses_over_the_projects_recorded_with_the_write()
    {
        var harness = await Harness.CreateAsync();
        harness.Write.Under100Projects = """{"GLABC0001":["1000007"]}""";
        await harness.Db.SaveChangesAsync();
        // Rebuilt since the write: the current build says 1000005.
        harness.FinalData.BuiltAt = DateTimeOffset.UtcNow;

        await harness.PullAsync();

        Under100Accessions(harness).Should().Equal("1000007");
    }

    [Fact]
    public async Task Pull_refuses_a_write_without_its_projects_when_auto_associations_were_rebuilt_after_it()
    {
        var harness = await Harness.CreateAsync();
        harness.Write.StartedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        await harness.Db.SaveChangesAsync();
        harness.FinalData.BuiltAt = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which.Message.Should().Contain("rebuilt");
        harness.FinalData.Saves.Should().BeEmpty();
    }

    [Fact]
    public async Task Pull_uses_the_current_build_for_a_write_without_its_projects_made_after_the_build()
    {
        var harness = await Harness.CreateAsync();
        harness.Write.StartedAt = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        await harness.Db.SaveChangesAsync();
        harness.FinalData.BuiltAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        await harness.PullAsync();

        Under100Accessions(harness).Should().Equal("1000005");
    }

    [Fact]
    public async Task Pull_shortens_a_long_name_and_email_as_the_write_does()
    {
        var harness = await Harness.CreateAsync();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("name", new string('n', 300)), new Claim("preferred_username", new string('e', 400))],
            "Test"));

        var pull = await harness.Puller.PullAsync(harness.Run, user, () => Task.CompletedTask, CancellationToken.None);

        pull.ByName.Should().HaveLength(200);
        pull.ByEmail.Should().HaveLength(320);
    }

    [Fact]
    public async Task Pull_runs_after_save_once_the_copy_is_saved_and_while_holding_the_lock()
    {
        var writeLock = new AssociationsAppWriteLock();
        var harness = await Harness.CreateAsync(writeLock: writeLock);
        var lockHeld = false;
        var copySaved = false;

        await harness.Puller.PullAsync(
            harness.Run,
            User,
            () =>
            {
                lockHeld = !writeLock.TryEnter();
                copySaved = harness.FinalData.Saves.Count == 1;
                return Task.CompletedTask;
            },
            CancellationToken.None);

        lockHeld.Should().BeTrue();
        copySaved.Should().BeTrue();
        writeLock.TryEnter().Should().BeTrue();
    }

    [Fact]
    public async Task GetLatestPull_returns_only_a_pull_of_this_runs_writes()
    {
        var harness = await Harness.CreateAsync();
        harness.FinalData.Latest = new FinalPull { AssociationsAppWriteId = harness.Write.Id + 100, FiscalYear = 2025 };

        (await harness.Puller.GetLatestPullAsync(harness.Run, CancellationToken.None)).Should().BeNull();

        harness.FinalData.Latest = new FinalPull { AssociationsAppWriteId = harness.Write.Id, FiscalYear = 2026 };
        (await harness.Puller.GetLatestPullAsync(harness.Run, CancellationToken.None)).Should().BeSameAs(harness.FinalData.Latest);
    }

    private static List<string> Under100Accessions(Harness harness) =>
        harness.FinalData.Saves[0].Associations.Rows.Cast<DataRow>()
            .Where(row => (string)row["Source"] == FinalPullCalculator.SourceUnder100)
            .Select(row => (string)row["Accession"])
            .ToList();

    [Fact]
    public async Task Pull_fails_without_a_write()
    {
        var harness = await Harness.CreateAsync(withWrite: false);

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which.Message.Should().Contain("No write");
        harness.FinalData.Saves.Should().BeEmpty();
    }

    [Fact]
    public async Task Pull_fails_on_another_fiscal_year()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.CurrentFiscalYear = 2025;

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().ContainAll("fiscal year 2025, not 2026");
        harness.Store.Calls.Should().NotContain("read");
    }

    [Fact]
    public async Task Pull_fails_on_no_expenses()
    {
        var harness = await Harness.CreateAsync();
        harness.Store.FinalData = new AssociationsAppFinalData(Expenses(), Associations());

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>())
            .Which.Message.Should().Be("The Associations app has no expenses.");
    }

    [Fact]
    public async Task Pull_fails_when_the_lock_is_held()
    {
        var writeLock = new AssociationsAppWriteLock();
        var harness = await Harness.CreateAsync(writeLock: writeLock);
        writeLock.TryEnter().Should().BeTrue();

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which.Message.Should().Contain("already running");
        harness.Store.Calls.Should().NotContain("read");
    }

    [Fact]
    public async Task The_lock_is_released_after_a_failed_pull()
    {
        var writeLock = new AssociationsAppWriteLock();
        var harness = await Harness.CreateAsync(writeLock: writeLock);
        harness.Store.ReadFailure = new AssociationsAppWriteException("boom");

        var act = () => harness.PullAsync();

        await act.Should().ThrowAsync<AssociationsAppWriteException>();
        writeLock.TryEnter().Should().BeTrue();
    }

    [Fact]
    public async Task A_failed_check_saves_nothing()
    {
        var harness = await Harness.CreateAsync();
        // Expense 1 left unassociated in the Associations app.
        harness.Store.FinalData = new AssociationsAppFinalData(
            Expenses((1, "ABCD", "P1", 10.00m, 0.5m, 0, 1), (2, "ABCD", "GLABC0001", 5.00m, 0m, 0, 0)),
            Associations());

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which.Message.Should().Contain("ABCD 1 ($10.00)");
        harness.FinalData.Saves.Should().BeEmpty();
    }

    [Fact]
    public async Task Pull_fails_when_the_expenses_differ_from_the_write()
    {
        var harness = await Harness.CreateAsync();
        harness.Write.ExpenseTotal = 15.01m;
        await harness.Db.SaveChangesAsync();

        var act = () => harness.PullAsync();

        (await act.Should().ThrowAsync<AssociationsAppWriteException>()).Which.Message.Should().Contain("$15.01");
        harness.FinalData.Saves.Should().BeEmpty();
    }

    private static DataTable Expenses(params (int Id, string OrgR, string Project, decimal Expenses, decimal Fte, byte IsAssociated, byte IsAssociable)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("ExpenseID", typeof(int));
        table.Columns.Add("OrgR", typeof(string));
        table.Columns.Add("Project", typeof(string));
        table.Columns.Add("Expenses", typeof(decimal));
        table.Columns.Add("FTE", typeof(decimal));
        table.Columns.Add("isAssociated", typeof(byte));
        table.Columns.Add("isAssociable", typeof(byte));
        foreach (var row in rows)
        {
            table.Rows.Add(row.Id, row.OrgR, row.Project, row.Expenses, row.Fte, row.IsAssociated, row.IsAssociable);
        }

        return table;
    }

    private static DataTable Associations(params (int Id, string OrgR, string Accession, double Expenses, double Fte)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("ExpenseID", typeof(int));
        table.Columns.Add("OrgR", typeof(string));
        table.Columns.Add("Accession", typeof(string));
        table.Columns.Add("Expenses", typeof(double));
        table.Columns.Add("FTE", typeof(double));
        foreach (var row in rows)
        {
            table.Rows.Add(row.Id, row.OrgR, row.Accession, row.Expenses, row.Fte);
        }

        return table;
    }

    private sealed class Harness
    {
        public required AppDbContext Db { get; init; }
        public required WorkflowRun Run { get; init; }
        public required AssociationsAppWrite Write { get; init; }
        public required FakeAssociationsAppStore Store { get; init; }
        public required FakeFinalDataStore FinalData { get; init; }
        public required AssociationsAppPuller Puller { get; init; }

        // One associable expense associated in the Associations app, and one
        // locked expense on an AE project with a project under $100.
        public static async Task<Harness> CreateAsync(bool withWrite = true, AssociationsAppWriteLock? writeLock = null)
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

            var write = new AssociationsAppWrite
            {
                WorkflowRunId = run.Id,
                Succeeded = true,
                ExpenseRows = 2,
                ExpenseTotal = 15.00m,
                ExpenseFteTotal = 0.5m,
            };
            if (withWrite)
            {
                db.AssociationsAppWrites.Add(write);
                await db.SaveChangesAsync();
            }

            var store = new FakeAssociationsAppStore
            {
                CurrentFiscalYear = 2026,
                FinalData = new AssociationsAppFinalData(
                    Expenses((1, "ABCD", "P1", 10.00m, 0.5m, 0, 1), (2, "WXYZ", "GLABC0001", 5.00m, 0m, 0, 0)),
                    Associations((1, "ABCD", "1000001", 10.0, 0.5))),
            };
            var finalData = new FakeFinalDataStore();
            finalData.Under100["GLABC0001"] = ["1000005"];

            return new Harness
            {
                Db = db,
                Run = run,
                Write = write,
                Store = store,
                FinalData = finalData,
                Puller = new AssociationsAppPuller(
                    db, store, finalData, writeLock ?? new AssociationsAppWriteLock(), NullLogger<AssociationsAppPuller>.Instance),
            };
        }

        public Task<FinalPull> PullAsync() => Puller.PullAsync(Run, User, () => Task.CompletedTask, CancellationToken.None);
    }
}
