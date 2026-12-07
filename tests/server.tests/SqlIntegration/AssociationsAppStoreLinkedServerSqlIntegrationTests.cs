namespace Server.Tests.SqlIntegration;

/// <summary>
/// Runs every store test through a linked server, the way the app reaches
/// donbot. The linked server points back at the test container.
/// </summary>
[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class AssociationsAppStoreLinkedServerSqlIntegrationTests(SqlServerDataDbFixture fixture)
    : AssociationsAppStoreSqlIntegrationTests(fixture)
{
    protected override bool Linked => true;
}
