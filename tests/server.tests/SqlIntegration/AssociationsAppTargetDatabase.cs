using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Server.AssociationsApp;

namespace Server.Tests.SqlIntegration;

/// <summary>
/// A stand-in for the Associations app database on donbot: a fresh database
/// on the test container holding the tables from
/// database/donbot/associations-app-tables.sql.
/// </summary>
internal static partial class AssociationsAppTargetDatabase
{
    public static async Task<AssociationsAppOptions> CreateAsync(SqlServerDataDbFixture fixture)
    {
        var database = $"AssociationsApp_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" };

        await using (var connection = new SqlConnection(master.ConnectionString))
        {
            await connection.OpenAsync();
            await connection.ExecuteAsync($"CREATE DATABASE [{database}];");
        }

        var target = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = database };
        await using (var connection = new SqlConnection(target.ConnectionString))
        {
            await connection.OpenAsync();
            var script = await File.ReadAllTextAsync(ResolveTablesScript());
            foreach (var batch in GoSeparator().Split(script))
            {
                if (!string.IsNullOrWhiteSpace(batch))
                {
                    await connection.ExecuteAsync(batch);
                }
            }
        }

        // The store connects to another database on the server, as the app
        // connects to the datamart server and names the target database.
        return new AssociationsAppOptions
        {
            ConnectionString = master.ConnectionString,
            Database = database,
            LinkedServer = null,
        };
    }

    public static SqlConnection Open(AssociationsAppOptions options) =>
        new(new SqlConnectionStringBuilder(options.ConnectionString) { InitialCatalog = options.Database }.ConnectionString);

    private static string ResolveTablesScript()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "database", "donbot", "associations-app-tables.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("database/donbot/associations-app-tables.sql was not found.");
    }

    [GeneratedRegex(@"^\s*go\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex GoSeparator();
}
