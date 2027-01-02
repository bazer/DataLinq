using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using DataLinq.Cache;
using DataLinq.Interfaces;
using DataLinq.Mutation;

namespace DataLinq.Diagnostics;

internal sealed class DataLinqTableMetricsHandle
{
    private readonly DataLinqTableMetricsState state;
    private readonly DataLinqTelemetryContext telemetryContext;

    internal DataLinqTableMetricsHandle(DataLinqTelemetryContext telemetryContext, DataLinqTableMetricsState state)
    {
        this.telemetryContext = telemetryContext;
        this.state = state;
    }

    internal void RecordRowCacheHits(int count)
    {
        state.RecordRowCacheHits(count);
        DataLinqTelemetry.RecordRowCacheAccess(telemetryContext, state.TableName, "hit", count);
    }

    internal void RecordRowCacheMisses(int count)
    {
        state.RecordRowCacheMisses(count);
        DataLinqTelemetry.RecordRowCacheAccess(telemetryContext, state.TableName, "miss", count);
    }

    internal void RecordDatabaseRowsLoaded(int count) => state.RecordDatabaseRowsLoaded(count);
    internal void RecordRowMaterialization() => state.RecordRowMaterialization();
    internal void RecordRowCacheStore()
    {
        state.RecordRowCacheStore();
        DataLinqTelemetry.RecordRowCacheAccess(telemetryContext, state.TableName, "store", 1);
    }

    internal void RecordRelationReferenceCacheHit()
    {
        state.RecordRelationReferenceCacheHit();
        DataLinqTelemetry.RecordRelationAccess(telemetryContext, state.TableName, "reference", "hit");
    }

    internal void RecordRelationReferenceLoad()
    {
        state.RecordRelationReferenceLoad();
        DataLinqTelemetry.RecordRelationAccess(telemetryContext, state.TableName, "reference", "load");
    }

    internal void RecordRelationCollectionCacheHit()
    {
        state.RecordRelationCollectionCacheHit();
        DataLinqTelemetry.RecordRelationAccess(telemetryContext, state.TableName, "collection", "hit");
    }

    internal void RecordRelationCollectionLoad()
    {
        state.RecordRelationCollectionLoad();
        DataLinqTelemetry.RecordRelationAccess(telemetryContext, state.TableName, "collection", "load");
    }
    internal void RecordMutationExecution(TransactionChangeType mutationType, bool succeeded, int affectedRows, TimeSpan duration)
        => state.RecordMutationExecution(mutationType, succeeded, affectedRows, duration);
    internal void UpdateCacheOccupancy(CacheOccupancyMetricsSnapshot snapshot) => state.UpdateCacheOccupancy(snapshot);
    internal void RecordCacheCleanup(int rowsRemoved, TimeSpan duration) => state.RecordCacheCleanup(rowsRemoved, duration);
    internal void RecordCacheInvalidation(
        CacheInvalidationScope scope,
        int rowsRemoved,
        int tablesCleared,
        int providerKeyCount,
        int changedColumnCount,
        int changedIndexValueCount,
        bool usedConservativeFallback,
        TimeSpan duration) =>
        state.RecordCacheInvalidation(
            scope,
            rowsRemoved,
            tablesCleared,
            providerKeyCount,
            changedColumnCount,
            changedIndexValueCount,
            usedConservativeFallback,
            duration);

    internal void RecordCacheNotificationSubscribe(int approximateQueueDepth) => state.RecordCacheNotificationSubscribe(approximateQueueDepth);
    internal void RecordCacheNotificationNotifySweep(int snapshotEntries, int liveSubscribers, int currentQueueDepth)
        => state.RecordCacheNotificationNotifySweep(snapshotEntries, liveSubscribers, currentQueueDepth);
    internal void RecordCacheNotificationCleanSweep(int snapshotEntries, int requeuedSubscribers, int droppedSubscribers, int currentQueueDepth)
        => state.RecordCacheNotificationCleanSweep(snapshotEntries, requeuedSubscribers, droppedSubscribers, currentQueueDepth);
    internal void RecordCacheNotificationCleanBusySkip() => state.RecordCacheNotificationCleanBusySkip();
    internal CacheNotificationMetricsSnapshot GetCacheNotificationSnapshot() => state.GetCacheNotificationSnapshot();
}

internal sealed class DataLinqProviderMetricsState
{
    private readonly ConcurrentDictionary<string, DataLinqTableMetricsState> tableStates = new(StringComparer.Ordinal);
    private long entityExecutions;
    private long scalarExecutions;
    private long readerCommandExecutions;
    private long scalarCommandExecutions;
    private long nonQueryCommandExecutions;
    private long commandFailures;
    private long commandDurationMicroseconds;
    private long transactionStarts;
    private long transactionCommits;
    private long transactionRollbacks;
    private long transactionFailures;
    private long transactionDurationMicroseconds;
    private long mutationInserts;
    private long mutationUpdates;
    private long mutationDeletes;
    private long mutationFailures;
    private long mutationAffectedRows;
    private long mutationDurationMicroseconds;

    internal string ProviderInstanceId { get; }
    internal string ProviderTypeName { get; }
    internal string DatabaseName { get; }
    internal DatabaseType DatabaseType { get; }

    internal int TableCount => tableStates.Count;

    internal DataLinqProviderMetricsState(IDatabaseProvider? databaseProvider)
    {
        ProviderInstanceId = databaseProvider?.TelemetryInstanceId ?? string.Empty;
        ProviderTypeName = databaseProvider?.GetType().Name ?? "Unknown";
        DatabaseName = databaseProvider?.DatabaseName ?? string.Empty;
        DatabaseType = databaseProvider?.DatabaseType ?? DatabaseType.Unknown;
    }

