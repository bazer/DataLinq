using System;
using System.Data;
using DataLinq.Execution;
using DataLinq.Interfaces;
using DataLinq.Logging;
using DataLinq.Mutation;
using Microsoft.Data.Sqlite;

namespace DataLinq.SQLite;

public partial class SQLiteDatabaseTransaction : DatabaseTransaction, ISyncTransactionCompletionResource
{
    private IDbConnection? dbConnection;
    private readonly string? connectionString;
    private readonly DataLinqLoggingConfiguration loggingConfiguration;

    public SQLiteDatabaseTransaction(string connectionString, TransactionType type, DataLinqLoggingConfiguration loggingConfiguration)
        : this(null, connectionString, type, loggingConfiguration)
    {
    }

    internal SQLiteDatabaseTransaction(IDatabaseProvider? databaseProvider, string connectionString, TransactionType type, DataLinqLoggingConfiguration loggingConfiguration)
        : base(databaseProvider, type)
    {
        this.connectionString = connectionString;
        this.loggingConfiguration = loggingConfiguration;
    }

    public SQLiteDatabaseTransaction(IDbTransaction dbTransaction, TransactionType type, DataLinqLoggingConfiguration loggingConfiguration)
        : this(null, dbTransaction, type, loggingConfiguration)
    {
    }

    internal SQLiteDatabaseTransaction(IDatabaseProvider? databaseProvider, IDbTransaction dbTransaction, TransactionType type, DataLinqLoggingConfiguration loggingConfiguration)
        : base(databaseProvider, dbTransaction, type)
    {
        if (dbTransaction.Connection == null) throw new ArgumentNullException("dbTransaction.Connection", "The transaction connection is null");
        if (dbTransaction.Connection is not SqliteConnection) throw new ArgumentException("The transaction connection must be an SqliteConnection", "dbTransaction.Connection");
        if (dbTransaction.Connection.State != ConnectionState.Open) throw new Exception("The transaction connection is not open");

        this.loggingConfiguration = loggingConfiguration;
        SetStatus(DatabaseTransactionStatus.Open);
        dbConnection = dbTransaction.Connection;
        BeginTransactionTelemetry();
    }

    private IDbConnection GetStandaloneConnection(TransactionOperationGate.Step owner)
    {
        InitializeUnmanaged(owner);
        return dbConnection ?? throw new InvalidOperationException("The native transaction connection is unavailable.");
    }

    public override int ExecuteNonQuery(IDbCommand command)
    {
        if (ManagedTransaction is not null) return ExecuteNonQuerySyncCore(command);
        using var operation = BeginStandaloneCommand();
        command.Connection = GetStandaloneConnection(operation.Step);
        command.Transaction = DbTransaction;
        Log.SqlCommand(loggingConfiguration, command);
        return ExecuteCommandWithTelemetry(command, "non_query", transactional: true, Type, command.ExecuteNonQuery);
    }

    public override int ExecuteNonQuery(string query)
    {
        if (ManagedTransaction is not null) return ExecuteNonQuerySyncCore(query);
        using var command = new SqliteCommand(query);
        return ExecuteNonQuery(command);
    }

    public override object ExecuteScalar(string query)
    {
        if (ManagedTransaction is not null) return ExecuteScalarSyncCore(query)!;
        using var command = new SqliteCommand(query);
        return ExecuteScalar(command)!;
    }

    public override T ExecuteScalar<T>(string query)
    {
        if (ManagedTransaction is not null) return ExecuteScalarSyncCore<T>(query);
        using var command = new SqliteCommand(query);
        return (T)ExecuteScalar(command)!;
    }

    public override T ExecuteScalar<T>(IDbCommand command) => ManagedTransaction is not null
        ? ExecuteScalarSyncCore<T>(command) : (T)ExecuteScalar(command)!;

    public override object ExecuteScalar(IDbCommand command)
    {
        if (ManagedTransaction is not null) return ExecuteScalarSyncCore(command)!;
        using var operation = BeginStandaloneCommand();
        command.Connection = GetStandaloneConnection(operation.Step);
        command.Transaction = DbTransaction;
        Log.SqlCommand(loggingConfiguration, command);
        return ExecuteCommandWithTelemetry(command, "scalar", transactional: true, Type, command.ExecuteScalar)!;
    }

