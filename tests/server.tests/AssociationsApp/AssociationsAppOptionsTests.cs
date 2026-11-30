using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Server.AssociationsApp;

namespace Server.Tests.AssociationsApp;

public class AssociationsAppOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Validate_requires_a_database(string? database)
    {
        var options = new AssociationsAppOptions { Database = database, LinkedServer = "CAES-DONBOT" };

        var act = options.Validate;

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().Contain("AssociationsApp:Database");
    }

    [Theory]
    [InlineData("ad419; DROP")]
    [InlineData("a]b")]
    [InlineData("a'b")]
    public void Validate_rejects_a_database_that_is_not_a_plain_name(string database)
    {
        var options = new AssociationsAppOptions { Database = database };

        var act = options.Validate;

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().Contain("AssociationsApp:Database");
    }

    [Theory]
    [InlineData("a]b")]
    [InlineData("CAES DONBOT")]
    public void Validate_rejects_a_linked_server_that_is_not_a_plain_name(string linkedServer)
    {
        var options = new AssociationsAppOptions { Database = "ad419_rmtest", LinkedServer = linkedServer };

        var act = options.Validate;

        act.Should().Throw<AssociationsAppWriteException>()
            .Which.Message.Should().Contain("AssociationsApp:LinkedServer");
    }

    [Fact]
    public void Connection_is_the_explicit_one_when_set()
    {
        var options = new AssociationsAppOptions { ConnectionString = "Server=explicit", LinkedServer = "CAES-DONBOT" };

        options.ResolveConnectionString(Configuration()).Should().Be("Server=explicit");
    }

    [Fact]
    public void Connection_is_the_datamart_server_when_a_linked_server_is_named()
    {
        var options = new AssociationsAppOptions { LinkedServer = "CAES-DONBOT" };

        options.ResolveConnectionString(Configuration()).Should().Be("Server=roberto");
    }

    [Fact]
    public void Connection_is_the_data_database_server_when_no_linked_server_is_named()
    {
        // No linked server means the Associations app database sits beside
        // the data database: local development, or a future move to donbot.
        var options = new AssociationsAppOptions();

        options.ResolveConnectionString(Configuration()).Should().Be("Server=data");
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DATAMART_CONNECTION"] = "Server=roberto",
                ["DATA_DB_CONNECTION"] = "Server=data",
                ["DB_CONNECTION"] = "Server=app",
            })
            .Build();

    [Theory]
    [InlineData("CAES-DONBOT")]
    [InlineData(null)]
    [InlineData("")]
    public void Validate_accepts_plain_names_and_no_linked_server(string? linkedServer)
    {
        var options = new AssociationsAppOptions { Database = "ad419_rmtest", LinkedServer = linkedServer };

        var act = options.Validate;

        act.Should().NotThrow();
    }
}