    internal DataLinqTableMetricsHandle GetOrCreateTable(string tableName)
        => new(
            new DataLinqTelemetryContext(ProviderInstanceId, ProviderTypeName, DatabaseName, DatabaseType, this),
            tableStates.GetOrAdd(tableName, name => new DataLinqTableMetricsState(name)));

    internal void RecordEntityQueryExecution() => Interlocked.Increment(ref entityExecutions);
    internal void RecordScalarQueryExecution() => Interlocked.Increment(ref scalarExecutions);

    internal void RecordCommandExecution(string commandKind, bool succeeded, TimeSpan duration)
    {
        switch (commandKind)
        {
            case "reader":
                Interlocked.Increment(ref readerCommandExecutions);
                break;
            case "scalar":
                Interlocked.Increment(ref scalarCommandExecutions);
                break;
            case "non_query":
                Interlocked.Increment(ref nonQueryCommandExecutions);
                break;
        }

        if (!succeeded)
            Interlocked.Increment(ref commandFailures);

        Interlocked.Add(ref commandDurationMicroseconds, ToMicroseconds(duration));
    }

    internal void RecordTransactionStarted() => Interlocked.Increment(ref transactionStarts);

    internal void RecordTransactionCompleted(DatabaseTransactionStatus outcome, bool succeeded, TimeSpan duration)
    {
        if (succeeded)
        {
            switch (outcome)
            {
                case DatabaseTransactionStatus.Committed:
                    Interlocked.Increment(ref transactionCommits);
                    break;
                case DatabaseTransactionStatus.RolledBack:
                    Interlocked.Increment(ref transactionRollbacks);
                    break;
            }
        }
        else
        {
            Interlocked.Increment(ref transactionFailures);
        }

        Interlocked.Add(ref transactionDurationMicroseconds, ToMicroseconds(duration));
    }

    internal void RecordMutationExecution(TransactionChangeType mutationType, bool succeeded, int affectedRows, TimeSpan duration)
    {
        switch (mutationType)
        {
            case TransactionChangeType.Insert:
                Interlocked.Increment(ref mutationInserts);
                break;
            case TransactionChangeType.Update:
                Interlocked.Increment(ref mutationUpdates);
                break;
            case TransactionChangeType.Delete:
                Interlocked.Increment(ref mutationDeletes);
                break;
        }

        if (!succeeded)
            Interlocked.Increment(ref mutationFailures);

        Interlocked.Add(ref mutationAffectedRows, affectedRows);
        Interlocked.Add(ref mutationDurationMicroseconds, ToMicroseconds(duration));
    }

    internal void Reset()
    {
        Interlocked.Exchange(ref entityExecutions, 0);
        Interlocked.Exchange(ref scalarExecutions, 0);
        Interlocked.Exchange(ref readerCommandExecutions, 0);
        Interlocked.Exchange(ref scalarCommandExecutions, 0);
        Interlocked.Exchange(ref nonQueryCommandExecutions, 0);
        Interlocked.Exchange(ref commandFailures, 0);
        Interlocked.Exchange(ref commandDurationMicroseconds, 0);
        Interlocked.Exchange(ref transactionStarts, 0);
        Interlocked.Exchange(ref transactionCommits, 0);
        Interlocked.Exchange(ref transactionRollbacks, 0);
        Interlocked.Exchange(ref transactionFailures, 0);
        Interlocked.Exchange(ref transactionDurationMicroseconds, 0);
        Interlocked.Exchange(ref mutationInserts, 0);
        Interlocked.Exchange(ref mutationUpdates, 0);
        Interlocked.Exchange(ref mutationDeletes, 0);
        Interlocked.Exchange(ref mutationFailures, 0);
        Interlocked.Exchange(ref mutationAffectedRows, 0);
        Interlocked.Exchange(ref mutationDurationMicroseconds, 0);

        foreach (var tableState in tableStates.Values)
            tableState.Reset();
    }

    internal bool HasActivity()
        => Interlocked.Read(ref entityExecutions) != 0 ||
           Interlocked.Read(ref scalarExecutions) != 0 ||
           Interlocked.Read(ref readerCommandExecutions) != 0 ||
           Interlocked.Read(ref scalarCommandExecutions) != 0 ||
           Interlocked.Read(ref nonQueryCommandExecutions) != 0 ||
           Interlocked.Read(ref commandFailures) != 0 ||
           Interlocked.Read(ref transactionStarts) != 0 ||
           Interlocked.Read(ref transactionCommits) != 0 ||
           Interlocked.Read(ref transactionRollbacks) != 0 ||
           Interlocked.Read(ref transactionFailures) != 0 ||
           Interlocked.Read(ref mutationInserts) != 0 ||
           Interlocked.Read(ref mutationUpdates) != 0 ||
           Interlocked.Read(ref mutationDeletes) != 0 ||
           Interlocked.Read(ref mutationFailures) != 0 ||
           Interlocked.Read(ref mutationAffectedRows) != 0 ||
           tableStates.Values.Any(x => x.HasActivity());

