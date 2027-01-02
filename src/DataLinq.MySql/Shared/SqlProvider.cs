using System;
using System.Data;
using System.Linq;
using System.Text;
using DataLinq.Extensions.Helpers;
using DataLinq.Interfaces;
using DataLinq.Logging;
using DataLinq.Mutation;
using DataLinq.Query;
using MySqlConnector;

namespace DataLinq.MySql;

public class SqlProviderConstants : IDatabaseProviderConstants
{
    public string ParameterSign { get; } = "?";
    public string LastInsertCommand { get; } = "last_insert_id()";
    public string EscapeCharacter { get; } = "`";
    public bool SupportsMultipleDatabases { get; } = true;
    public string DefaultValuesInsertClause { get; } = "() VALUES ()";
}

public abstract partial class SqlProvider<T> : DatabaseProvider<T>, IDisposable
    where T : class, IDatabaseModel<T>
{
    private readonly SqlDataLinqDataWriter dataWriter;
    private readonly MySqlDataSource dataSource;
    private readonly SqlDbAccess dbAccess;
    private readonly SqlFromMetadataFactory sqlFromMetadataFactory;

    public override IDatabaseProviderConstants Constants { get; } = new SqlProviderConstants();
    public override DatabaseAccess DatabaseAccess { get { RootDisposal.EnsureUsable(); return dbAccess; } }

    public SqlProvider(string connectionString, DatabaseType databaseType, DataLinqLoggingConfiguration loggingConfiguration) : this(connectionString, databaseType, loggingConfiguration, null)
    {
    }

    public SqlProvider(string connectionString, DatabaseType databaseType, DataLinqLoggingConfiguration loggingConfiguration, string? databaseName)
        : this(connectionString, databaseType, loggingConfiguration, databaseName, new DataLinqExecutionOptions())
    {
    }

    /// <summary>Constructs a SQL provider with validated, captured execution settings.</summary>
    public SqlProvider(string connectionString, DatabaseType databaseType, DataLinqLoggingConfiguration loggingConfiguration,
        string? databaseName, DataLinqExecutionOptions executionOptions)
        : base(connectionString, databaseType, loggingConfiguration, databaseName, executionOptions)
    {
        try
        {
            var builder = new MySqlConnectionStringBuilder(connectionString);
            if (string.IsNullOrWhiteSpace(databaseName) && !string.IsNullOrWhiteSpace(builder.Database))
                DatabaseName = builder.Database;

            dataSource = new MySqlDataSourceBuilder(builder.ConnectionString)
                .UseLoggerFactory(LoggingConfiguration.LoggerFactory)
                .Build();

            dbAccess = new SqlDbAccess(this, dataSource, LoggingConfiguration, () => RootDisposal.EnsureUsable());
            sqlFromMetadataFactory = SqlFromMetadataFactory.GetFactoryFromDatabaseType(DatabaseType);
            dataWriter = new SqlDataLinqDataWriter(sqlFromMetadataFactory);
        }
        catch (Exception initializationFailure)
        {
            // The base constructor has already registered cache gauges and provider metrics.
            try
            {
                if (dataSource is null) State.Dispose();
                else RootDisposal.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("SQL provider initialization and cleanup both failed.", initializationFailure, cleanupFailure);
            }
            throw;
        }
    }

    public override DatabaseTransaction GetNewDatabaseTransaction(TransactionType type)
    {
        RootDisposal.EnsureUsable();
        return new SqlDatabaseTransaction(this, dataSource, type, DatabaseName, LoggingConfiguration);
    }

    public override DatabaseTransaction AttachDatabaseTransaction(IDbTransaction dbTransaction, TransactionType type)
    {
        RootDisposal.EnsureUsable();
        return new SqlDatabaseTransaction(this, dbTransaction, type, DatabaseName, LoggingConfiguration);
    }

    public override bool DatabaseExists(string? databaseName = null)
    {
        if (databaseName == null && DatabaseName == null)
            throw new ArgumentNullException("DatabaseName not defined");

        using var command = new MySqlCommand(
            "SELECT 1 FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @databaseName LIMIT 1");
        command.Parameters.AddWithValue("@databaseName", NormalizeMetadataSchemaName(databaseName ?? DatabaseName));
        return DatabaseAccess.ExecuteScalar(command) is not null;
    }

    public override bool TableExists(string tableName, string? databaseName = null)
    {
        if (string.IsNullOrEmpty(tableName))
            throw new ArgumentNullException(nameof(tableName));

        if (databaseName == null && DatabaseName == null)
            throw new ArgumentNullException(nameof(databaseName));

        using var command = new MySqlCommand(
            "SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA = @databaseName AND TABLE_NAME = @tableName LIMIT 1");
        var schemaName = NormalizeMetadataSchemaName(databaseName ?? DatabaseName);
        command.Parameters.AddWithValue("@databaseName", schemaName);
        command.Parameters.AddWithValue("@tableName", schemaName == "information_schema" ? tableName.ToUpperInvariant() : tableName);
        return DatabaseAccess.ExecuteScalar(command) is not null;
    }

    // INFORMATION_SCHEMA is a case-insensitive virtual identifier, but current MySQL
    // metadata equality can require its stored lowercase spelling. Ordinary schema
    // names must retain the server's filesystem/lower_case_table_names semantics.
    private static string? NormalizeMetadataSchemaName(string? name) =>
        string.Equals(name, "information_schema", StringComparison.OrdinalIgnoreCase) ? "information_schema" : name;

    public override bool FileOrServerExists()
    {
        try
        {
            return DatabaseAccess.ExecuteScalar<int>("SELECT 1") == 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public override string GetLastIdQuery()
    {
        return "SELECT last_insert_id()";
    }

    public override string GetSqlForFunction(SqlFunctionType functionType, string columnName, object[]? arguments)
    {
        if (SqlFunctionType.StringSubstring == functionType && (arguments == null || arguments.Length != 2))
            throw new ArgumentException("StringSubstring requires two arguments: start index and length.");

        // If columnName already looks like an expression (contains '(' ) then don't quote it again.
        var quotedColumnName = columnName.Contains('(') ||
            columnName.Contains('.') ||
            columnName.Contains(Constants.EscapeCharacter)
            ? columnName
            : $"{Constants.EscapeCharacter}{columnName}{Constants.EscapeCharacter}";

        return functionType switch
        {
            // Date Parts
            SqlFunctionType.DatePartYear => $"YEAR({quotedColumnName})",
            SqlFunctionType.DatePartMonth => $"MONTH({quotedColumnName})",
            SqlFunctionType.DatePartDay => $"DAY({quotedColumnName})",
            SqlFunctionType.DatePartDayOfYear => $"DAYOFYEAR({quotedColumnName})",
            // MySQL's DAYOFWEEK() returns 1=Sun, 2=Mon... C#'s DayOfWeek is 0=Sun, 1=Mon...
            // So we subtract 1 to align them.
            SqlFunctionType.DatePartDayOfWeek => $"(DAYOFWEEK({quotedColumnName}) - 1)",

            // Time Parts
            SqlFunctionType.TimePartHour => $"HOUR({quotedColumnName})",
            SqlFunctionType.TimePartMinute => $"MINUTE({quotedColumnName})",
            SqlFunctionType.TimePartSecond => $"SECOND({quotedColumnName})",
            // MySQL's MICROSECOND() returns microseconds, so we divide by 1000.
            SqlFunctionType.TimePartMillisecond => $"FLOOR(MICROSECOND({quotedColumnName}) / 1000)",

            // String Parts
            SqlFunctionType.StringLength => $"CHAR_LENGTH({quotedColumnName})",
            SqlFunctionType.StringToUpper => $"UPPER({quotedColumnName})",
            SqlFunctionType.StringToLower => $"LOWER({quotedColumnName})",
            SqlFunctionType.StringTrim => $"TRIM({quotedColumnName})",
            SqlFunctionType.StringSubstring => $"SUBSTRING({quotedColumnName}, {arguments![0]}, {arguments[1]})",

            _ => throw new NotImplementedException($"SQL function '{functionType}' not implemented for MySQL/MariaDB."),
        };
    }

    public override string GetOperatorSql(Operator @operator) => @operator switch
    {
        Operator.Equal => "=",
        Operator.EqualNull => "IS",
        Operator.NotEqual => "<>",
        Operator.NotEqualNull => "IS NOT",
        Operator.Like => "LIKE",
        Operator.NotLike => "NOT LIKE",
        Operator.GreaterThan => ">",
        Operator.GreaterThanOrEqual => ">=",
        Operator.LessThan => "<",
        Operator.LessThanOrEqual => "<=",
        Operator.In => "IN",
        Operator.NotIn => "NOT IN",
        _ => throw new NotSupportedException($"Operator '{@operator}' is not supported in MySQL/MariaDB.")
    };

    public override Sql GetParameterValue(Sql sql, string key)
    {
        return sql.AddText("?").AddText(key);
    }

    public override Sql GetParameterComparison(Sql sql, string field, Operator @operator, string[] key)
    {
        sql
            .AddText(field)
            .AddText(" ")
            .AddText(GetOperatorSql(@operator))
            .AddText(" ");

        return key.Length == 1
            ? AppendParameterName(sql, @operator, key[0])
            : sql.AddText(GetParameterName(@operator, key));
    }

    public override Sql AppendParameterName(Sql sql, Operator relation, string key)
    {
        if (relation == Operator.In || relation == Operator.NotIn)
            sql.AddText("(");

        sql.AddText("?").AddText(key);

        if (relation == Operator.In || relation == Operator.NotIn)
            sql.AddText(")");

        return sql;
    }

    public override string GetParameterName(Operator relation, string[] key)
    {
        var builder = new StringBuilder();
        if (key.Length > 1 || relation == Operator.In || relation == Operator.NotIn)
        {
            builder.Append('(');
        }

        for (int i = 0; i < key.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }
            builder.Append('?');
            builder.Append(key[i]);
        }

        if (key.Length > 1 || relation == Operator.In || relation == Operator.NotIn)
        {
            builder.Append(')');
        }

        return builder.ToString();
    }

    public override Sql GetParameter(Sql sql, string key, object? value)
    {
        return sql.AddParameter("?" + key, value);
    }

    public override Sql GetLimitOffset(Sql sql, int? limit, int? offset)
    {
        if (!limit.HasValue && !offset.HasValue)
            return sql;

        if (limit.HasValue && !offset.HasValue)
            sql.AddText($"\nLIMIT {limit}");
        else if (!limit.HasValue && offset.HasValue)
            sql.AddText($"\nLIMIT 18446744073709551615 OFFSET {offset}");
        else
            sql.AddText($"\nLIMIT {limit} OFFSET {offset}");

        return sql;
    }

    public override Sql GetTableName(Sql sql, string tableName, string? alias = null)
    {
        SqlIdentifier.Append(sql, DatabaseName, Constants.EscapeCharacter);
        sql.AddText(".");
        SqlIdentifier.Append(sql, tableName, Constants.EscapeCharacter);
        if (!string.IsNullOrEmpty(alias))
        {
            sql.AddText(" ");
            SqlIdentifier.Append(sql, alias, Constants.EscapeCharacter);
        }

        return sql;
    }

    public override IDbCommand ToDbCommand(IQuery query)
    {
        var sql = query.ToSql();

        var command = new MySqlCommand(sql.Text);
        try
        {
            foreach (var parameter in sql.Parameters)
                command.Parameters.Add(CreateParameter(parameter));
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    private static IDataParameter CreateParameter(SqlParameterBinding parameter)
    {
        if (parameter.ProviderParameter is not null)
            return parameter.ProviderParameter;

        return new MySqlParameter(parameter.ParameterName, parameter.Value ?? DBNull.Value);
    }

    public override Sql GetCreateSql() => sqlFromMetadataFactory.GetCreateTables(Metadata, true);

    public override IDataLinqDataWriter GetWriter()
    {
        return dataWriter;
    }

    public override IDbConnection GetDbConnection()
    {
        RootDisposal.EnsureUsable();
        return new MySqlConnection(dataSource.ConnectionString);
    }

    public override void Dispose() => RootDisposal.Dispose();
}
