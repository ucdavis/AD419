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
    // A linked server on the test container that points back at itself. The
    // store then runs every batch through EXEC (...) AT, as it does against
    // donbot. Nothing in the write uses a distributed transaction, which a
    // loopback linked server could not take part in.
    public const string LoopbackLinkedServer = "AD419_LOOPBACK";

    public static async Task<AssociationsAppOptions> CreateAsync(SqlServerDataDbFixture fixture, bool linked = false)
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
            LinkedServer = linked ? await EnsureLoopbackAsync(master) : null,
        };
    }

    private static async Task<string> EnsureLoopbackAsync(SqlConnectionStringBuilder master)
    {
        await using var connection = new SqlConnection(master.ConnectionString);
        await connection.OpenAsync();
        // The app lock makes this safe when several tests ask at once.
        await connection.ExecuteAsync(
            $"""
            EXEC sp_getapplock @Resource = N'{LoopbackLinkedServer}', @LockMode = N'Exclusive', @LockOwner = N'Session';
            IF NOT EXISTS (SELECT 1 FROM sys.servers WHERE [name] = N'{LoopbackLinkedServer}')
            BEGIN
                EXEC sp_addlinkedserver @server = N'{LoopbackLinkedServer}', @srvproduct = N'', @provider = N'MSOLEDBSQL',
                    @datasrc = N'localhost', @provstr = N'Encrypt=no;TrustServerCertificate=yes;';
                EXEC sp_serveroption N'{LoopbackLinkedServer}', N'rpc out', N'true';
                EXEC sp_addlinkedsrvlogin @rmtsrvname = N'{LoopbackLinkedServer}', @useself = N'false', @locallogin = NULL,
                    @rmtuser = @user, @rmtpassword = @password;
            END;
            EXEC sp_releaseapplock @Resource = N'{LoopbackLinkedServer}', @LockOwner = N'Session';
            """,
            new { user = master.UserID, password = master.Password });
        return LoopbackLinkedServer;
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
