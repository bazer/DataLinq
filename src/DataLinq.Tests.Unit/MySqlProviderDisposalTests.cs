using System;
using System.Threading.Tasks;
using DataLinq.Diagnostics;
using DataLinq.Interfaces;
using DataLinq.Metadata;
using DataLinq.MySql;
using DataLinq.TestInfrastructure;
using DataLinq.Tests.Models.Employees;

namespace DataLinq.Tests.Unit;

public sealed class MySqlProviderDisposalTests
{
    [Test]
    public async Task InvalidConnectionString_ReleasesInitializedMetrics()
    {
        IDatabaseProvider? provider = null;
        FixtureCheckDb.Observe.Value = source => provider = source.Provider;
        try
        {
            await Assert.That(() => new MySqlProvider<FixtureCheckDb>("UnknownOption=1")).Throws<ArgumentException>();
            await Assert.That(provider).IsNotNull();
            await Assert.That(DataLinqMetrics.RegisteredTableCount(provider!)).IsNull();
        }
        finally { FixtureCheckDb.Observe.Value = null; }
    }

    [Test]
    public async Task DisposingDatabase_DisposesOwnedMySqlDataSource()
    {
        ProviderRegistration.EnsureRegistered();
        var creator = PluginHook.DatabaseProviders[DatabaseType.MySQL];
        var database = creator.GetDatabaseProvider<EmployeesDb>(
            "Server=127.0.0.1;Port=1;User ID=unused;Password=unused;Pooling=false;Connection Timeout=1",
            "provider_disposal");
        var databaseAccess = database.Provider.DatabaseAccess;

        database.Dispose();
        await Assert.That(DataLinqMetrics.RegisteredTableCount(database.Provider)).IsNull();

        Exception? exception = null;
        try
        {
            databaseAccess.ExecuteScalar("SELECT 1");
        }
        catch (Exception caught)
        {
            exception = caught;
        }

        await Assert.That(exception).IsTypeOf<ObjectDisposedException>();
    }
}