    internal DataLinqProviderMetricsSnapshot Snapshot()
    {
        var tables = tableStates.Values
            .Where(x => x.HasActivity())
            .Select(x => x.Snapshot())
            .OrderBy(x => x.TableName, StringComparer.Ordinal)
            .ToArray();

        return new DataLinqProviderMetricsSnapshot(
            ProviderInstanceId: ProviderInstanceId,
            ProviderTypeName: ProviderTypeName,
            DatabaseName: DatabaseName,
            DatabaseType: DatabaseType,
            Queries: new QueryMetricsSnapshot(
                EntityExecutions: Interlocked.Read(ref entityExecutions),
                ScalarExecutions: Interlocked.Read(ref scalarExecutions)),
            Commands: new CommandMetricsSnapshot(
                ReaderExecutions: Interlocked.Read(ref readerCommandExecutions),
                ScalarExecutions: Interlocked.Read(ref scalarCommandExecutions),
                NonQueryExecutions: Interlocked.Read(ref nonQueryCommandExecutions),
                Failures: Interlocked.Read(ref commandFailures),
                TotalDurationMicroseconds: Interlocked.Read(ref commandDurationMicroseconds)),
            Transactions: new TransactionMetricsSnapshot(
                Starts: Interlocked.Read(ref transactionStarts),
                Commits: Interlocked.Read(ref transactionCommits),
                Rollbacks: Interlocked.Read(ref transactionRollbacks),
                Failures: Interlocked.Read(ref transactionFailures),
                TotalDurationMicroseconds: Interlocked.Read(ref transactionDurationMicroseconds)),
            Mutations: new MutationMetricsSnapshot(
                Inserts: Interlocked.Read(ref mutationInserts),
                Updates: Interlocked.Read(ref mutationUpdates),
                Deletes: Interlocked.Read(ref mutationDeletes),
                Failures: Interlocked.Read(ref mutationFailures),
                AffectedRows: Interlocked.Read(ref mutationAffectedRows),
                TotalDurationMicroseconds: Interlocked.Read(ref mutationDurationMicroseconds)),
            Occupancy: CacheOccupancyMetricsSnapshot.Sum(tables.Select(x => x.Occupancy)),
            Cleanup: CacheCleanupMetricsSnapshot.Sum(tables.Select(x => x.Cleanup)),
            CacheInvalidations: CacheInvalidationMetricsSnapshot.Sum(tables.Select(x => x.CacheInvalidations)),
            Relations: RelationMetricsSnapshot.Sum(tables.Select(x => x.Relations)),
            RowCache: RowCacheMetricsSnapshot.Sum(tables.Select(x => x.RowCache)),
            CacheNotifications: CacheNotificationMetricsSnapshot.Sum(tables.Select(x => x.CacheNotifications)),
            Tables: tables);
    }

    private static long ToMicroseconds(TimeSpan duration)
        => (long)Math.Round(duration.TotalMilliseconds * 1000d, MidpointRounding.AwayFromZero);
}

internal sealed class DataLinqTableMetricsState
{
    private long currentRows;
    private long currentTransactionRows;
    private long currentBytes;
    private long currentEstimatedCacheBytes;
    private long currentRowStoreOverheadBytes;
    private long currentTransactionRowPayloadBytes;
    private long currentTransactionRowStoreOverheadBytes;
    private long currentIndexPayloadBytes;
    private long currentIndexOverheadBytes;
    private long currentRelationObjectBytes;
    private long currentNotificationBytes;
    private long currentSnapshotBytes;
    private long currentIndexEntries;
    private long mutationInserts;
    private long mutationUpdates;
    private long mutationDeletes;
    private long mutationFailures;
    private long mutationAffectedRows;
    private long mutationDurationMicroseconds;
    private long cacheCleanupOperations;
    private long cacheCleanupRowsRemoved;
    private long cacheCleanupDurationMicroseconds;
    private long cacheInvalidationOperations;
    private long cacheInvalidationRowsRemoved;
    private long cacheInvalidationTablesCleared;
    private long cacheInvalidationProviderKeys;
    private long cacheInvalidationChangedColumns;
    private long cacheInvalidationChangedIndexValues;
    private long cacheInvalidationApproximateWork;
    private long cacheInvalidationPreciseOperations;
    private long cacheInvalidationConservativeFallbackOperations;
    private long cacheInvalidationDatabaseScopeOperations;
    private long cacheInvalidationTableScopeOperations;
    private long cacheInvalidationRowScopeOperations;
    private long cacheInvalidationRowsScopeOperations;
    private long cacheInvalidationDurationMicroseconds;
    private long rowCacheHits;
    private long rowCacheMisses;
    private long databaseRowsLoaded;
    private long rowMaterializations;
    private long rowCacheStores;

    private long relationReferenceCacheHits;
    private long relationReferenceLoads;
    private long relationCollectionCacheHits;
    private long relationCollectionLoads;

    private long cacheNotificationSubscriptions;
    private long cacheNotificationApproximateCurrentQueueDepth;
    private long cacheNotificationLastNotifySnapshotEntries;
    private long cacheNotificationLastNotifyLiveSubscribers;
    private long cacheNotificationNotifySweeps;
    private long cacheNotificationNotifySnapshotEntries;
    private long cacheNotificationNotifyLiveSubscribers;
    private long cacheNotificationLastCleanSnapshotEntries;
    private long cacheNotificationLastCleanRequeuedSubscribers;
    private long cacheNotificationLastCleanDroppedSubscribers;
    private long cacheNotificationCleanSweeps;
    private long cacheNotificationCleanSnapshotEntries;
    private long cacheNotificationCleanRequeuedSubscribers;
    private long cacheNotificationCleanDroppedSubscribers;
    private long cacheNotificationCleanBusySkips;
    private long cacheNotificationApproximatePeakQueueDepth;

    internal string TableName { get; }

    internal DataLinqTableMetricsState(string tableName)
    {
        TableName = tableName;
    }

