using System.Data;
using Server.AssociationsApp;

namespace Server.Tests.AssociationsApp;

/// <summary>
/// A small consistent cycle: one mapping, one project, two expenses and one
/// association. Tests change the public tables before the write.
/// </summary>
internal sealed class FakeAssociationsAppSource : IAssociationsAppSource
{
    public FakeAssociationsAppSource()
    {
        OrgR = Table(AssociationsAppTables.OrgRFinancialDepartment,
            ("Entity", typeof(int)), ("OrgR", typeof(string)), ("FiscalYear", typeof(int)), ("AEFinancialdepartment", typeof(string)));
        OrgR.Rows.Add(3110, "AAAA", 0, "ABC001");

        Project = Table(AssociationsAppTables.Project, ("Accession", typeof(string)), ("Title", typeof(string)));
        Project.Rows.Add("1000001", "A title");

        ProjXOrgR = Table(AssociationsAppTables.ProjXOrgR, ("Accession", typeof(string)), ("OrgR", typeof(string)));
        ProjXOrgR.Rows.Add("1000001", "AAAA");

        Expenses = Table(AssociationsAppTables.Expenses,
            ("ExpenseID", typeof(int)), ("Entity", typeof(string)), ("Fund", typeof(string)),
            ("Expenses", typeof(decimal)), ("FTE", typeof(decimal)));
        Expenses.Rows.Add(1, "3110", "13U02", 100.50m, 0.25m);
        Expenses.Rows.Add(2, "3110", "13U02", 50m, 0m);

        Associations = Table(AssociationsAppTables.Associations,
            ("ExpenseID", typeof(int)), ("OrgR", typeof(string)), ("Accession", typeof(string)),
            ("Expenses", typeof(decimal)), ("FTE", typeof(decimal)));
        Associations.Rows.Add(1, "AAAA", "1000001", 100.5m, 0.25m);
    }

    public DataTable OrgR { get; }
    public DataTable Project { get; }
    public DataTable ProjXOrgR { get; }
    public DataTable Expenses { get; }
    public DataTable Associations { get; }
    public List<string> ExcludedAccessions { get; } = [];
    public int? FiscalYearRead { get; private set; }

    public Task<IReadOnlyDictionary<string, DataTable>> ReadAsync(int fiscalYear, CancellationToken cancellationToken)
    {
        FiscalYearRead = fiscalYear;
        foreach (DataRow row in OrgR.Rows)
        {
            row["FiscalYear"] = fiscalYear;
        }

        return Task.FromResult<IReadOnlyDictionary<string, DataTable>>(new Dictionary<string, DataTable>
        {
            [OrgR.TableName] = OrgR,
            [Project.TableName] = Project,
            [ProjXOrgR.TableName] = ProjXOrgR,
            [Expenses.TableName] = Expenses,
            [Associations.TableName] = Associations,
        });
    }

    public Task<IReadOnlyList<string>> ReadExcludedAccessionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(ExcludedAccessions);

    private static DataTable Table(string name, params (string Name, Type Type)[] columns)
    {
        var table = new DataTable(name);
        foreach (var column in columns)
        {
            table.Columns.Add(column.Name, column.Type);
        }

        return table;
    }
}
