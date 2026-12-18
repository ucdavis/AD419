using System.Data;
using FluentAssertions;
using Server.AssociationsApp;
using Server.Core.Domain;

namespace Server.Tests.AssociationsApp;

public sealed class FinalPullCalculatorTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoUnder100 =
        new Dictionary<string, IReadOnlyList<string>>();

    [Fact]
    public void CheckAgainstWrite_passes_on_equal_counts_and_totals()
    {
        var expenses = Expenses((1, "ABCD", "P1", 60.00m, 0.4m, 1, 0), (2, "ABCD", "P1", 40.00m, 0.6m, 0, 1));

        var act = () => FinalPullCalculator.CheckAgainstWrite(expenses, Write(2, 100.00m, 1.0m));

        act.Should().NotThrow();
    }

    [Fact]
    public void CheckAgainstWrite_fails_with_both_sets_of_numbers()
    {
        var expenses = Expenses((1, "ABCD", "P1", 60.01m, 0.4m, 1, 0), (2, "ABCD", "P1", 40.00m, 0.6m, 0, 1));

        var act = () => FinalPullCalculator.CheckAgainstWrite(expenses, Write(2, 100.00m, 1.0m));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("$100.00", "$100.01", "reset from Manual Associations");
    }

    [Fact]
    public void CheckAgainstWrite_fails_on_a_different_row_count()
    {
        var expenses = Expenses((1, "ABCD", "P1", 100.00m, 1.0m, 1, 0));

        var act = () => FinalPullCalculator.CheckAgainstWrite(expenses, Write(2, 100.00m, 1.0m));

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("expected 2 rows");
    }

    [Fact]
    public void CheckLockedExpenses_fails_for_a_locked_expense_with_an_association()
    {
        var expenses = Expenses((41, "ABCD", "GLABC0001", 50m, 0m, 0, 0));
        var associations = Associations((41, "ABCD", "1000001", 50, 0));

        var act = () => FinalPullCalculator.CheckLockedExpenses(expenses, associations, Under100(("GLABC0001", ["1000001"])));

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().ContainAll("41", "under $100");
    }

    [Fact]
    public void CheckLockedExpenses_fails_for_a_locked_expense_with_no_under100_project()
    {
        var expenses = Expenses((42, "ABCD", "GLABC0002", 50m, 0m, 0, 0));

        var act = () => FinalPullCalculator.CheckLockedExpenses(expenses, Associations(), Under100(("GLABC0001", ["1000001"])));

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("42");
    }

    [Fact]
    public void CheckLockedExpenses_fails_for_a_locked_expense_with_a_null_project()
    {
        var expenses = Expenses((43, "ABCD", null, 50m, 0m, 0, 0));

        var act = () => FinalPullCalculator.CheckLockedExpenses(expenses, Associations(), Under100(("GLABC0001", ["1000001"])));

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("43");
    }

    [Fact]
    public void CheckLockedExpenses_treats_null_flags_as_zero()
    {
        var expenses = Expenses((44, "ABCD", "GLABC0002", 50m, 0m, null, null));

        var act = () => FinalPullCalculator.CheckLockedExpenses(expenses, Associations(), NoUnder100);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("44");
    }

    [Fact]
    public void CheckLockedExpenses_passes_when_every_locked_expense_has_a_project()
    {
        var expenses = Expenses(
            (1, "ABCD", "GLABC0001", 50m, 0m, 0, 0),
            (2, "ABCD", "GLABC0009", 70m, 0m, 1, 0));
        var associations = Associations((2, "ABCD", "1000009", 70, 0));

        var act = () => FinalPullCalculator.CheckLockedExpenses(expenses, associations, Under100(("GLABC0001", ["1000001"])));

        act.Should().NotThrow();
    }

    [Fact]
    public void BuildFinalAssociations_copies_donbot_rows_as_AssociationsApp()
    {
        var expenses = Expenses((1, "ABCD", "P1", 10m, 0.5m, 0, 1));
        var associations = Associations((1, "ABCD", "1000001", 4, 0.2), (1, "ABCD", "1000002", 6, 0.3));

        var result = FinalPullCalculator.BuildFinalAssociations(expenses, associations, NoUnder100);

        Rows(result).Should().Equal(
            (1, "ABCD", "1000001", 4d, 0.2d, "AssociationsApp"),
            (1, "ABCD", "1000002", 6d, 0.3d, "AssociationsApp"));
    }

    [Fact]
    public void BuildFinalAssociations_splits_a_locked_expense_equally()
    {
        var expenses = Expenses((7, "WXYZ", "GLABC0001", 100.00m, 0.3m, 0, 0));

        var result = FinalPullCalculator.BuildFinalAssociations(
            expenses, Associations(), Under100(("GLABC0001", ["1000003", "1000001", "1000002"])));

        Rows(result).Should().Equal(
            (7, "WXYZ", "1000001", 33.3333d, 0.1d, "Under100"),
            (7, "WXYZ", "1000002", 33.3333d, 0.1d, "Under100"),
            (7, "WXYZ", "1000003", 33.3334d, 0.1d, "Under100"));
    }

    [Fact]
    public void BuildFinalAssociations_splits_a_credit()
    {
        var expenses = Expenses((8, "WXYZ", "GLABC0001", -10.00m, 0m, 0, 0));

        var result = FinalPullCalculator.BuildFinalAssociations(
            expenses, Associations(), Under100(("GLABC0001", ["1000001", "1000002", "1000003"])));

        Rows(result).Select(row => row.Expenses).Should().Equal(-3.3333d, -3.3333d, -3.3334d);
    }

    [Fact]
    public void BuildFinalAssociations_splits_fte_only()
    {
        var expenses = Expenses((9, "WXYZ", "GLABC0001", 0m, 0.5m, 0, 0));

        var result = FinalPullCalculator.BuildFinalAssociations(
            expenses, Associations(), Under100(("GLABC0001", ["1000001", "1000002"])));

        Rows(result).Select(row => (row.Expenses, row.Fte)).Should().Equal((0d, 0.25d), (0d, 0.25d));
    }

    [Fact]
    public void BuildFinalAssociations_matches_a_padded_project_and_keeps_a_null_orgr_as_blank()
    {
        var expenses = Expenses((10, null, "GLABC0001 ", 5m, 0m, 0, 0));

        var result = FinalPullCalculator.BuildFinalAssociations(
            expenses, Associations(), Under100(("GLABC0001", ["1000001"])));

        Rows(result).Should().Equal((10, "", "1000001", 5d, 0d, "Under100"));
    }

    [Fact]
    public void CheckComplete_passes_within_a_cent()
    {
        var expenses = Expenses((1, "ABCD", "P1", 10.00m, 0m, 1, 0), (2, "ABCD", "P1", 100.00m, 0m, 0, 1));
        var rows = new List<(int, string?, string, double, double)>
        {
            (1, "ABCD", "1000001", 3.3333, 0), (1, "ABCD", "1000002", 3.3333, 0), (1, "ABCD", "1000003", 3.3333, 0),
        };
        for (var index = 0; index < 1000; index++)
        {
            rows.Add((2, "ABCD", $"{2000000 + index}", 0.1, 0));
        }

        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations([.. rows]), NoUnder100);
        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().NotThrow();
    }

    [Fact]
    public void CheckComplete_fails_for_an_unassociated_expense_by_orgr()
    {
        var expenses = Expenses(
            (1, "ABCD", "P1", 5.00m, 0m, 0, 1),
            (2, "ABCD", "P1", 7.00m, 0m, 0, 1),
            (3, "WXYZ", "P1", 1.00m, 0m, 0, 1),
            (4, "WXYZ", "P1", 2.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((4, "WXYZ", "1000001", 2, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("3 expenses that should be associated", "ABCD 2 ($12.00)", "WXYZ 1 ($1.00)");
    }

    [Theory]
    [InlineData("ADNO")]
    [InlineData("ACL1")]
    [InlineData("ACL5")]
    [InlineData("adno ")]
    public void CheckComplete_ignores_unassociated_deans_office_expenses(string orgR)
    {
        // Dean's office expenses left unassociated are prorated by the final
        // report, so the pull lets them through.
        var expenses = Expenses((1, orgR, "P1", 50.00m, 0.5m, 0, 1), (2, "ABCD", "P1", 10.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((2, "ABCD", "1000001", 10, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().NotThrow();
    }

    [Fact]
    public void CheckComplete_ignores_partly_associated_deans_office_expenses()
    {
        var expenses = Expenses((1, "ADNO", "P1", 50.00m, 0.5m, 1, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((1, "ADNO", "1000001", 20, 0.1)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().NotThrow();
    }

    [Fact]
    public void CheckComplete_still_requires_other_orgrs_starting_with_acl_to_be_associated()
    {
        var expenses = Expenses((1, "ACL6", "P1", 50.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations(), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("ACL6 1");
    }

    [Fact]
    public void CheckComplete_still_fails_for_an_association_with_no_expense_on_a_deans_office_row()
    {
        var expenses = Expenses((1, "ADNO", "P1", 50.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((9, "ADNO", "1000001", 50, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("have no expense");
    }

    [Fact]
    public void CheckComplete_does_not_require_an_association_for_a_zero_expense()
    {
        // A group under half a cent and under half of 0.0001 FTE is written as
        // 0.00 and 0.0000; there is nothing to associate.
        var expenses = Expenses((1, "ABCD", "P1", 0.00m, 0.0000m, 0, 1), (2, "ABCD", "P1", 10.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((2, "ABCD", "1000001", 10, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().NotThrow();
    }

    [Fact]
    public void CheckComplete_still_requires_an_association_for_fte_only()
    {
        var expenses = Expenses((1, "ABCD", "P1", 0.00m, 0.0100m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations(), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("ABCD 1");
    }

    [Fact]
    public void CheckComplete_fails_when_an_fte_only_expense_has_no_fte_associated()
    {
        var expenses = Expenses((1, "ABCD", "P1", 0.00m, 1.0000m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((1, "ABCD", "1000001", 0, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().ContainAll("FTE", "ExpenseIDs: 1.");
    }

    [Fact]
    public void CheckComplete_fails_when_part_of_the_fte_is_associated()
    {
        var expenses = Expenses((1, "ABCD", "P1", 100.00m, 1.0000m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((1, "ABCD", "1000001", 100, 0.1)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().ContainAll("FTE", "ExpenseIDs: 1.");
    }

    [Fact]
    public void CheckComplete_allows_fte_shares_that_round()
    {
        var expenses = Expenses((1, "ABCD", "P1", 30.00m, 1.0000m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(
            expenses,
            Associations((1, "ABCD", "1000001", 10, 0.3333), (1, "ABCD", "1000002", 10, 0.3333), (1, "ABCD", "1000003", 10, 0.3333)),
            NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().NotThrow();
    }

    [Fact]
    public void BuildFinalAssociations_keeps_every_accession_when_ae_project_numbers_differ_by_trailing_space()
    {
        // SQL compares 'GL1' and 'GL1 ' as equal, so the write locked GL1's
        // rows against both projects.
        var expenses = Expenses((7, "WXYZ", "GL1", 10.00m, 0m, 0, 0));

        var result = FinalPullCalculator.BuildFinalAssociations(
            expenses, Associations(), Under100(("GL1", ["1000001"]), ("GL1 ", ["1000002"])));

        Rows(result).Select(row => row.Accession).Should().Equal("1000001", "1000002");
    }

    [Fact]
    public void CheckComplete_fails_for_a_partial_association()
    {
        var expenses = Expenses((5, "ABCD", "P1", 10.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((5, "ABCD", "1000001", 9.98, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().ContainAll("not associated in full", "5");
    }

    [Fact]
    public void CheckComplete_fails_for_a_partial_credit()
    {
        var expenses = Expenses((6, "ABCD", "P1", -10.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(expenses, Associations((6, "ABCD", "1000001", -10.02, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().Contain("not associated in full");
    }

    [Fact]
    public void CheckComplete_fails_for_an_orphan_association()
    {
        var expenses = Expenses((1, "ABCD", "P1", 10.00m, 0m, 0, 1));
        var final = FinalPullCalculator.BuildFinalAssociations(
            expenses, Associations((1, "ABCD", "1000001", 10, 0), (99, "ABCD", "1000001", 3, 0)), NoUnder100);

        var act = () => FinalPullCalculator.CheckComplete(expenses, final);

        act.Should().Throw<AssociationsAppWriteException>().Which.Message.Should().ContainAll("no expense", "99");
    }

    private static AssociationsAppWrite Write(int rows, decimal total, decimal fte) =>
        new() { Succeeded = true, ExpenseRows = rows, ExpenseTotal = total, ExpenseFteTotal = fte };

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Under100(
        params (string AeProject, string[] Accessions)[] projects) =>
        projects.ToDictionary(project => project.AeProject, project => (IReadOnlyList<string>)project.Accessions);

    // Columns as donbot returns them, with the types the reader gives.
    private static DataTable Expenses(params (int Id, string? OrgR, string? Project, decimal Expenses, decimal Fte, int? IsAssociated, int? IsAssociable)[] rows)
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
            table.Rows.Add(
                row.Id,
                (object?)row.OrgR ?? DBNull.Value,
                (object?)row.Project ?? DBNull.Value,
                row.Expenses,
                row.Fte,
                row.IsAssociated is null ? DBNull.Value : (byte)row.IsAssociated,
                row.IsAssociable is null ? DBNull.Value : (byte)row.IsAssociable);
        }

        return table;
    }

    private static DataTable Associations(params (int Id, string? OrgR, string Accession, double Expenses, double Fte)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add("ExpenseID", typeof(int));
        table.Columns.Add("OrgR", typeof(string));
        table.Columns.Add("Accession", typeof(string));
        table.Columns.Add("Expenses", typeof(double));
        table.Columns.Add("FTE", typeof(double));
        foreach (var row in rows)
        {
            table.Rows.Add(row.Id, (object?)row.OrgR ?? DBNull.Value, row.Accession, row.Expenses, row.Fte);
        }

        return table;
    }

    private static List<(int Id, string OrgR, string Accession, double Expenses, double Fte, string Source)> Rows(DataTable table) =>
        table.Rows.Cast<DataRow>()
            .Select(row => (
                (int)row["ExpenseID"],
                (string)row["OrgR"],
                (string)row["Accession"],
                (double)row["Expenses"],
                (double)row["FTE"],
                (string)row["Source"]))
            .ToList();
}