    internal void RecordRowCacheHits(int count) => Interlocked.Add(ref rowCacheHits, count);
    internal void RecordRowCacheMisses(int count) => Interlocked.Add(ref rowCacheMisses, count);
    internal void RecordDatabaseRowsLoaded(int count) => Interlocked.Add(ref databaseRowsLoaded, count);
    internal void RecordRowMaterialization() => Interlocked.Increment(ref rowMaterializations);
    internal void RecordRowCacheStore() => Interlocked.Increment(ref rowCacheStores);
    internal void RecordMutationExecution(TransactionChangeType mutationType, bool succeeded, int affectedRows, TimeSpan duration)
    {
        switch (mutationType)
        {
            case TransactionChangeType.Insert:
                Interlocked.Increment(ref mutationInserts);
                break;
            case TransactionChangeType.Update:
                Interlocked.Increment(ref mutationUpdates);
                break;
            case TransactionChangeType.Delete:
                Interlocked.Increment(ref mutationDeletes);
                break;
        }

        if (!succeeded)
            Interlocked.Increment(ref mutationFailures);

        Interlocked.Add(ref mutationAffectedRows, affectedRows);
        Interlocked.Add(ref mutationDurationMicroseconds, ToMicroseconds(duration));
    }
    internal void UpdateCacheOccupancy(CacheOccupancyMetricsSnapshot snapshot)
    {
        Interlocked.Exchange(ref currentRows, snapshot.Rows);
        Interlocked.Exchange(ref currentTransactionRows, snapshot.TransactionRows);
        Interlocked.Exchange(ref currentBytes, snapshot.RowPayloadBytes);
        Interlocked.Exchange(ref currentEstimatedCacheBytes, snapshot.EstimatedCacheBytes);
        Interlocked.Exchange(ref currentRowStoreOverheadBytes, snapshot.RowStoreOverheadBytes);
        Interlocked.Exchange(ref currentTransactionRowPayloadBytes, snapshot.TransactionRowPayloadBytes);
        Interlocked.Exchange(ref currentTransactionRowStoreOverheadBytes, snapshot.TransactionRowStoreOverheadBytes);
        Interlocked.Exchange(ref currentIndexPayloadBytes, snapshot.IndexPayloadBytes);
        Interlocked.Exchange(ref currentIndexOverheadBytes, snapshot.IndexOverheadBytes);
        Interlocked.Exchange(ref currentRelationObjectBytes, snapshot.RelationObjectBytes);
        Interlocked.Exchange(ref currentNotificationBytes, snapshot.NotificationBytes);
        Interlocked.Exchange(ref currentSnapshotBytes, snapshot.SnapshotBytes);
        Interlocked.Exchange(ref currentIndexEntries, snapshot.IndexEntries);
    }

    internal void RecordCacheCleanup(int rowsRemoved, TimeSpan duration)
    {
        Interlocked.Increment(ref cacheCleanupOperations);
        Interlocked.Add(ref cacheCleanupRowsRemoved, rowsRemoved);
        Interlocked.Add(ref cacheCleanupDurationMicroseconds, ToMicroseconds(duration));
    }

    internal void RecordCacheInvalidation(
        CacheInvalidationScope scope,
        int rowsRemoved,
        int tablesCleared,
        int providerKeyCount,
        int changedColumnCount,
        int changedIndexValueCount,
        bool usedConservativeFallback,
        TimeSpan duration)
    {
        Interlocked.Increment(ref cacheInvalidationOperations);
        Interlocked.Add(ref cacheInvalidationRowsRemoved, rowsRemoved);
        Interlocked.Add(ref cacheInvalidationTablesCleared, tablesCleared);
        Interlocked.Add(ref cacheInvalidationProviderKeys, providerKeyCount);
        Interlocked.Add(ref cacheInvalidationChangedColumns, changedColumnCount);
        Interlocked.Add(ref cacheInvalidationChangedIndexValues, changedIndexValueCount);
        Interlocked.Add(
            ref cacheInvalidationApproximateWork,
            CacheInvalidationMetricsSnapshot.GetApproximateWork(
                rowsRemoved,
                tablesCleared,
                providerKeyCount,
                changedColumnCount,
                changedIndexValueCount));

        if (usedConservativeFallback)
            Interlocked.Increment(ref cacheInvalidationConservativeFallbackOperations);
        else
            Interlocked.Increment(ref cacheInvalidationPreciseOperations);

        switch (scope)
        {
            case CacheInvalidationScope.Database:
                Interlocked.Increment(ref cacheInvalidationDatabaseScopeOperations);
                break;
            case CacheInvalidationScope.Table:
                Interlocked.Increment(ref cacheInvalidationTableScopeOperations);
                break;
            case CacheInvalidationScope.Row:
                Interlocked.Increment(ref cacheInvalidationRowScopeOperations);
                break;
            case CacheInvalidationScope.Rows:
                Interlocked.Increment(ref cacheInvalidationRowsScopeOperations);
                break;
        }

        Interlocked.Add(ref cacheInvalidationDurationMicroseconds, ToMicroseconds(duration));
    }

    internal void RecordRelationReferenceCacheHit() => Interlocked.Increment(ref relationReferenceCacheHits);
    internal void RecordRelationReferenceLoad() => Interlocked.Increment(ref relationReferenceLoads);
    internal void RecordRelationCollectionCacheHit() => Interlocked.Increment(ref relationCollectionCacheHits);
    internal void RecordRelationCollectionLoad() => Interlocked.Increment(ref relationCollectionLoads);

    internal void RecordCacheNotificationSubscribe(int approximateQueueDepth)
    {
        Interlocked.Increment(ref cacheNotificationSubscriptions);
        Interlocked.Exchange(ref cacheNotificationApproximateCurrentQueueDepth, approximateQueueDepth);
        RecordCacheNotificationApproximatePeakQueueDepth(approximateQueueDepth);
    }

    internal void RecordCacheNotificationNotifySweep(int snapshotEntries, int liveSubscribers, int currentQueueDepth)
    {
        Interlocked.Increment(ref cacheNotificationNotifySweeps);
        Interlocked.Exchange(ref cacheNotificationApproximateCurrentQueueDepth, currentQueueDepth);
        Interlocked.Exchange(ref cacheNotificationLastNotifySnapshotEntries, snapshotEntries);
        Interlocked.Exchange(ref cacheNotificationLastNotifyLiveSubscribers, liveSubscribers);
        Interlocked.Add(ref cacheNotificationNotifySnapshotEntries, snapshotEntries);
        Interlocked.Add(ref cacheNotificationNotifyLiveSubscribers, liveSubscribers);
    }