    public override IDataLinqDataReader ExecuteReader(string query)
    {
        if (ManagedTransaction is not null) return ExecuteReaderSyncCore(query);
        return ExecuteOwnedReader(new SqliteCommand(query));
    }

    public override IDataLinqDataReader ExecuteReader(IDbCommand command) => ManagedTransaction is not null
        ? ExecuteReaderSyncCore(command) : ExecuteStandaloneReader(command, ownsCommand: false);

    private IDataLinqDataReader ExecuteStandaloneReader(IDbCommand command, bool ownsCommand) =>
        StandaloneTransactionReader.Open(this, command, ownsCommand, owner =>
        {
            command.Connection = GetStandaloneConnection(owner);
            command.Transaction = DbTransaction;
            Log.SqlCommand(loggingConfiguration, command);
            var reader = ExecuteCommandWithTelemetry(command, "reader", transactional: true, Type,
                () => command.ExecuteReader() as SqliteDataReader);
            return new SQLiteDataLinqDataReader(reader!);
        });

    private IDbTransaction GetActiveProviderTransaction(string operation)
    {
        var dbTransaction = DbTransaction ??
            throw new InvalidOperationException(
                $"Cannot {operation} because the provider transaction handle is unavailable. DataLinq cannot infer whether it committed or rolled back.");

        IDbConnection? connection;
        try
        {
            connection = dbTransaction.Connection;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Cannot {operation} because the provider transaction handle is no longer readable. DataLinq cannot infer whether it committed or rolled back.",
                exception);
        }

        if (connection?.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                $"Cannot {operation} because the provider transaction is no longer active on an open connection. DataLinq cannot infer whether it committed or rolled back. " +
                "Complete attached transactions through the DataLinq wrapper instead of the original transaction handle.");
        }

        return dbTransaction;
    }

    public override void Commit() => CompleteSynchronousTransaction(this, rollback: false);

    public override void Rollback() => CompleteSynchronousTransaction(this, rollback: true);

    public override void Dispose() => DisposeSynchronousTransaction(this);

    void ISyncTransactionCompletionResource.ValidateCompletion() => Resource.Validate();

    void ISyncTransactionCompletionResource.Complete(bool rollback)
    {
        var native = GetActiveProviderTransaction(rollback ? "roll back" : "commit");
        if (rollback) native.Rollback();
        else native.Commit();
    }

    bool ISyncTransactionCompletionResource.RollbackForDisposal()
    {
        if (DbTransaction?.Connection?.State != ConnectionState.Open) return false;
        DbTransaction.Rollback();
        return true;
    }

    // Microsoft.Data.Sqlite can detach a failed rollback while the native transaction
    // is still active (dotnet/efcore#39082). Clear this pool before the handle can
    // be lent to another owner. Open siblings remain usable until they close.
    private static void ClearPoolIfTransactionActive(IDbConnection? connection)
    {
        if (connection is not SqliteConnection { State: ConnectionState.Open } sqlite) return;
        if (sqlite.Handle is not { IsClosed: false, IsInvalid: false } handle ||
            SQLitePCL.raw.sqlite3_get_autocommit(handle) == 0)
            SqliteConnection.ClearPool(sqlite);
    }

    void ISyncTransactionCompletionResource.CloseConnection()
    {
        // Synchronous completion closes the connection before disposing the transaction.
        ClearPoolIfTransactionActive(dbConnection);
        dbConnection?.Close();
    }

    void ISyncTransactionCompletionResource.DisposeConnection()
    {
        if (nativeResource is { } resource) resource.DisposeConnection();
        else DisposeNativeConnection(dbConnection);
    }

    private static void DisposeNativeConnection(IDbConnection? connection)
    {
        ClearPoolIfTransactionActive(connection);
        connection?.Dispose();
    }

    void ISyncTransactionCompletionResource.DisposeTransaction() { if (nativeResource is { } resource) resource.DisposeTransaction(); else DbTransaction?.Dispose(); }
}
