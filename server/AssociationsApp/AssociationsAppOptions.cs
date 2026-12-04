using System.Text.RegularExpressions;
using Server.Core.Data;

namespace Server.AssociationsApp;

/// <summary>
/// Where the Associations app (AD419 Next) database lives. In deployed
/// environments it is on CAES-DONBOT, reached through a linked server on the
/// datamart server.
/// </summary>
public sealed partial class AssociationsAppOptions
{
    public const string SectionName = "AssociationsApp";

    /// <summary>
    /// Linked server name on the server the connection string points at.
    /// Empty when the database is on that server itself (local development,
    /// tests).
    /// </summary>
    public string? LinkedServer { get; set; }

    /// <summary>
    /// Target database name. Required, with no default, so an environment
    /// cannot write to the production database by accident.
    /// </summary>
    public string? Database { get; set; }

    /// <summary>Optional. See <see cref="ResolveConnectionString"/> for what is used without it.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// With a linked server named, the server that has it: the datamart
    /// server. With none, the Associations app database sits beside the data
    /// database (local development, or a future move of the data database to
    /// donbot), so the data database's server is used.
    /// </summary>
    public string ResolveConnectionString(IConfiguration configuration)
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            return ConnectionString;
        }

        if (!string.IsNullOrEmpty(LinkedServer))
        {
            return DatamartConnection.Resolve(configuration);
        }

        var appConnection = configuration["DB_CONNECTION"] ?? configuration.GetConnectionString("DefaultConnection");
        return DataDbConnection.Resolve(configuration, appConnection);
    }

    /// <summary>
    /// The names are placed into SQL text (bracket quoted), so they must be
    /// plain identifiers.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Database))
        {
            throw new AssociationsAppWriteException(
                $"The Associations app database is not configured. Set {SectionName}:{nameof(Database)}.");
        }

        if (!PlainName().IsMatch(Database))
        {
            throw new AssociationsAppWriteException(
                $"{SectionName}:{nameof(Database)} must contain only letters, digits, underscores and hyphens.");
        }

        if (!string.IsNullOrEmpty(LinkedServer) && !PlainName().IsMatch(LinkedServer))
        {
            throw new AssociationsAppWriteException(
                $"{SectionName}:{nameof(LinkedServer)} must contain only letters, digits, underscores and hyphens.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex PlainName();
}
