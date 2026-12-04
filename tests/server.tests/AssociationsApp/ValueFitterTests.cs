using System.Data;
using FluentAssertions;
using Server.AssociationsApp;

namespace Server.Tests.AssociationsApp;

public class ValueFitterTests
{
    [Fact]
    public void Truncates_free_text_and_counts_it()
    {
        var rows = Table(AssociationsAppTables.Project, ("Title", typeof(string)));
        rows.Rows.Add(new string('x', 300));
        rows.Rows.Add("short");

        var result = Fit(rows, Column(AssociationsAppTables.Project, "Title", "varchar", maxLength: 200));

        var fitted = result.Tables[AssociationsAppTables.Project];
        ((string)fitted.Rows[0]["Title"]).Should().HaveLength(200);
        fitted.Rows[1]["Title"].Should().Be("short");
        result.Truncations.Should().Contain("Project.Title", 1);
    }

    [Theory]
    [InlineData("Project", "Title")]
    [InlineData("Project", "inv1")]
    [InlineData("AllAE_Expenses", "Project_Description")]
    [InlineData("AllAE_Expenses", "Activity_Description")]
    [InlineData("AllAE_Expenses", "Financial_Department_Description")]
    [InlineData("AllAE_Expenses", "PI_Name")]
    [InlineData("AllAE_Expenses", "Employee_Name")]
    [InlineData("AllAE_Expenses", "Title_Code_Name")]
    public void Free_text_columns_are_truncated(string table, string column)
    {
        var rows = Table(table, (column, typeof(string)));
        rows.Rows.Add("abcdef");

        var result = Fit(rows, Column(table, column, "varchar", maxLength: 3));

        result.Tables[table].Rows[0][column].Should().Be("abc");
    }

    [Theory]
    [InlineData("Project", "Accession")]
    [InlineData("Project", "Project")]
    [InlineData("Project", "StatusCd")]
    [InlineData("ProjXOrgR", "OrgR")]
    [InlineData("AllAE_Expenses", "OrgR")]
    [InlineData("AllAE_Expenses", "Project")]
    [InlineData("AllAE_Expenses", "Activity")]
    [InlineData("AllAE_Expenses", "Financial_Department")]
    [InlineData("AllAE_Expenses", "EID")]
    [InlineData("AllAE_Expenses", "TitleCd")]
    [InlineData("AllAE_Expenses", "Exp_SFN")]
    [InlineData("Associations", "Accession")]
    [InlineData("OrgR_x_FinancialDepartment", "AEFinancialdepartment")]
    public void Codes_are_never_truncated(string table, string column)
    {
        var rows = Table(table, (column, typeof(string)));
        rows.Rows.Add("abcdef");

        var act = () => Fit(rows, Column(table, column, "varchar", maxLength: 3));

        act.Should().Throw<AssociationsAppWriteException>();
    }

