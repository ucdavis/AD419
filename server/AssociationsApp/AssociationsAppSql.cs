using System.Globalization;
using System.Text;

namespace Server.AssociationsApp;

/// <summary>
/// Builds the SQL the write sends to the Associations app database. Every
/// batch names its objects with three parts, so it runs the same whether it
/// is executed directly or handed to donbot through the linked server.
///
/// Only names checked by <see cref="AssociationsAppOptions.Validate"/>, the
/// fixed table names and catalog column names (bracket quoted), and numbers
/// formatted from int and decimal are placed into the text.
/// </summary>
public static class AssociationsAppSql
{
    // THROW number used for every failed check. The store turns it into a
    // message for the user.
    public const int CheckFailedErrorNumber = 50000;

    /// <summary>
    /// With a linked server, the whole batch is handed over to run there. A
    /// transaction inside it starts and ends on that server, so it stays a
    /// local transaction and never needs MSDTC.
    /// </summary>
    public static string ForServer(string batch, string? linkedServer)
    {
        if (string.IsNullOrEmpty(linkedServer))
        {
            return batch;
        }

        return $"EXEC (N'{batch.Replace("'", "''")}') AT [{linkedServer}];";
    }

    public static string DatabaseExistsQuery(string database) =>
        $"SELECT CASE WHEN DB_ID(N'{database}') IS NULL THEN 0 ELSE 1 END;";

    public static string TargetColumnsQuery(string database)
    {
        var tables = AssociationsAppTables.InsertOrder.Append(AssociationsAppTables.CurrentFiscalYear);
        var names = string.Join(", ", tables.Select(table => $"N'{table}'"));
        return $"""
            SELECT t.[name] AS [TableName], c.[name] AS [ColumnName], ty.[name] AS [TypeName],
                   CAST(c.[max_length] AS INT) AS [MaxLength], c.[precision] AS [Precision], c.[scale] AS [Scale],
                   c.[is_nullable] AS [IsNullable], c.[is_identity] AS [IsIdentity]
            FROM [{database}].sys.tables t
            JOIN [{database}].sys.schemas s ON s.[schema_id] = t.[schema_id]
            JOIN [{database}].sys.columns c ON c.[object_id] = t.[object_id]
            JOIN [{database}].sys.types ty ON ty.[user_type_id] = c.[system_type_id] AND ty.[system_type_id] = c.[system_type_id]
            WHERE s.[name] = N'dbo' AND t.[name] IN ({names})
            ORDER BY t.[name], c.[column_id];
            """;
    }

    /// <summary>Associations on expenses people can edit in the Associations app.</summary>
    public static string CountManualAssociationsQuery(string database) =>
        $"""
        SELECT COUNT(*)
        FROM {Table(database, AssociationsAppTables.Associations)} a
        WHERE EXISTS (
            SELECT 1 FROM {Table(database, AssociationsAppTables.Expenses)} e
            WHERE e.[ExpenseID] = a.[ExpenseID] AND e.[isAssociable] = 1);
        """;

    /// <summary>
    /// Empty copies of the target tables, replacing any left by a failed
    /// attempt. SELECT INTO gives them the target's exact column types.
    /// </summary>
    public static string CreateLoadTablesBatch(string database)
    {
        var sql = new StringBuilder();
        foreach (var table in AssociationsAppTables.InsertOrder)
        {
            var load = LoadTable(database, table);
            sql.AppendLine($"IF OBJECT_ID(N'{load}', N'U') IS NOT NULL DROP TABLE {load};");
            sql.AppendLine($"SELECT TOP 0 * INTO {load} FROM {Table(database, table)};");
        }

        return sql.ToString();
    }

    public static string DropLoadTablesBatch(string database)
    {
        var sql = new StringBuilder();
        foreach (var table in AssociationsAppTables.InsertOrder)
        {
            var load = LoadTable(database, table);
            sql.AppendLine($"IF OBJECT_ID(N'{load}', N'U') IS NOT NULL DROP TABLE {load};");
        }

        return sql.ToString();
    }

    /// <summary>
    /// Replaces the live rows with the loaded ones and checks the result, in
    /// one transaction. Any failed check throws, and XACT_ABORT rolls
    /// everything back, including the fiscal year.
    /// </summary>
    public static string SwapBatch(string database, SwapExpectations expected, IReadOnlyList<TargetColumn> columns)
    {
        var year = Number(expected.FiscalYear);
        var orgR = Table(database, AssociationsAppTables.OrgRFinancialDepartment);
        var project = Table(database, AssociationsAppTables.Project);
        var projXOrgR = Table(database, AssociationsAppTables.ProjXOrgR);
        var expenses = Table(database, AssociationsAppTables.Expenses);
        var associations = Table(database, AssociationsAppTables.Associations);

        var sql = new StringBuilder();
        sql.AppendLine("SET XACT_ABORT ON;");
        sql.AppendLine("BEGIN TRAN;");
        sql.AppendLine("DECLARE @m NVARCHAR(2048), @n BIGINT, @d DECIMAL(38, 6), @f FLOAT;");

        // The year the Associations app works in. Set first, where last
        // year's process started.
        sql.AppendLine($"UPDATE {Table(database, AssociationsAppTables.CurrentFiscalYear)} SET [FiscalYear] = {year};");
        sql.AppendLine("SET @n = @@ROWCOUNT;");
        sql.AppendLine(
            "IF @n <> 1 BEGIN SET @m = CONCAT(N'CurrentFiscalYear must hold exactly one row, found ', @n, N'.'); " +
            $"THROW {CheckFailedErrorNumber}, @m, 1; END;");

        sql.AppendLine($"DELETE FROM {associations};");
        sql.AppendLine($"DELETE FROM {expenses};");
        sql.AppendLine($"DELETE FROM {projXOrgR};");
        sql.AppendLine($"DELETE FROM {project};");
        sql.AppendLine($"DELETE FROM {orgR} WHERE [FiscalYear] = {year};");

        foreach (var table in AssociationsAppTables.InsertOrder)
        {
            var names = string.Join(
                ", ",
                columns
                    .Where(column => string.Equals(column.Table, table, StringComparison.OrdinalIgnoreCase) && !column.IsIdentity)
                    .Select(column => $"[{column.Name}]"));
            sql.AppendLine(
                $"INSERT INTO {Table(database, table)} ({names}) SELECT {names} FROM {LoadTable(database, table)};");
        }

        foreach (var table in AssociationsAppTables.InsertOrder)
        {
            var filter = table == AssociationsAppTables.OrgRFinancialDepartment
                ? $" WHERE [FiscalYear] = {year}"
                : string.Empty;
            sql.AppendLine($"SET @n = (SELECT COUNT_BIG(*) FROM {Table(database, table)}{filter});");
            sql.AppendLine(CountCheck($"Row count mismatch for {table}", expected.RowCounts[table]));
        }

        AppendTotalCheck(sql, database, columns, AssociationsAppTables.Expenses, "Expenses", expected.ExpenseTotal, 0.00005m);
        AppendTotalCheck(sql, database, columns, AssociationsAppTables.Expenses, "FTE", expected.ExpenseFteTotal, 0.0000005m);
        AppendTotalCheck(sql, database, columns, AssociationsAppTables.Associations, "Expenses", expected.AssociationTotal, 0.00005m);
        AppendTotalCheck(sql, database, columns, AssociationsAppTables.Associations, "FTE", expected.AssociationFteTotal, 0.0000005m);

        // Auto-associated expenses count in totals but must not be editable.
        sql.AppendLine(
            $"SET @n = (SELECT COUNT_BIG(*) FROM {expenses} e WHERE EXISTS (SELECT 1 FROM {associations} a WHERE a.[ExpenseID] = e.[ExpenseID]) " +
            "AND (ISNULL(e.[isAssociated], 0) <> 1 OR ISNULL(e.[isAssociable], 1) <> 0));");
        sql.AppendLine(CountCheck("Auto-associated expenses that are not flagged isAssociated 1 and isAssociable 0", 0));
        sql.AppendLine(
            $"SET @n = (SELECT COUNT_BIG(*) FROM {expenses} e WHERE e.[isAssociated] = 1 " +
            $"AND NOT EXISTS (SELECT 1 FROM {associations} a WHERE a.[ExpenseID] = e.[ExpenseID]));");
        sql.AppendLine(CountCheck("Expenses flagged isAssociated with no association", 0));
        // Associate Deans (title code 1010) always report under ADNO.
        sql.AppendLine(
            $"SET @n = (SELECT COUNT_BIG(*) FROM {expenses} e WHERE e.[TitleCd] = '1010' AND ISNULL(e.[OrgR], '') <> 'ADNO');");
        sql.AppendLine(CountCheck("Title code 1010 expenses with an OrgR other than ADNO", 0));

        sql.AppendLine("COMMIT;");
        return sql.ToString();
    }

    /// <summary>Column definition text for a temp table that mirrors a target column.</summary>
    public static string ColumnDefinition(TargetColumn column)
    {
        var type = column.SqlType.ToLowerInvariant();
        switch (type)
        {
            case "char":
            case "varchar":
            case "nchar":
            case "nvarchar":
                var length = column.MaxLength is null ? "max" : Number(column.MaxLength.Value);
                return $"[{column.Name}] {type}({length}) NULL";
            case "decimal":
            case "numeric":
                return $"[{column.Name}] {type}({Number(column.Precision ?? 18)}, {Number(column.Scale ?? 0)}) NULL";
            default:
                return $"[{column.Name}] {type} NULL";
        }
    }

    public static string Table(string database, string table) => $"[{database}].[dbo].[{table}]";

    public static string LoadTable(string database, string table) =>
        Table(database, AssociationsAppTables.LoadName(table));

    private static void AppendTotalCheck(
        StringBuilder sql,
        string database,
        IReadOnlyList<TargetColumn> columns,
        string table,
        string column,
        decimal expected,
        decimal floatTolerance)
    {
        var target = columns.FirstOrDefault(candidate =>
            string.Equals(candidate.Table, table, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.Name, column, StringComparison.OrdinalIgnoreCase));
        var label = $"{column} total mismatch for {table}";
        var isFloat = target is not null
            && (string.Equals(target.SqlType, "float", StringComparison.OrdinalIgnoreCase)
                || string.Equals(target.SqlType, "real", StringComparison.OrdinalIgnoreCase));

        if (isFloat)
        {
            // Float sums cannot be compared exactly; within half a unit of
            // the last place we keep is the same number once rounded.
            sql.AppendLine($"SET @f = (SELECT ISNULL(SUM(CAST([{column}] AS FLOAT)), 0) FROM {Table(database, table)});");
            sql.AppendLine(
                $"IF ABS(@f - {Number(expected)}) >= {Number(floatTolerance)} BEGIN " +
                $"SET @m = CONCAT(N'{label}: expected {Number(expected)}, found ', CONVERT(NVARCHAR(40), CAST(@f AS DECIMAL(38, 6))), N'.'); " +
                $"THROW {CheckFailedErrorNumber}, @m, 1; END;");
            return;
        }

        sql.AppendLine($"SET @d = (SELECT ISNULL(SUM(CAST([{column}] AS DECIMAL(38, 6))), 0) FROM {Table(database, table)});");
        sql.AppendLine(
            $"IF @d <> {Number(expected)} BEGIN " +
            $"SET @m = CONCAT(N'{label}: expected {Number(expected)}, found ', CONVERT(NVARCHAR(40), @d), N'.'); " +
            $"THROW {CheckFailedErrorNumber}, @m, 1; END;");
    }

    private static string CountCheck(string label, int expected) =>
        $"IF @n <> {Number(expected)} BEGIN SET @m = CONCAT(N'{label}: expected {Number(expected)}, found ', @n, N'.'); " +
        $"THROW {CheckFailedErrorNumber}, @m, 1; END;";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