    internal void RecordCacheNotificationCleanSweep(int snapshotEntries, int requeuedSubscribers, int droppedSubscribers, int currentQueueDepth)
    {
        Interlocked.Increment(ref cacheNotificationCleanSweeps);
        Interlocked.Exchange(ref cacheNotificationApproximateCurrentQueueDepth, currentQueueDepth);
        Interlocked.Exchange(ref cacheNotificationLastCleanSnapshotEntries, snapshotEntries);
        Interlocked.Exchange(ref cacheNotificationLastCleanRequeuedSubscribers, requeuedSubscribers);
        Interlocked.Exchange(ref cacheNotificationLastCleanDroppedSubscribers, droppedSubscribers);
        Interlocked.Add(ref cacheNotificationCleanSnapshotEntries, snapshotEntries);
        Interlocked.Add(ref cacheNotificationCleanRequeuedSubscribers, requeuedSubscribers);
        Interlocked.Add(ref cacheNotificationCleanDroppedSubscribers, droppedSubscribers);
    }

    internal void RecordCacheNotificationCleanBusySkip() => Interlocked.Increment(ref cacheNotificationCleanBusySkips);

    internal void Reset()
    {
        Interlocked.Exchange(ref currentRows, 0);
        Interlocked.Exchange(ref currentTransactionRows, 0);
        Interlocked.Exchange(ref currentBytes, 0);
        Interlocked.Exchange(ref currentEstimatedCacheBytes, 0);
        Interlocked.Exchange(ref currentRowStoreOverheadBytes, 0);
        Interlocked.Exchange(ref currentTransactionRowPayloadBytes, 0);
        Interlocked.Exchange(ref currentTransactionRowStoreOverheadBytes, 0);
        Interlocked.Exchange(ref currentIndexPayloadBytes, 0);
        Interlocked.Exchange(ref currentIndexOverheadBytes, 0);
        Interlocked.Exchange(ref currentRelationObjectBytes, 0);
        Interlocked.Exchange(ref currentNotificationBytes, 0);
        Interlocked.Exchange(ref currentSnapshotBytes, 0);
        Interlocked.Exchange(ref currentIndexEntries, 0);
        Interlocked.Exchange(ref mutationInserts, 0);
        Interlocked.Exchange(ref mutationUpdates, 0);
        Interlocked.Exchange(ref mutationDeletes, 0);
        Interlocked.Exchange(ref mutationFailures, 0);
        Interlocked.Exchange(ref mutationAffectedRows, 0);
        Interlocked.Exchange(ref mutationDurationMicroseconds, 0);
        Interlocked.Exchange(ref cacheCleanupOperations, 0);
        Interlocked.Exchange(ref cacheCleanupRowsRemoved, 0);
        Interlocked.Exchange(ref cacheCleanupDurationMicroseconds, 0);
        Interlocked.Exchange(ref cacheInvalidationOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationRowsRemoved, 0);
        Interlocked.Exchange(ref cacheInvalidationTablesCleared, 0);
        Interlocked.Exchange(ref cacheInvalidationProviderKeys, 0);
        Interlocked.Exchange(ref cacheInvalidationChangedColumns, 0);
        Interlocked.Exchange(ref cacheInvalidationChangedIndexValues, 0);
        Interlocked.Exchange(ref cacheInvalidationApproximateWork, 0);
        Interlocked.Exchange(ref cacheInvalidationPreciseOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationConservativeFallbackOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationDatabaseScopeOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationTableScopeOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationRowScopeOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationRowsScopeOperations, 0);
        Interlocked.Exchange(ref cacheInvalidationDurationMicroseconds, 0);
        Interlocked.Exchange(ref rowCacheHits, 0);
        Interlocked.Exchange(ref rowCacheMisses, 0);
        Interlocked.Exchange(ref databaseRowsLoaded, 0);
        Interlocked.Exchange(ref rowMaterializations, 0);
        Interlocked.Exchange(ref rowCacheStores, 0);

        Interlocked.Exchange(ref relationReferenceCacheHits, 0);
        Interlocked.Exchange(ref relationReferenceLoads, 0);
        Interlocked.Exchange(ref relationCollectionCacheHits, 0);
        Interlocked.Exchange(ref relationCollectionLoads, 0);

        Interlocked.Exchange(ref cacheNotificationSubscriptions, 0);
        Interlocked.Exchange(ref cacheNotificationApproximateCurrentQueueDepth, 0);
        Interlocked.Exchange(ref cacheNotificationLastNotifySnapshotEntries, 0);
        Interlocked.Exchange(ref cacheNotificationLastNotifyLiveSubscribers, 0);
        Interlocked.Exchange(ref cacheNotificationNotifySweeps, 0);
        Interlocked.Exchange(ref cacheNotificationNotifySnapshotEntries, 0);
        Interlocked.Exchange(ref cacheNotificationNotifyLiveSubscribers, 0);
        Interlocked.Exchange(ref cacheNotificationLastCleanSnapshotEntries, 0);
        Interlocked.Exchange(ref cacheNotificationLastCleanRequeuedSubscribers, 0);
        Interlocked.Exchange(ref cacheNotificationLastCleanDroppedSubscribers, 0);
        Interlocked.Exchange(ref cacheNotificationCleanSweeps, 0);
        Interlocked.Exchange(ref cacheNotificationCleanSnapshotEntries, 0);
        Interlocked.Exchange(ref cacheNotificationCleanRequeuedSubscribers, 0);
        Interlocked.Exchange(ref cacheNotificationCleanDroppedSubscribers, 0);
        Interlocked.Exchange(ref cacheNotificationCleanBusySkips, 0);
        Interlocked.Exchange(ref cacheNotificationApproximatePeakQueueDepth, 0);
    }

