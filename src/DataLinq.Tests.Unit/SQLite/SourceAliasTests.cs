using System.Linq;
using System.Threading.Tasks;
using DataLinq.Attributes;
using DataLinq.Instances;
using DataLinq.Interfaces;
using DataLinq.Mutation;
using DataLinq.Testing;
using Microsoft.Data.Sqlite;
using Text = System.String;
using I = System.Int32;
using S = DataLinq.Tests.Unit.SQLite.Aliases.Customer;
using Key = DataLinq.Tests.Unit.SQLite.Aliases.CustomerId;
using Parent = DataLinq.Tests.Unit.SQLite.Aliases.Customer;
using Children = DataLinq.Instances.IImmutableRelation<DataLinq.Tests.Unit.SQLite.Aliases.Order>;
using Child = DataLinq.Tests.Unit.SQLite.Aliases.Order;

namespace DataLinq.Tests.Unit.SQLite.Aliases;

public sealed class SourceAliasTests
{
    [Test]
    public async Task AliasedDefaultsAgreeInMutableModelsMetadataAndSqlite()
    {
        using var fixture = SqliteTestDatabase<AliasDb>.Create();
        var properties = fixture.Database.Provider.Metadata.GetTableModel(typeof(AliasDefaults)).Model.ValueProperties;
        var cast = properties["Aliased"].GetDefaultAttribute()!;
        var name = properties["AliasName"].GetDefaultAttribute()!;
        await Assert.That(cast.Value).IsEqualTo(1);
        await Assert.That(cast.CodeExpression).IsEqualTo("(I)1");
        await Assert.That(name.Value).IsEqualTo("S");
        await Assert.That(name.CodeExpression).IsEqualTo("nameof(S)");

        var mutable = new MutableAliasDefaults { Id = 1 };
        await Assert.That(mutable.Aliased).IsEqualTo(1);
        await Assert.That(mutable.Direct).IsEqualTo(mutable.Aliased);
        await Assert.That(mutable.AliasName).IsEqualTo("S");
        await Assert.That(mutable.Conditional).IsEqualTo(1);
        await Assert.That(properties["Conditional"].GetDefaultAttribute()!.Value).IsEqualTo(mutable.Conditional);

        using var connection = new SqliteConnection(fixture.Database.Provider.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_schema WHERE name = 'alias_defaults'";
        var ddl = (string)command.ExecuteScalar()!;
        await Assert.That(ddl).Contains("DEFAULT 1");
        await Assert.That(ddl).Contains("DEFAULT 'S'");
        command.CommandText = "INSERT INTO alias_defaults (id) VALUES (1)";
        command.ExecuteNonQuery();
        var persisted = fixture.Query().Defaults.Single();
        await Assert.That(persisted.Aliased).IsEqualTo(mutable.Aliased);
        await Assert.That(persisted.Direct).IsEqualTo(mutable.Direct);
        await Assert.That(persisted.AliasName).IsEqualTo(mutable.AliasName);
        await Assert.That(persisted.Conditional).IsEqualTo(mutable.Conditional);
    }

    [Test]
    public async Task DisabledAnnotationsAndBinaryCopiesUseGeneratedMetadata()
    {
        using var fixture = SqliteTestDatabase<AliasDb>.Create();
        using var connection = new SqliteConnection(fixture.Database.Provider.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO payloads (id, name, aliased, direct) VALUES
                (1, NULL, X'040506', X'040506'), (2, 'Ada', X'040506', X'040506');
            """;
        command.ExecuteNonQuery();

        var properties = fixture.Database.Provider.Metadata.GetTableModel(typeof(Payload)).Model.ValueProperties;
        await Assert.That(properties["Name"].CsType.Type).IsEqualTo(typeof(string));
        await Assert.That(properties["Name"].CsNullable).IsTrue();
        await Assert.That(properties["Aliased"].CsType).IsEqualTo(properties["Direct"].CsType);
        await Assert.That(properties["Aliased"].CsType.Type).IsEqualTo(typeof(byte[]));
        var rows = fixture.Query().Payloads.OrderBy(row => row.Id).ToArray();
        await Assert.That(rows[0].Name).IsNull();
        await Assert.That(rows[1].Name).IsEqualTo("Ada");

        var row = rows[0];
        row.Aliased[0] = 99;
        row.Direct[0] = 99;
        await Assert.That(row.Aliased).IsEquivalentTo(new byte[] { 4, 5, 6 });
        await Assert.That(row.Direct).IsEquivalentTo(new byte[] { 4, 5, 6 });
    }

    [Test]
    public async Task ConvertedKeysAndAliasedNavigationsRoundTrip()
    {
        using var fixture = SqliteTestDatabase<AliasDb>.Create();
        var metadata = fixture.Database.Provider.Metadata;
        var customer = metadata.GetTableModel(typeof(Customer)).Model;
        var order = metadata.GetTableModel(typeof(Order)).Model;
        var mapping = customer.ValueProperties["Id"].Column.ScalarMapping;
        await Assert.That(mapping.ModelClrType).IsEqualTo(typeof(CustomerId));
        await Assert.That(mapping.ProviderClrType).IsEqualTo(typeof(int));
        await Assert.That(mapping.ConverterClrType).IsEqualTo(typeof(CustomerIdConverter));
        await Assert.That(customer.RelationProperties["Orders"].CsType.Name).IsEqualTo("IImmutableRelation<Order>");
        await Assert.That(order.RelationProperties["Customer"].CsType.Name).IsEqualTo("Customer");
        await Assert.That(order.RelationProperties["Customer"].CsNullable).IsTrue();

        var id = new CustomerId(42);
        fixture.Seed(session =>
        {
            session.Insert(new MutableCustomer { Id = id });
            session.Insert(new MutableOrder { Id = 1, CustomerId = id, DirectId = id });
            session.Insert(new MutableOrder { Id = 2 });
        });
        fixture.Database.Provider.State.ClearCache();
        var parent = Customer.Get(id, fixture.Database)!;
        await Assert.That(parent.Id).IsEqualTo(id);
        var child = parent.Orders.Single();
        await Assert.That(child.Id).IsEqualTo(1);
        await Assert.That(child.Customer!.Id).IsEqualTo(id);
        await Assert.That(parent.DirectOrders.Single().Id).IsEqualTo(child.Id);
        ValueTask<Customer?> reference = child.CustomerAsync();
        await Assert.That((await reference)!.Id).IsEqualTo(id);
        await Assert.That((await parent.Orders.SingleAsync()).Id).IsEqualTo(child.Id);
        var missing = Order.Get(2, fixture.Database)!;
        await Assert.That(missing.Customer).IsNull();
        await Assert.That(missing.Direct).IsNull();
        await Assert.That(await missing.CustomerAsync()).IsNull();
        await Assert.That(await missing.DirectAsync()).IsNull();
    }
}

public readonly record struct CustomerId(int Value);

public sealed class CustomerIdConverter : DataLinqScalarConverter<CustomerId, int>
{
    public override int ToProvider(CustomerId value, in ScalarConversionContext context) => value.Value;
    public override CustomerId FromProvider(int value, in ScalarConversionContext context) => new(value);
}

[Database("aliases")]
public partial class AliasDb(DataSourceAccess source) : IDatabaseModel<AliasDb>
{
    public DbRead<AliasDefaults> Defaults { get; } = new(source);
    public DbRead<Payload> Payloads { get; } = new(source);
    public DbRead<Customer> Customers { get; } = new(source);
    public DbRead<Order> Orders { get; } = new(source);
}

[Table("alias_defaults")]
public abstract partial class AliasDefaults(IRowData row, IDataSourceAccess source)
    : Immutable<AliasDefaults, AliasDb>(row, source), ITableModel<AliasDb>
{
    [PrimaryKey, Column("id")] public abstract int Id { get; }
    [Column("aliased"), Default((I)1)] public abstract int Aliased { get; }
    [Column("direct"), Default((int)1)] public abstract int Direct { get; }
    [Column("alias_name"), Default(nameof(S))] public abstract string AliasName { get; }
    [Column("conditional"), Default(nameof(S) == "S" ? (I)1 : 2)] public abstract int Conditional { get; }
}

#nullable disable
[Table("payloads")]
public abstract partial class Payload(IRowData row, IDataSourceAccess source)
    : Immutable<Payload, AliasDb>(row, source), ITableModel<AliasDb>
{
    [PrimaryKey, Column("id")] public abstract int Id { get; }
    [Nullable, Column("name")] public abstract Text Name { get; }
    [Column("aliased")] public abstract AliasBinaryField Aliased { get; }
    [Column("direct")] public abstract byte[] Direct { get; }
}
#nullable restore

[Table("customers")]
public abstract partial class Customer(IRowData row, IDataSourceAccess source)
    : Immutable<Customer, AliasDb>(row, source), ITableModel<AliasDb>
{
    [PrimaryKey, Column("id"), ScalarConverter(typeof(CustomerIdConverter))]
    public abstract Key Id { get; }

    [Relation("orders", "customer_id", "FK_customer")] public abstract Children Orders { get; }
    [Relation("orders", "direct_id", "FK_direct")] public abstract IImmutableRelation<Child> DirectOrders { get; }
}

[Table("orders")]
public abstract partial class Order(IRowData row, IDataSourceAccess source)
    : Immutable<Order, AliasDb>(row, source), ITableModel<AliasDb>
{
    [PrimaryKey, Column("id")] public abstract int Id { get; }
    [Nullable, Column("customer_id"), ScalarConverter(typeof(CustomerIdConverter)), ForeignKey("customers", "id", "FK_customer")]
    public abstract Key? CustomerId { get; }
    [Nullable, Column("direct_id"), ScalarConverter(typeof(CustomerIdConverter)), ForeignKey("customers", "id", "FK_direct")]
    public abstract CustomerId? DirectId { get; }
    [Relation("customers", "id", "FK_customer")] public abstract Parent? Customer { get; }
    [Relation("customers", "id", "FK_direct")] public abstract Customer? Direct { get; }
}
