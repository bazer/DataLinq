using System;
using System.Data;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DataLinq.Execution;
using DataLinq.Mutation;
using DataLinq.SQLite;
using DataLinq.Tests.Models.Employees;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DataLinq.Tests.Unit.SQLite;

public sealed class SQLiteNativeAsyncRecoveryTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RejectedNativeCommitRemainsUnknownAfterSuccessfulRecovery(bool memory)
    {
        using var fixture = new Fixture(memory);
        var transaction = fixture.NewTransaction();
        var policy = new CompletionPolicy("COMMIT");
        try
        {
            var failure = await Assert.That(async () =>
            {
                await transaction.RunCallbackAsyncCore(async token =>
                {
                    await transaction.DatabaseAccess.ExecuteNonQueryAsyncCore("INSERT INTO items VALUES (2)", token);
                    policy.Install(((SqliteTransaction)transaction.DatabaseAccess.DbTransaction!).Connection!);
                    return 42;
                }, new RecoveryRollbackSettings());
            }).Throws<SqliteException>();
            await Assert.That(failure!.SqliteErrorCode).IsEqualTo(raw.SQLITE_AUTH);
            var context = ExecutionFailureContexts.Get(failure)!;
            await Assert.That(context.Operation).IsEqualTo(ExecutionOperationKind.Commit);
            await Assert.That(context.Cause).IsEqualTo(ExecutionFailureCause.ProviderError);
            // The adapter does not infer commit certainty from the engine's
            // rejection code. Later successful recovery cannot rewrite it.
            await Assert.That(context.Completion).IsEqualTo(ExecutionCompletion.Unknown);
            await Assert.That(context.Recovery).IsEqualTo(ExecutionRecoveryActions.None);
            await Assert.That(context.TransactionId).IsEqualTo(transaction.TransactionID);
            await Assert.That(context.ProviderInstanceId).IsEqualTo(fixture.Provider.TelemetryInstanceId);
            await Assert.That(context.SecondaryFailures.Count).IsEqualTo(0);
            await Assert.That(context.HasCleanupFailure).IsFalse();
            await Assert.That(policy.Commits).IsEqualTo(1);
            await Assert.That(policy.Rollbacks).IsEqualTo(1);
            await Assert.That(transaction.IsDisposed).IsTrue();
            await Assert.That(await fixture.Provider.DatabaseAccess.ExecuteScalarAsyncCore<long>("SELECT COUNT(*) FROM items")).IsEqualTo(1L);
        }
        finally { await transaction.DisposeAsyncCore(); }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ExpiredRecoveryRetainsPrimaryAndNativeDisposalFailure(bool memory)
    {
        foreach (var cancelCallback in new[] { false, true })
        {
            using var fixture = new Fixture(memory);
            var transaction = fixture.NewTransaction();
            var policy = new CompletionPolicy("ROLLBACK");
            using var request = new CancellationTokenSource();
            var canceled = new OperationCanceledException("The callback request was canceled.", request.Token);
            Exception? primary = null;
            SqliteConnection? connection = null;
            var clock = new ExpiredRecoveryClock();
            try
            {
                var work = transaction.RunCallbackAsyncCore<int>(async token =>
                {
                    await transaction.DatabaseAccess.ExecuteNonQueryAsyncCore("INSERT INTO items VALUES (2)", token);
                    connection = ((SqliteTransaction)transaction.DatabaseAccess.DbTransaction!).Connection!;
                    policy.Install(connection);
                    try
                    {
                        if (cancelCallback)
                        {
                            request.Cancel();
                            throw canceled;
                        }
                        return await transaction.DatabaseAccess.ExecuteNonQueryAsyncCore("INSERT INTO items VALUES (1)", token);
                    }
                    catch (Exception failure) { primary = failure; throw; }
                }, new RecoveryRollbackSettings(TimeSpan.FromMilliseconds(250)), request.Token, clock);
                Exception? failure = cancelCallback
                    ? await Assert.That(async () => { await work; }).Throws<OperationCanceledException>()
                    : await Assert.That(async () => { await work; }).Throws<SqliteException>();
                await Assert.That(failure).IsSameReferenceAs(primary);
                if (cancelCallback) await Assert.That(failure).IsSameReferenceAs(canceled);
                else await Assert.That(((SqliteException)failure!).SqliteErrorCode).IsEqualTo(raw.SQLITE_CONSTRAINT);
                var context = ExecutionFailureContexts.Get(failure!)!;
                await Assert.That(context.Cause).IsEqualTo(cancelCallback ? ExecutionFailureCause.Cancellation : ExecutionFailureCause.ProviderError);
                await Assert.That(context.Operation).IsEqualTo(cancelCallback ? ExecutionOperationKind.TransactionCallback : ExecutionOperationKind.RawCommand);
                await Assert.That(context.Completion).IsEqualTo(ExecutionCompletion.Unknown);
                await Assert.That(context.Recovery).IsEqualTo(ExecutionRecoveryActions.None);
                await Assert.That(context.TransactionId).IsEqualTo(transaction.TransactionID);
                await Assert.That(context.ProviderInstanceId).IsEqualTo(fixture.Provider.TelemetryInstanceId);
                await Assert.That(context.HasCleanupFailure).IsTrue();
                await Assert.That(context.SecondaryFailures.Count).IsEqualTo(2);
                var recovery = context.SecondaryFailures[0];
                await Assert.That(recovery.Exception).IsTypeOf<OperationCanceledException>();
                await Assert.That(((OperationCanceledException)recovery.Exception).CancellationToken).IsNotEqualTo(request.Token);
                await Assert.That(recovery.Operation).IsEqualTo(ExecutionOperationKind.Rollback);
                await Assert.That(recovery.Cause).IsEqualTo(ExecutionFailureCause.Cancellation);
                var cleanup = context.SecondaryFailures[1];
                await Assert.That(cleanup.Exception).IsTypeOf<SqliteException>();
                await Assert.That(((SqliteException)cleanup.Exception).SqliteErrorCode).IsEqualTo(raw.SQLITE_AUTH);
                await Assert.That(cleanup.Stage).IsEqualTo(ExecutionFailureStage.Cleanup);
                await Assert.That(cleanup.Operation).IsEqualTo(ExecutionOperationKind.Dispose);
                await Assert.That(cleanup.Cause).IsEqualTo(ExecutionFailureCause.ProviderError);
                await Assert.That(connection!.State).IsEqualTo(ConnectionState.Closed);
                await AssertCleanCheckout(fixture.Provider.ConnectionString);
                await Assert.That(transaction.IsDisposed).IsTrue();
                await Assert.That(clock.Created).IsEqualTo(1);
                await Assert.That(clock.Timer!.IsDisposed).IsTrue();
                await Assert.That(policy.Rollbacks).IsEqualTo(1);
                await transaction.DisposeAsyncCore();
                await Assert.That(policy.Rollbacks).IsEqualTo(1);
            }
            finally { await transaction.DisposeAsyncCore(); }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task PublicStandaloneRejectedNativeCommitPreservesUnknownOutcomeAcrossRollback(bool memory)
    {
        using var fixture = new Fixture(memory);
        await using var transaction = fixture.Provider.GetNewDatabaseTransaction(TransactionType.ReadAndWrite);
        transaction.ExecuteNonQuery("INSERT INTO items VALUES (2)");
        var policy = new CompletionPolicy("COMMIT");
        policy.Install(((SqliteTransaction)transaction.DbTransaction!).Connection!);
        var failure = await Assert.That(() => transaction.CommitAsync()).Throws<SqliteException>();
        var context = ExecutionFailureContexts.Get(failure!)!;
        await Assert.That(context.Completion).IsEqualTo(ExecutionCompletion.Unknown);
        await Assert.That(context.Cause).IsEqualTo(ExecutionFailureCause.ProviderError);
        await Assert.That(context.TransactionId).IsNull();
        await Assert.That(context.ProviderInstanceId).IsEqualTo(fixture.Provider.TelemetryInstanceId);
        await Assert.That(() => transaction.CommitAsync()).Throws<InvalidOperationException>();
        await transaction.RollbackAsync();
        await Assert.That(transaction.SynchronousCompletion).IsEqualTo(ExecutionCompletion.Unknown);
        await Assert.That(transaction.Status).IsEqualTo(DatabaseTransactionStatus.RolledBack);
        await Assert.That(policy.Commits).IsEqualTo(1);
        await Assert.That(policy.Rollbacks).IsEqualTo(1);
        await Assert.That(fixture.Provider.DatabaseAccess.ExecuteScalar<long>("SELECT COUNT(*) FROM items")).IsEqualTo(1L);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task RejectedStandaloneRollbackCannotLeakToNextBorrower(bool useAsync, bool explicitRollback)
    {
        using var fixture = new Fixture(memory: false);
        using var transaction = fixture.Provider.GetNewDatabaseTransaction(TransactionType.ReadAndWrite);
        transaction.ExecuteNonQuery("INSERT INTO items VALUES (2)");
        var connection = (SqliteConnection)transaction.DbTransaction!.Connection!;
        var handle = connection.Handle!;
        // Clearing after Close returns would let a concurrent borrower win the race.
        var retiredAtClose = false;
        connection.StateChange += (_, change) =>
        {
            if (change.CurrentState == ConnectionState.Closed) retiredAtClose = handle.IsClosed;
        };
        var policy = new CompletionPolicy("ROLLBACK");
        policy.Install(connection);

        var failure = await Assert.That(async () =>
        {
            if (explicitRollback)
            {
                if (useAsync) await transaction.RollbackAsync();
                else transaction.Rollback();
            }
            else if (useAsync) await transaction.DisposeAsync();
            else transaction.Dispose();
        }).Throws<SqliteException>();
        if (useAsync) await transaction.DisposeAsync();
        else transaction.Dispose();

        await Assert.That(failure!.SqliteErrorCode).IsEqualTo(raw.SQLITE_AUTH);
        await Assert.That(ExecutionFailureContexts.Get(failure)!.Completion).IsEqualTo(ExecutionCompletion.Unknown);
        await Assert.That(policy.Rollbacks).IsEqualTo(1);
        await AssertCleanCheckout(fixture.Provider.ConnectionString);
        await Assert.That(retiredAtClose).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AttachedRollbackFailureProtectsItsOwnPoolAndKeepsOtherBorrowersUsable(bool useAsync)
    {
        using var fixture = new Fixture(memory: false);
        var provider = fixture.Provider;
        // A different connection string for the same file has a separate pool.
        using var other = new SqliteConnection(provider.ConnectionString);
        other.Open();
        var otherHandle = other.Handle;
        other.Close();
        var attachedString = new SqliteConnectionStringBuilder(provider.ConnectionString) { DefaultTimeout = 5 }.ConnectionString;
        using var attached = new SqliteConnection(attachedString);
        try
        {
            using var sibling = new SqliteConnection(attachedString);
            sibling.Open();
            attached.Open();
            using var transaction = provider.AttachTransaction(attached.BeginTransaction());
            transaction.DatabaseAccess.ExecuteNonQuery("INSERT INTO items VALUES (2)");
            var policy = new CompletionPolicy("ROLLBACK");
            policy.Install(attached);
            var failure = await Assert.That(async () =>
            {
                if (useAsync) await transaction.DisposeAsync();
                else transaction.Dispose();
            }).Throws<SqliteException>();

            await Assert.That(failure!.SqliteErrorCode).IsEqualTo(raw.SQLITE_AUTH);
            await Assert.That(policy.Rollbacks).IsEqualTo(1);
            await AssertCleanCheckout(attachedString);
            using var read = new SqliteCommand("SELECT COUNT(*) FROM items", sibling);
            await Assert.That((long)read.ExecuteScalar()!).IsEqualTo(1L);
            other.Open();
            await Assert.That(other.Handle).IsSameReferenceAs(otherHandle);
        }
        finally { SqliteConnection.ClearPool(attached); }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SuccessfulCompletionKeepsFileConnectionPooled(bool commit)
    {
        using var fixture = new Fixture(memory: false);
        using var transaction = fixture.NewTransaction();
        transaction.DatabaseAccess.ExecuteNonQuery("INSERT INTO items VALUES (2)");
        var handle = ((SqliteConnection)transaction.DatabaseAccess.DbTransaction!.Connection!).Handle;
        if (commit) transaction.Commit();
        else await transaction.RollbackAsync();
        await transaction.DisposeAsync();

        using var next = new SqliteConnection(fixture.Provider.ConnectionString);
        next.Open();
        await Assert.That(next.Handle).IsSameReferenceAs(handle);
        using var read = new SqliteCommand("SELECT COUNT(*) FROM items", next);
        await Assert.That((long)read.ExecuteScalar()!).IsEqualTo(commit ? 2L : 1L);
    }

    private static async Task AssertCleanCheckout(string connectionString)
    {
        // Check the actual pool before teardown. A closed ADO connection alone
        // cannot tell us whether the driver returned a live native transaction.
        using var next = new SqliteConnection(connectionString);
        next.Open();
        using var read = new SqliteCommand("SELECT COUNT(*) FROM items", next);
        await Assert.That((long)read.ExecuteScalar()!).IsEqualTo(1L);
        await Assert.That(raw.sqlite3_get_autocommit(next.Handle!)).IsEqualTo(1);
        using var fresh = next.BeginTransaction();
        using var write = new SqliteCommand("INSERT INTO items VALUES (3)", next, fresh);
        await Assert.That(write.ExecuteNonQuery()).IsEqualTo(1);
        fresh.Rollback();
        await Assert.That((long)read.ExecuteScalar()!).IsEqualTo(1L);
    }

    // Reject only the selected completion at the real engine prepare boundary.
    // No exception or transaction result is synthesized by the fixture, and the
    // callback never modifies its connection. Its isolated pool is torn down last.
    private sealed class CompletionPolicy(string deniedCommand)
    {
        internal int Commits;
        internal int Rollbacks;
        internal void Install(SqliteConnection connection)
        {
            var result = raw.sqlite3_set_authorizer(connection.Handle!, (strdelegate_authorizer)Authorize, null);
            SqliteException.ThrowExceptionForRC(result, connection.Handle);
        }
        private int Authorize(object state, int action, string first, string second, string database, string source)
        {
            if (action != raw.SQLITE_TRANSACTION) return raw.SQLITE_OK;
            if (first == "COMMIT") Commits++;
            if (first == "ROLLBACK") Rollbacks++;
            return first == deniedCommand ? raw.SQLITE_DENY : raw.SQLITE_OK;
        }
    }

    private sealed class ExpiredRecoveryClock : TimeProvider
    {
        internal int Created;
        internal RecoveryTimer? Timer;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Created++;
            Timer = new();
            callback(state);
            return Timer;
        }
        internal sealed class RecoveryTimer : ITimer
        {
            internal bool IsDisposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => !IsDisposed;
            public void Dispose() => IsDisposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string? path;
        internal SQLiteProvider<EmployeesDb> Provider { get; }
        internal Transaction NewTransaction() => new(Provider, TransactionType.ReadAndWrite);
        internal Fixture(bool memory)
        {
            var name = $"w2_recovery_{Guid.NewGuid():N}";
            path = memory ? null : Path.Combine(Path.GetTempPath(), name + ".db");
            Provider = new SQLiteProvider<EmployeesDb>(new SqliteConnectionStringBuilder
            {
                DataSource = path ?? name, Mode = memory ? SqliteOpenMode.Memory : SqliteOpenMode.ReadWriteCreate,
                Cache = memory ? SqliteCacheMode.Shared : SqliteCacheMode.Private, Pooling = true, DefaultTimeout = 2
            }.ConnectionString);
            Provider.DatabaseAccess.ExecuteNonQuery("CREATE TABLE items (id INTEGER PRIMARY KEY); INSERT INTO items VALUES (1)");
        }
        public void Dispose()
        {
            try { Provider.Dispose(); }
            finally
            {
                using var pool = new SqliteConnection(Provider.ConnectionString);
                SqliteConnection.ClearPool(pool);
                if (path is not null)
                {
                    File.Delete(path);
                    File.Delete(path + "-wal");
                    File.Delete(path + "-shm");
                }
            }
        }
    }
}