    [Fact]
    public void Code_that_is_too_long_fails()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("ExpenseID", typeof(int)), ("Fund", typeof(string)));
        rows.Rows.Add(7, "123456");

        var act = () => Fit(
            rows,
            Column(AssociationsAppTables.Expenses, "ExpenseID", "int"),
            Column(AssociationsAppTables.Expenses, "Fund", "varchar", maxLength: 5));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("AllAE_Expenses", "Fund", "123456");
    }

    [Fact]
    public void Non_numeric_value_for_int_column_fails()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("Entity", typeof(string)));
        rows.Rows.Add("31A0");

        var act = () => Fit(rows, Column(AssociationsAppTables.Expenses, "Entity", "int", nullable: false));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("AllAE_Expenses", "Entity", "31A0");
    }

    [Fact]
    public void Numeric_string_for_int_column_is_converted()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("Entity", typeof(string)));
        rows.Rows.Add("3110");

        var result = Fit(rows, Column(AssociationsAppTables.Expenses, "Entity", "int", nullable: false));

        var fitted = result.Tables[AssociationsAppTables.Expenses];
        fitted.Columns["Entity"]!.DataType.Should().Be(typeof(int));
        fitted.Rows[0]["Entity"].Should().Be(3110);
    }

    [Fact]
    public void Null_in_not_null_column_fails()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("ExpenseID", typeof(int)), ("Entity", typeof(string)));
        rows.Rows.Add(4242, DBNull.Value);

        var act = () => Fit(
            rows,
            Column(AssociationsAppTables.Expenses, "ExpenseID", "int", nullable: false),
            Column(AssociationsAppTables.Expenses, "Entity", "int", nullable: false));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("AllAE_Expenses", "Entity", "4242");
    }

    [Fact]
    public void Amounts_round_to_target_scale()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("Expenses", typeof(decimal)));
        rows.Rows.Add(10.005m);
        rows.Rows.Add(-10.005m);

        var result = Fit(rows, Column(AssociationsAppTables.Expenses, "Expenses", "decimal", precision: 16, scale: 2));

        var fitted = result.Tables[AssociationsAppTables.Expenses];
        fitted.Rows[0]["Expenses"].Should().Be(10.01m);
        fitted.Rows[1]["Expenses"].Should().Be(-10.01m);
        result.Truncations.Should().BeEmpty();
    }

    [Fact]
    public void Amount_out_of_range_fails()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("Expenses", typeof(decimal)));
        rows.Rows.Add(1000m);

        var act = () => Fit(rows, Column(AssociationsAppTables.Expenses, "Expenses", "decimal", precision: 5, scale: 2));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("AllAE_Expenses", "Expenses", "1000");
    }

    [Fact]
    public void Decimal_becomes_double_for_float_columns()
    {
        var rows = Table(AssociationsAppTables.Associations, ("Expenses", typeof(decimal)));
        rows.Rows.Add(12.3456m);

        var result = Fit(rows, Column(AssociationsAppTables.Associations, "Expenses", "float"));

        var fitted = result.Tables[AssociationsAppTables.Associations];
        fitted.Columns["Expenses"]!.DataType.Should().Be(typeof(double));
        fitted.Rows[0]["Expenses"].Should().Be(12.3456d);
    }

    [Fact]
    public void Flags_and_dates_take_the_target_type()
    {
        var rows = Table(
            AssociationsAppTables.Expenses,
            ("isAssociated", typeof(byte)), ("Is204", typeof(bool)), ("BeginDate", typeof(DateTime)));
        rows.Rows.Add((byte)1, true, new DateTime(2024, 1, 1));

        var result = Fit(
            rows,
            Column(AssociationsAppTables.Expenses, "isAssociated", "tinyint"),
            Column(AssociationsAppTables.Expenses, "Is204", "bit"),
            Column(AssociationsAppTables.Expenses, "BeginDate", "datetime2"));

        var row = result.Tables[AssociationsAppTables.Expenses].Rows[0];
        row["isAssociated"].Should().Be((byte)1);
        row["Is204"].Should().Be(true);
        row["BeginDate"].Should().Be(new DateTime(2024, 1, 1));
    }

    [Fact]
    public void Missing_target_column_fails()
    {
        var rows = Table(AssociationsAppTables.Project, ("NotThere", typeof(string)));
        rows.Rows.Add("x");

        var act = () => Fit(rows, Column(AssociationsAppTables.Project, "Title", "varchar", maxLength: 10));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("Project", "NotThere");
    }

    [Fact]
    public void Target_column_names_match_without_regard_to_case()
    {
        var rows = Table(AssociationsAppTables.Associations, ("ExpenseId", typeof(int)));
        rows.Rows.Add(1);

        var result = Fit(rows, Column(AssociationsAppTables.Associations, "ExpenseID", "int", nullable: false));

        // The fitted column takes donbot's spelling.
        result.Tables[AssociationsAppTables.Associations].Columns[0].ColumnName.Should().Be("ExpenseID");
    }

    [Fact]
    public void Writing_an_identity_column_fails()
    {
        var rows = Table(AssociationsAppTables.Project, ("idProject", typeof(int)));
        rows.Rows.Add(1);

        var act = () => Fit(rows, Column(AssociationsAppTables.Project, "idProject", "int", identity: true));

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().ContainAll("Project", "idProject", "identity");
    }

    [Fact]
    public void Empty_tables_fit_without_error()
    {
        var rows = Table(AssociationsAppTables.Associations, ("ExpenseID", typeof(int)), ("Expenses", typeof(decimal)));

        var result = Fit(
            rows,
            Column(AssociationsAppTables.Associations, "ExpenseID", "int", nullable: false),
            Column(AssociationsAppTables.Associations, "Expenses", "float"));

        result.Tables[AssociationsAppTables.Associations].Rows.Count.Should().Be(0);
        result.Tables[AssociationsAppTables.Associations].Columns.Count.Should().Be(2);
    }

    [Fact]
    public void Blank_and_null_text_pass_through()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("Project", typeof(string)), ("Project_Description", typeof(string)));
        rows.Rows.Add(DBNull.Value, "");

        var result = Fit(
            rows,
            Column(AssociationsAppTables.Expenses, "Project", "varchar", maxLength: 10),
            Column(AssociationsAppTables.Expenses, "Project_Description", "varchar", maxLength: 255));

        var row = result.Tables[AssociationsAppTables.Expenses].Rows[0];
        row["Project"].Should().Be(DBNull.Value);
        row["Project_Description"].Should().Be("");
    }

    [Fact]
    public void Target_columns_the_app_does_not_write_are_ignored()
    {
        var rows = Table(AssociationsAppTables.Expenses, ("Fund", typeof(string)));
        rows.Rows.Add("13U02");

        var result = Fit(
            rows,
            Column(AssociationsAppTables.Expenses, "Fund", "varchar", maxLength: 5),
            Column(AssociationsAppTables.Expenses, "Staff_Grp_Cd", "varchar", maxLength: 16));

        result.Tables[AssociationsAppTables.Expenses].Columns.Count.Should().Be(1);
    }

    private static FitResult Fit(DataTable rows, params TargetColumn[] columns) =>
        ValueFitter.Fit(new Dictionary<string, DataTable> { [rows.TableName] = rows }, columns);

    private static DataTable Table(string name, params (string Name, Type Type)[] columns)
    {
        var table = new DataTable(name);
        foreach (var column in columns)
        {
            table.Columns.Add(column.Name, column.Type);
        }

        return table;
    }

    private static TargetColumn Column(
        string table,
        string name,
        string sqlType,
        int? maxLength = null,
        byte? precision = null,
        byte? scale = null,
        bool nullable = true,
        bool identity = false) =>
        new(table, name, sqlType, maxLength, precision, scale, nullable, identity);
}