    internal bool HasActivity()
        => Interlocked.Read(ref currentRows) != 0 ||
           Interlocked.Read(ref currentTransactionRows) != 0 ||
           Interlocked.Read(ref currentBytes) != 0 ||
           Interlocked.Read(ref currentEstimatedCacheBytes) != 0 ||
           Interlocked.Read(ref currentRowStoreOverheadBytes) != 0 ||
           Interlocked.Read(ref currentTransactionRowPayloadBytes) != 0 ||
           Interlocked.Read(ref currentTransactionRowStoreOverheadBytes) != 0 ||
           Interlocked.Read(ref currentIndexPayloadBytes) != 0 ||
           Interlocked.Read(ref currentIndexOverheadBytes) != 0 ||
           Interlocked.Read(ref currentRelationObjectBytes) != 0 ||
           Interlocked.Read(ref currentNotificationBytes) != 0 ||
           Interlocked.Read(ref currentSnapshotBytes) != 0 ||
           Interlocked.Read(ref currentIndexEntries) != 0 ||
           Interlocked.Read(ref mutationInserts) != 0 ||
           Interlocked.Read(ref mutationUpdates) != 0 ||
           Interlocked.Read(ref mutationDeletes) != 0 ||
           Interlocked.Read(ref mutationFailures) != 0 ||
           Interlocked.Read(ref mutationAffectedRows) != 0 ||
           Interlocked.Read(ref cacheCleanupOperations) != 0 ||
           Interlocked.Read(ref cacheCleanupRowsRemoved) != 0 ||
           Interlocked.Read(ref cacheInvalidationOperations) != 0 ||
           Interlocked.Read(ref cacheInvalidationRowsRemoved) != 0 ||
           Interlocked.Read(ref cacheInvalidationTablesCleared) != 0 ||
           Interlocked.Read(ref rowCacheHits) != 0 ||
           Interlocked.Read(ref rowCacheMisses) != 0 ||
           Interlocked.Read(ref databaseRowsLoaded) != 0 ||
           Interlocked.Read(ref rowMaterializations) != 0 ||
           Interlocked.Read(ref rowCacheStores) != 0 ||
           Interlocked.Read(ref relationReferenceCacheHits) != 0 ||
           Interlocked.Read(ref relationReferenceLoads) != 0 ||
           Interlocked.Read(ref relationCollectionCacheHits) != 0 ||
           Interlocked.Read(ref relationCollectionLoads) != 0 ||
           Interlocked.Read(ref cacheNotificationSubscriptions) != 0 ||
           Interlocked.Read(ref cacheNotificationApproximateCurrentQueueDepth) != 0 ||
           Interlocked.Read(ref cacheNotificationNotifySweeps) != 0 ||
           Interlocked.Read(ref cacheNotificationCleanSweeps) != 0 ||
           Interlocked.Read(ref cacheNotificationCleanBusySkips) != 0;

