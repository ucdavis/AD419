using System.Data;
using System.Globalization;

namespace Server.AssociationsApp;

/// <param name="Tables">Rows converted to the donbot column types, keyed by table name.</param>
/// <param name="Truncations">How many values were cut to fit, keyed by "Table.Column".</param>
public sealed record FitResult(
    IReadOnlyDictionary<string, DataTable> Tables,
    IReadOnlyDictionary<string, int> Truncations);

/// <summary>
/// Converts local rows to the column types the Associations app tables really
/// have, before anything is sent. Free text is cut to length, as last year's
/// casts did. Codes, ids and amounts must fit or the write fails, because a
/// shortened code would silently point at the wrong thing.
/// </summary>
public static class ValueFitter
{
    // Descriptive text nobody can edit in this app; too long is not a reason
    // to block the write.
    private static readonly HashSet<string> FreeText = new(StringComparer.OrdinalIgnoreCase)
    {
        "Project.Title",
        "Project.inv1",
        "AllAE_Expenses.Project_Description",
        "AllAE_Expenses.Activity_Description",
        "AllAE_Expenses.Financial_Department_Description",
        "AllAE_Expenses.PI_Name",
        "AllAE_Expenses.Employee_Name",
        "AllAE_Expenses.Title_Code_Name",
    };

    public static FitResult Fit(
        IReadOnlyDictionary<string, DataTable> rows,
        IReadOnlyList<TargetColumn> columns)
    {
        var fitted = new Dictionary<string, DataTable>();
        var truncations = new Dictionary<string, int>();

        foreach (var (table, source) in rows)
        {
            var targets = new List<TargetColumn>();
            var result = new DataTable(table);

            foreach (DataColumn sourceColumn in source.Columns)
            {
                var target = columns.FirstOrDefault(column =>
                    string.Equals(column.Table, table, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(column.Name, sourceColumn.ColumnName, StringComparison.OrdinalIgnoreCase));
                if (target is null)
                {
                    throw new AssociationsAppWriteException(
                        $"The Associations app table {table} has no column named {sourceColumn.ColumnName}.");
                }

                if (target.IsIdentity)
                {
                    throw new AssociationsAppWriteException(
                        $"{table}.{target.Name} is an identity column in the Associations app and cannot be written.");
                }

                targets.Add(target);
                result.Columns.Add(target.Name, ClrType(target));
            }

            foreach (DataRow sourceRow in source.Rows)
            {
                var values = new object[targets.Count];
                for (var i = 0; i < targets.Count; i++)
                {
                    values[i] = FitValue(sourceRow[i], targets[i], sourceRow, truncations);
                }

                result.Rows.Add(values);
            }

            fitted[table] = result;
        }

        return new FitResult(fitted, truncations);
    }

    private static object FitValue(
        object value,
        TargetColumn target,
        DataRow row,
        Dictionary<string, int> truncations)
    {
        if (value is DBNull)
        {
            if (!target.IsNullable)
            {
                throw new AssociationsAppWriteException(
                    $"{target.Table}.{target.Name} cannot be empty in the Associations app, but a row has no value ({RowKey(row)}).");
            }

            return DBNull.Value;
        }

        var clrType = ClrType(target);
        try
        {
            if (clrType == typeof(string))
            {
                return FitText(Convert.ToString(value, CultureInfo.InvariantCulture)!, target, row, truncations);
            }

            if (clrType == typeof(decimal))
            {
                return FitDecimal(Convert.ToDecimal(value, CultureInfo.InvariantCulture), target, row);
            }

            return Convert.ChangeType(value, clrType, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw DoesNotFit(value, target, row, ex);
        }
    }

    private static string FitText(
        string text,
        TargetColumn target,
        DataRow row,
        Dictionary<string, int> truncations)
    {
        if (target.MaxLength is null || text.Length <= target.MaxLength)
        {
            return text;
        }

        var key = $"{target.Table}.{target.Name}";
        if (!FreeText.Contains(key))
        {
            throw DoesNotFit(text, target, row, null);
        }

        truncations[key] = truncations.GetValueOrDefault(key) + 1;
        return text[..target.MaxLength.Value];
    }

    private static decimal FitDecimal(decimal amount, TargetColumn target, DataRow row)
    {
        if (target.Scale is null || target.Precision is null)
        {
            return amount;
        }

        var rounded = Math.Round(amount, target.Scale.Value, MidpointRounding.AwayFromZero);
        var limit = Pow10(target.Precision.Value - target.Scale.Value);
        if (Math.Abs(rounded) >= limit)
        {
            throw DoesNotFit(amount, target, row, null);
        }

        return rounded;
    }

    private static decimal Pow10(int exponent)
    {
        var result = 1m;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10m;
        }

        return result;
    }

    private static Type ClrType(TargetColumn target)
    {
        switch (target.SqlType.ToLowerInvariant())
        {
            case "int":
                return typeof(int);
            case "bigint":
                return typeof(long);
            case "smallint":
                return typeof(short);
            case "tinyint":
                return typeof(byte);
            case "bit":
                return typeof(bool);
            case "decimal":
            case "numeric":
            case "money":
            case "smallmoney":
                return typeof(decimal);
            case "float":
            case "real":
                return typeof(double);
            case "date":
            case "datetime":
            case "datetime2":
            case "smalldatetime":
                return typeof(DateTime);
            case "char":
            case "varchar":
            case "nchar":
            case "nvarchar":
                return typeof(string);
            default:
                throw new AssociationsAppWriteException(
                    $"{target.Table}.{target.Name} has type {target.SqlType} in the Associations app, which this app does not know how to write.");
        }
    }

    private static AssociationsAppWriteException DoesNotFit(
        object value,
        TargetColumn target,
        DataRow row,
        Exception? inner) =>
        new(
            $"{target.Table}.{target.Name}: the value '{Convert.ToString(value, CultureInfo.InvariantCulture)}' " +
            $"does not fit the Associations app column ({Describe(target)}; {RowKey(row)}).",
            inner);

    private static string Describe(TargetColumn target)
    {
        if (target.MaxLength is not null)
        {
            return $"{target.SqlType}({target.MaxLength})";
        }

        if (target.Precision is not null && target.Scale is not null && ClrType(target) == typeof(decimal))
        {
            return $"{target.SqlType}({target.Precision},{target.Scale})";
        }

        return target.SqlType;
    }

    // The first column is each row set's key (ExpenseID, Accession, Entity).
    private static string RowKey(DataRow row)
    {
        var column = row.Table.Columns[0];
        return $"{column.ColumnName} {Convert.ToString(row[0], CultureInfo.InvariantCulture)}";
    }
}