    internal DataLinqTableMetricsSnapshot Snapshot()
        => new(
            TableName: TableName,
            Mutations: new MutationMetricsSnapshot(
                Inserts: Interlocked.Read(ref mutationInserts),
                Updates: Interlocked.Read(ref mutationUpdates),
                Deletes: Interlocked.Read(ref mutationDeletes),
                Failures: Interlocked.Read(ref mutationFailures),
                AffectedRows: Interlocked.Read(ref mutationAffectedRows),
                TotalDurationMicroseconds: Interlocked.Read(ref mutationDurationMicroseconds)),
            Occupancy: new CacheOccupancyMetricsSnapshot(
                Rows: Interlocked.Read(ref currentRows),
                TransactionRows: Interlocked.Read(ref currentTransactionRows),
                RowPayloadBytes: Interlocked.Read(ref currentBytes),
                EstimatedCacheBytes: Interlocked.Read(ref currentEstimatedCacheBytes),
                RowStoreOverheadBytes: Interlocked.Read(ref currentRowStoreOverheadBytes),
                TransactionRowPayloadBytes: Interlocked.Read(ref currentTransactionRowPayloadBytes),
                TransactionRowStoreOverheadBytes: Interlocked.Read(ref currentTransactionRowStoreOverheadBytes),
                IndexPayloadBytes: Interlocked.Read(ref currentIndexPayloadBytes),
                IndexOverheadBytes: Interlocked.Read(ref currentIndexOverheadBytes),
                RelationObjectBytes: Interlocked.Read(ref currentRelationObjectBytes),
                NotificationBytes: Interlocked.Read(ref currentNotificationBytes),
                SnapshotBytes: Interlocked.Read(ref currentSnapshotBytes),
                IndexEntries: Interlocked.Read(ref currentIndexEntries)),
            Cleanup: new CacheCleanupMetricsSnapshot(
                Operations: Interlocked.Read(ref cacheCleanupOperations),
                RowsRemoved: Interlocked.Read(ref cacheCleanupRowsRemoved),
                TotalDurationMicroseconds: Interlocked.Read(ref cacheCleanupDurationMicroseconds)),
            CacheInvalidations: new CacheInvalidationMetricsSnapshot(
                Operations: Interlocked.Read(ref cacheInvalidationOperations),
                RowsRemoved: Interlocked.Read(ref cacheInvalidationRowsRemoved),
                TablesCleared: Interlocked.Read(ref cacheInvalidationTablesCleared),
                ProviderKeys: Interlocked.Read(ref cacheInvalidationProviderKeys),
                ChangedColumns: Interlocked.Read(ref cacheInvalidationChangedColumns),
                ChangedIndexValues: Interlocked.Read(ref cacheInvalidationChangedIndexValues),
                ApproximateWork: Interlocked.Read(ref cacheInvalidationApproximateWork),
                PreciseOperations: Interlocked.Read(ref cacheInvalidationPreciseOperations),
                ConservativeFallbackOperations: Interlocked.Read(ref cacheInvalidationConservativeFallbackOperations),
                DatabaseScopeOperations: Interlocked.Read(ref cacheInvalidationDatabaseScopeOperations),
                TableScopeOperations: Interlocked.Read(ref cacheInvalidationTableScopeOperations),
                RowScopeOperations: Interlocked.Read(ref cacheInvalidationRowScopeOperations),
                RowsScopeOperations: Interlocked.Read(ref cacheInvalidationRowsScopeOperations),
                TotalDurationMicroseconds: Interlocked.Read(ref cacheInvalidationDurationMicroseconds)),
            Relations: new RelationMetricsSnapshot(
                ReferenceCacheHits: Interlocked.Read(ref relationReferenceCacheHits),
                ReferenceLoads: Interlocked.Read(ref relationReferenceLoads),
                CollectionCacheHits: Interlocked.Read(ref relationCollectionCacheHits),
                CollectionLoads: Interlocked.Read(ref relationCollectionLoads)),
            RowCache: new RowCacheMetricsSnapshot(
                Hits: Interlocked.Read(ref rowCacheHits),
                Misses: Interlocked.Read(ref rowCacheMisses),
                DatabaseRowsLoaded: Interlocked.Read(ref databaseRowsLoaded),
                Materializations: Interlocked.Read(ref rowMaterializations),
                Stores: Interlocked.Read(ref rowCacheStores)),
            CacheNotifications: new CacheNotificationMetricsSnapshot(
                Subscriptions: Interlocked.Read(ref cacheNotificationSubscriptions),
                ApproximateCurrentQueueDepth: Interlocked.Read(ref cacheNotificationApproximateCurrentQueueDepth),
                LastNotifySnapshotEntries: Interlocked.Read(ref cacheNotificationLastNotifySnapshotEntries),
                LastNotifyLiveSubscribers: Interlocked.Read(ref cacheNotificationLastNotifyLiveSubscribers),
                NotifySweeps: Interlocked.Read(ref cacheNotificationNotifySweeps),
                NotifySnapshotEntries: Interlocked.Read(ref cacheNotificationNotifySnapshotEntries),
                NotifyLiveSubscribers: Interlocked.Read(ref cacheNotificationNotifyLiveSubscribers),
                LastCleanSnapshotEntries: Interlocked.Read(ref cacheNotificationLastCleanSnapshotEntries),
                LastCleanRequeuedSubscribers: Interlocked.Read(ref cacheNotificationLastCleanRequeuedSubscribers),
                LastCleanDroppedSubscribers: Interlocked.Read(ref cacheNotificationLastCleanDroppedSubscribers),
                CleanSweeps: Interlocked.Read(ref cacheNotificationCleanSweeps),
                CleanSnapshotEntries: Interlocked.Read(ref cacheNotificationCleanSnapshotEntries),
                CleanRequeuedSubscribers: Interlocked.Read(ref cacheNotificationCleanRequeuedSubscribers),
                CleanDroppedSubscribers: Interlocked.Read(ref cacheNotificationCleanDroppedSubscribers),
                CleanBusySkips: Interlocked.Read(ref cacheNotificationCleanBusySkips),
                ApproximatePeakQueueDepth: Interlocked.Read(ref cacheNotificationApproximatePeakQueueDepth)));

    internal CacheNotificationMetricsSnapshot GetCacheNotificationSnapshot()
        => new(
            Subscriptions: Interlocked.Read(ref cacheNotificationSubscriptions),
            ApproximateCurrentQueueDepth: Interlocked.Read(ref cacheNotificationApproximateCurrentQueueDepth),
            LastNotifySnapshotEntries: Interlocked.Read(ref cacheNotificationLastNotifySnapshotEntries),
            LastNotifyLiveSubscribers: Interlocked.Read(ref cacheNotificationLastNotifyLiveSubscribers),
            NotifySweeps: Interlocked.Read(ref cacheNotificationNotifySweeps),
            NotifySnapshotEntries: Interlocked.Read(ref cacheNotificationNotifySnapshotEntries),
            NotifyLiveSubscribers: Interlocked.Read(ref cacheNotificationNotifyLiveSubscribers),
            LastCleanSnapshotEntries: Interlocked.Read(ref cacheNotificationLastCleanSnapshotEntries),
            LastCleanRequeuedSubscribers: Interlocked.Read(ref cacheNotificationLastCleanRequeuedSubscribers),
            LastCleanDroppedSubscribers: Interlocked.Read(ref cacheNotificationLastCleanDroppedSubscribers),
            CleanSweeps: Interlocked.Read(ref cacheNotificationCleanSweeps),
            CleanSnapshotEntries: Interlocked.Read(ref cacheNotificationCleanSnapshotEntries),
            CleanRequeuedSubscribers: Interlocked.Read(ref cacheNotificationCleanRequeuedSubscribers),
            CleanDroppedSubscribers: Interlocked.Read(ref cacheNotificationCleanDroppedSubscribers),
            CleanBusySkips: Interlocked.Read(ref cacheNotificationCleanBusySkips),
            ApproximatePeakQueueDepth: Interlocked.Read(ref cacheNotificationApproximatePeakQueueDepth));

    private void RecordCacheNotificationApproximatePeakQueueDepth(int approximateQueueDepth)
    {
        long currentPeak;
        do
        {
            currentPeak = Interlocked.Read(ref cacheNotificationApproximatePeakQueueDepth);
            if (approximateQueueDepth <= currentPeak)
                return;
        }
        while (Interlocked.CompareExchange(ref cacheNotificationApproximatePeakQueueDepth, approximateQueueDepth, currentPeak) != currentPeak);
    }

    private static long ToMicroseconds(TimeSpan duration)
        => (long)Math.Round(duration.TotalMilliseconds * 1000d, MidpointRounding.AwayFromZero);
}

public static class DataLinqMetrics
{
    // Provider identity owns membership. A callback can update its captured state but cannot
    // publish it again after disposal. Interface-only providers have no common disposal hook.
    private static readonly ConditionalWeakTable<IDatabaseProvider, DataLinqProviderMetricsState> providers = new();
    private static readonly Lazy<DataLinqProviderMetricsState> unknown = new(static () => new(null));
    internal static DataLinqProviderMetricsState Unknown => unknown.Value;

    internal static void Register(DatabaseProvider provider) => providers.Add(provider, provider.Metrics);
    internal static void Unregister(DatabaseProvider provider) => providers.Remove(provider);

    internal static DataLinqProviderMetricsState ForProvider(IDatabaseProvider provider) =>
        provider is DatabaseProvider root ? root.Metrics : providers.GetValue(provider, static p => new(p));

    private static IEnumerable<DataLinqProviderMetricsState> CurrentProviders()
    {
        foreach (var registration in providers)
            yield return registration.Value;
        if (unknown.IsValueCreated)
            yield return unknown.Value;
    }

    // Include idle registrations that the public snapshot deliberately omits.
    internal static int? RegisteredTableCount(IDatabaseProvider provider) =>
        providers.TryGetValue(provider, out var state) ? state.TableCount : null;

    /// <summary>
    /// Sums the active providers in this snapshot. Disposed providers no longer contribute to totals.
    /// </summary>
    public static DataLinqMetricsSnapshot Snapshot()
    {
        var providerSnapshots = CurrentProviders()
            .Where(x => x.HasActivity())
            .Select(x => x.Snapshot())
            .OrderBy(x => x.DatabaseName, StringComparer.Ordinal)
            .ThenBy(x => x.ProviderTypeName, StringComparer.Ordinal)
            .ThenBy(x => x.ProviderInstanceId, StringComparer.Ordinal)
            .ToArray();

        return new DataLinqMetricsSnapshot(
            Queries: QueryMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Queries)),
            Commands: CommandMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Commands)),
            Transactions: TransactionMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Transactions)),
            Mutations: MutationMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Mutations)),
            Occupancy: CacheOccupancyMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Occupancy)),
            Cleanup: CacheCleanupMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Cleanup)),
            CacheInvalidations: CacheInvalidationMetricsSnapshot.Sum(providerSnapshots.Select(x => x.CacheInvalidations)),
            Relations: RelationMetricsSnapshot.Sum(providerSnapshots.Select(x => x.Relations)),
            RowCache: RowCacheMetricsSnapshot.Sum(providerSnapshots.Select(x => x.RowCache)),
            CacheNotifications: CacheNotificationMetricsSnapshot.Sum(providerSnapshots.Select(x => x.CacheNotifications)),
            Providers: providerSnapshots);
    }

    /// <summary>
    /// Resets all metrics currently tracked by this DataLinq runtime instance.
    /// </summary>
    public static void Reset()
    {
        foreach (var providerState in CurrentProviders())
            providerState.Reset();
    }

    internal static DataLinqTableMetricsHandle RegisterTable(IDatabaseProvider databaseProvider, string tableName)
        => ForProvider(databaseProvider).GetOrCreateTable(tableName);

    internal static void RecordEntityQueryExecution(IDatabaseProvider databaseProvider)
        => ForProvider(databaseProvider).RecordEntityQueryExecution();

    internal static void RecordScalarQueryExecution(IDatabaseProvider databaseProvider)
        => ForProvider(databaseProvider).RecordScalarQueryExecution();

    internal static void RecordQueryExecution(DataLinqTelemetryContext context, bool scalar)
    {
        var provider = context.Metrics;
        if (scalar) provider.RecordScalarQueryExecution();
        else provider.RecordEntityQueryExecution();
    }

    internal static void RecordCommandExecution(DataLinqTelemetryContext telemetryContext, string commandKind, bool succeeded, TimeSpan duration)
        => telemetryContext.Metrics.RecordCommandExecution(commandKind, succeeded, duration);

    internal static void RecordTransactionStarted(DataLinqTelemetryContext telemetryContext)
        => telemetryContext.Metrics.RecordTransactionStarted();

    internal static void RecordTransactionCompleted(DataLinqTelemetryContext telemetryContext, DatabaseTransactionStatus outcome, bool succeeded, TimeSpan duration)
        => telemetryContext.Metrics.RecordTransactionCompleted(outcome, succeeded, duration);

    internal static void RecordMutationExecution(DataLinqTelemetryContext telemetryContext, string tableName, TransactionChangeType mutationType, bool succeeded, int affectedRows, TimeSpan duration)
    {
        var provider = telemetryContext.Metrics;
        provider.RecordMutationExecution(mutationType, succeeded, affectedRows, duration);
        provider.GetOrCreateTable(tableName).RecordMutationExecution(mutationType, succeeded, affectedRows, duration);
    }

    internal static void RecordCacheInvalidation(
        DataLinqTelemetryContext telemetryContext,
        string tableName,
        CacheInvalidationScope scope,
        int rowsRemoved,
        int tablesCleared,
        int providerKeyCount,
        int changedColumnCount,
        int changedIndexValueCount,
        bool usedConservativeFallback,
        TimeSpan duration) =>
        telemetryContext.Metrics
            .GetOrCreateTable(tableName)
            .RecordCacheInvalidation(
                scope,
                rowsRemoved,
                tablesCleared,
                providerKeyCount,
                changedColumnCount,
                changedIndexValueCount,
                usedConservativeFallback,
                duration);
}
