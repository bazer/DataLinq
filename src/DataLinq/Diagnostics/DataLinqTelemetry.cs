using System;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Collections.Concurrent;
using System.Collections.Generic;
using DataLinq.Cache;
using DataLinq.Execution;
using DataLinq.Interfaces;
using DataLinq.Mutation;

namespace DataLinq.Diagnostics;

internal readonly record struct DataLinqTelemetryContext(
    string ProviderInstanceId,
    string ProviderTypeName,
    string DatabaseName,
    DatabaseType DatabaseType,
    DataLinqProviderMetricsState Metrics)
{
    public static DataLinqTelemetryContext FromProvider(IDatabaseProvider? databaseProvider)
        => databaseProvider is null
            ? new DataLinqTelemetryContext(
                ProviderInstanceId: string.Empty,
                ProviderTypeName: "Unknown",
                DatabaseName: string.Empty,
                DatabaseType: DatabaseType.Unknown,
                Metrics: DataLinqMetrics.Unknown)
            : new DataLinqTelemetryContext(
                ProviderInstanceId: databaseProvider.TelemetryInstanceId,
                ProviderTypeName: databaseProvider.GetType().Name,
                DatabaseName: databaseProvider.DatabaseName,
                DatabaseType: databaseProvider.DatabaseType,
                Metrics: DataLinqMetrics.ForProvider(databaseProvider));
}

internal static class DataLinqTelemetry
{
    private const string InstrumentationName = "DataLinq";
    private static readonly string? InstrumentationVersion = typeof(DatabaseProvider).Assembly.GetName().Version?.ToString();
    private static readonly ConcurrentDictionary<string, CacheGaugeRegistration> CacheGaugeRegistrations = new(StringComparer.Ordinal);

    private static readonly Meter Meter = new(InstrumentationName, InstrumentationVersion);
    private static readonly ActivitySource ActivitySource = new(InstrumentationName, InstrumentationVersion);

    internal static bool HasActivityListeners => ActivitySource.HasListeners();

    private static readonly Counter<long> CommandCounter = Meter.CreateCounter<long>(
        "datalinq.db.commands",
        unit: "{command}",
        description: "Number of database commands executed by DataLinq.");
    private static readonly Counter<long> QueryCounter = Meter.CreateCounter<long>(
        "datalinq.queries",
        unit: "{query}",
        description: "Number of DataLinq queries executed.");
    private static readonly Histogram<double> QueryDuration = Meter.CreateHistogram<double>(
        "datalinq.query.duration",
        unit: "ms",
        description: "DataLinq end-to-end query execution duration in milliseconds.");
    private static readonly Histogram<double> CommandDuration = Meter.CreateHistogram<double>(
        "datalinq.db.command.duration",
        unit: "ms",
        description: "Database command execution duration in milliseconds.");
    private static readonly Counter<long> TransactionStartCounter = Meter.CreateCounter<long>(
        "datalinq.db.transactions.started",
        unit: "{transaction}",
        description: "Number of database transactions started by DataLinq.");
    private static readonly Counter<long> TransactionCompleteCounter = Meter.CreateCounter<long>(
        "datalinq.db.transactions.completed",
        unit: "{transaction}",
        description: "Number of database transactions completed by DataLinq.");
    private static readonly Histogram<double> TransactionDuration = Meter.CreateHistogram<double>(
        "datalinq.db.transaction.duration",
        unit: "ms",
        description: "Database transaction duration in milliseconds.");
    private static readonly Counter<long> MutationCounter = Meter.CreateCounter<long>(
        "datalinq.db.mutations",
        unit: "{mutation}",
        description: "Number of DataLinq mutations executed.");
    private static readonly Counter<long> MutationAffectedRowsCounter = Meter.CreateCounter<long>(
        "datalinq.db.mutation.affected_rows",
        unit: "{row}",
        description: "Number of rows reported as affected by DataLinq mutations.");
    private static readonly Histogram<double> MutationDuration = Meter.CreateHistogram<double>(
        "datalinq.db.mutation.duration",
        unit: "ms",
        description: "DataLinq mutation execution duration in milliseconds.");
    private static readonly Counter<long> CacheRowsRemovedCounter = Meter.CreateCounter<long>(
        "datalinq.cache.rows.removed",
        unit: "{row}",
        description: "Number of rows removed from DataLinq caches.");
    private static readonly Counter<long> CacheRowAccessCounter = Meter.CreateCounter<long>(
        "datalinq.cache.rows.access",
        unit: "{row}",
        description: "Number of DataLinq row-cache hits, misses, and stores.");
    private static readonly Counter<long> RelationAccessCounter = Meter.CreateCounter<long>(
        "datalinq.cache.relations",
        unit: "{relation}",
        description: "Number of DataLinq relation-cache hits and relation loads.");
    private static readonly Counter<long> CacheMaintenanceCounter = Meter.CreateCounter<long>(
        "datalinq.cache.maintenance.operations",
        unit: "{operation}",
        description: "Number of DataLinq cache maintenance operations.");
    private static readonly Histogram<double> CacheMaintenanceDuration = Meter.CreateHistogram<double>(
        "datalinq.cache.maintenance.duration",
        unit: "ms",
        description: "Duration of DataLinq cache maintenance operations in milliseconds.");
    private static readonly Histogram<long> CacheCleanupEstimatedBytes = Meter.CreateHistogram<long>(
        "datalinq.cache.cleanup.estimated_bytes",
        unit: "By",
        description: "Estimated cache bytes before, after, and targeted by DataLinq cache cleanup.");
    private static readonly Counter<long> CacheInvalidationCounter = Meter.CreateCounter<long>(
        "datalinq.cache.invalidations",
        unit: "{invalidation}",
        description: "Number of DataLinq cache invalidation records.");
    private static readonly Counter<long> CacheInvalidationRowsRemovedCounter = Meter.CreateCounter<long>(
        "datalinq.cache.invalidation.rows_removed",
        unit: "{row}",
        description: "Number of rows removed by DataLinq cache invalidation.");
    private static readonly Counter<long> CacheInvalidationTablesClearedCounter = Meter.CreateCounter<long>(
        "datalinq.cache.invalidation.tables_cleared",
        unit: "{table}",
        description: "Number of table caches cleared by DataLinq cache invalidation.");
    private static readonly Counter<long> CacheInvalidationWorkCounter = Meter.CreateCounter<long>(
        "datalinq.cache.invalidation.work",
        unit: "{item}",
        description: "Approximate invalidation work units: rows removed, table clears, provider keys, changed columns, and changed index descriptors.");
    private static readonly Histogram<double> CacheInvalidationDuration = Meter.CreateHistogram<double>(
        "datalinq.cache.invalidation.duration",
        unit: "ms",
        description: "Duration of DataLinq cache invalidation operations in milliseconds.");
    private static readonly ObservableGauge<long> CacheRowsGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.rows",
        ObserveCacheRows,
        unit: "{row}",
        description: "Current number of rows stored in DataLinq row caches.");
    private static readonly ObservableGauge<long> CacheTransactionRowsGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.transaction.rows",
        ObserveCacheTransactionRows,
        unit: "{row}",
        description: "Current number of rows stored in DataLinq transaction-local caches.");
    private static readonly ObservableGauge<long> CacheBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.bytes",
        ObserveCacheBytes,
        unit: "By",
        description: "Current estimated row-payload bytes in DataLinq row caches, not total cache memory footprint.");
    private static readonly ObservableGauge<long> CacheRowPayloadBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.row_payload.bytes",
        ObserveCacheRowPayloadBytes,
        unit: "By",
        description: "Current estimated row-payload bytes in DataLinq row caches. This is an explicit alias for datalinq.cache.bytes.");
    private static readonly ObservableGauge<long> CacheEstimatedBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.estimated.bytes",
        ObserveCacheEstimatedBytes,
        unit: "By",
        description: "Current estimated DataLinq cache memory footprint across row payloads and tracked cache containers.");
    private static readonly ObservableGauge<long> CacheRowStoreOverheadBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.row_store_overhead.bytes",
        ObserveCacheRowStoreOverheadBytes,
        unit: "By",
        description: "Current estimated DataLinq row-cache container overhead bytes.");
    private static readonly ObservableGauge<long> CacheTransactionRowPayloadBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.transaction.row_payload.bytes",
        ObserveCacheTransactionRowPayloadBytes,
        unit: "By",
        description: "Current estimated row-payload bytes retained by DataLinq transaction-local caches.");
    private static readonly ObservableGauge<long> CacheTransactionRowStoreOverheadBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.transaction.row_store_overhead.bytes",
        ObserveCacheTransactionRowStoreOverheadBytes,
        unit: "By",
        description: "Current estimated container overhead bytes retained by DataLinq transaction-local caches.");
    private static readonly ObservableGauge<long> CacheIndexPayloadBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.index.payload.bytes",
        ObserveCacheIndexPayloadBytes,
        unit: "By",
        description: "Current estimated payload bytes retained by loaded DataLinq index caches.");
    private static readonly ObservableGauge<long> CacheIndexOverheadBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.index.overhead.bytes",
        ObserveCacheIndexOverheadBytes,
        unit: "By",
        description: "Current estimated container overhead bytes retained by loaded DataLinq index caches.");
    private static readonly ObservableGauge<long> CacheRelationObjectBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.relation_object.bytes",
        ObserveCacheRelationObjectBytes,
        unit: "By",
        description: "Current estimated bytes retained by DataLinq relation object metadata.");
    private static readonly ObservableGauge<long> CacheNotificationBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.notification.bytes",
        ObserveCacheNotificationBytes,
        unit: "By",
        description: "Current estimated bytes retained by DataLinq cache notification managers.");
    private static readonly ObservableGauge<long> CacheSnapshotBytesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.snapshot.bytes",
        ObserveCacheSnapshotBytes,
        unit: "By",
        description: "Current estimated bytes retained by DataLinq cache history snapshots.");
    private static readonly ObservableGauge<long> CacheIndexEntriesGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.index.entries",
        ObserveCacheIndexEntries,
        unit: "{entry}",
        description: "Current number of entries stored in DataLinq index caches.");
    private static readonly ObservableGauge<long> CacheNotificationQueueDepthGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.notifications.queue_depth",
        ObserveCacheNotificationQueueDepth,
        unit: "{subscriber}",
        description: "Approximate current number of queued cache-notification subscribers.");
    private static readonly ObservableGauge<long> CacheNotificationPeakQueueDepthGauge = Meter.CreateObservableGauge<long>(
        "datalinq.cache.notifications.peak_queue_depth",
        ObserveCacheNotificationPeakQueueDepth,
        unit: "{subscriber}",
        description: "Highest approximate cache-notification queue depth observed for a DataLinq table.");

    internal static string GetCommandOperation(IDbCommand command)
    {
        var commandText = command.CommandText;
        if (string.IsNullOrWhiteSpace(commandText))
            return "unknown";

        var span = commandText.AsSpan().TrimStart();
        var tokenLength = 0;

        while (tokenLength < span.Length)
        {
            var ch = span[tokenLength];
            if (!char.IsLetter(ch) && ch != '_')
                break;

            tokenLength++;
        }

        if (tokenLength == 0)
            return "unknown";

        return span[..tokenLength].ToString().ToLowerInvariant();
    }

    internal static string GetTransactionOutcome(DatabaseTransactionStatus status)
        => status switch
        {
            DatabaseTransactionStatus.Committed => "commit",
            DatabaseTransactionStatus.RolledBack => "rollback",
            DatabaseTransactionStatus.Open => "open",
            DatabaseTransactionStatus.Closed => "closed",
            _ => "unknown"
        };

    internal static Activity? CreateCommandActivity(
        DataLinqTelemetryContext context,
        string commandKind,
        string operation,
        bool transactional,
        TransactionType? transactionType)
    {
        var activity = ActivitySource.CreateActivity("datalinq.db.command", ActivityKind.Client);
        if (activity is null)
            return null;

        ApplyCommonTags(activity, context);
        activity.SetTag("db.operation.name", operation);
        activity.SetTag("datalinq.command.kind", commandKind);
        activity.SetTag("datalinq.transactional", transactional);

        if (transactionType.HasValue)
            activity.SetTag("datalinq.transaction.type", GetTransactionTypeName(transactionType.Value));

        return activity;
    }

    internal static Activity? StartQueryActivity(
        DataLinqTelemetryContext context,
        string tableName,
        string queryKind,
        bool transactional)
    {
        var activity = ActivitySource.StartActivity("datalinq.query", ActivityKind.Internal);
        if (activity is null)
            return null;

        ApplyCommonTags(activity, context);
        activity.SetTag("datalinq.table", tableName);
        activity.SetTag("datalinq.query.kind", queryKind);
        activity.SetTag("datalinq.transactional", transactional);
        return activity;
    }

    internal static void RecordQueryExecution(
        DataLinqTelemetryContext context,
        string tableName,
        string queryKind,
        bool transactional,
        bool succeeded,
        TimeSpan duration)
    {
        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.query.kind", queryKind);
        tags.Add("datalinq.transactional", transactional);
        tags.Add("datalinq.outcome", succeeded ? "success" : "failure");

        QueryCounter.Add(1, tags);
        QueryDuration.Record(duration.TotalMilliseconds, tags);
    }

    internal static Activity? CreateQueryActivity(DataLinqTelemetryContext context, string tableName,
        string queryKind, bool transactional)
    {
        var activity = ActivitySource.CreateActivity("datalinq.query", ActivityKind.Internal);
        if (activity is null) return null;
        ApplyCommonTags(activity, context);
        activity.SetTag("datalinq.table", tableName);
        activity.SetTag("datalinq.query.kind", queryKind);
        activity.SetTag("datalinq.transactional", transactional);
        return activity;
    }

    internal static void RecordQueryExecution(DataLinqTelemetryContext context, string tableName,
        string queryKind, bool transactional, bool succeeded, TimeSpan duration, ref ExecutionFailures? failures,
        ExecutionOperationKind operation = ExecutionOperationKind.Query)
    {
        if (!QueryCounter.Enabled && !QueryDuration.Enabled) return;
        var reportingScope = ExecutionFailureScope.Current;
        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.query.kind", queryKind);
        tags.Add("datalinq.transactional", transactional);
        tags.Add("datalinq.outcome", succeeded ? "success" : "failure");
        if (QueryCounter.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { QueryCounter.Add(1, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
        if (QueryDuration.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { QueryDuration.Record(duration.TotalMilliseconds, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
    }

    internal static void RecordCommand(
        DataLinqTelemetryContext context,
        string commandKind,
        string operation,
        bool transactional,
        TransactionType? transactionType,
        bool succeeded,
        TimeSpan duration,
        ref ExecutionFailures? failures)
    {
        DataLinqMetrics.RecordCommandExecution(context, commandKind, succeeded, duration);
        if (!CommandCounter.Enabled && !CommandDuration.Enabled) return;
        var reportingScope = ExecutionFailureScope.Current;
        var tags = CreateCommonTags(context);
        tags.Add("db.operation.name", operation);
        tags.Add("datalinq.command.kind", commandKind);
        tags.Add("datalinq.transactional", transactional);
        tags.Add("datalinq.outcome", succeeded ? "success" : "failure");

        if (transactionType.HasValue)
            tags.Add("datalinq.transaction.type", GetTransactionTypeName(transactionType.Value));

        if (CommandCounter.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { CommandCounter.Add(1, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, ExecutionOperationKind.Unknown); }
        }
        if (CommandDuration.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { CommandDuration.Record(duration.TotalMilliseconds, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, ExecutionOperationKind.Unknown); }
        }
    }

    internal static Activity? StartTransactionActivity(DataLinqTelemetryContext context, TransactionType transactionType)
    {
        var activity = ActivitySource.StartActivity("datalinq.db.transaction", ActivityKind.Client);
        if (activity is null)
            return null;

        ApplyCommonTags(activity, context);
        activity.SetTag("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        return activity;
    }

    internal static void RecordTransactionStarted(DataLinqTelemetryContext context)
    {
        var tags = CreateCommonTags(context);
        TransactionStartCounter.Add(1, tags);
        DataLinqMetrics.RecordTransactionStarted(context);
    }

    internal static void RecordTransactionCompleted(
        DataLinqTelemetryContext context,
        TransactionType transactionType,
        DatabaseTransactionStatus outcome,
        bool succeeded,
        TimeSpan duration)
    {
        var tags = CreateCommonTags(context);
        tags.Add("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        tags.Add("datalinq.outcome", succeeded ? GetTransactionOutcome(outcome) : "failure");

        TransactionCompleteCounter.Add(1, tags);
        TransactionDuration.Record(duration.TotalMilliseconds, tags);
        DataLinqMetrics.RecordTransactionCompleted(context, outcome, succeeded, duration);
    }

    internal static Activity? CreateTransactionActivity(DataLinqTelemetryContext context, TransactionType transactionType)
    {
        var activity = ActivitySource.CreateActivity("datalinq.db.transaction", ActivityKind.Client);
        if (activity is null) return null;
        ApplyCommonTags(activity, context);
        activity.SetTag("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        return activity;
    }

    internal static void RecordTransactionStarted(DataLinqTelemetryContext context, ExecutionOperationKind operation,
        ref ExecutionFailures? failures)
    {
        DataLinqMetrics.RecordTransactionStarted(context);
        if (!TransactionStartCounter.Enabled) return;
        var reportingScope = ExecutionFailureScope.Current;
        using var reporting = ExecutionFailureScope.Begin();
        try { TransactionStartCounter.Add(1, CreateCommonTags(context)); }
        catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
    }

    internal static void RecordTransactionCompleted(DataLinqTelemetryContext context, TransactionType transactionType,
        DatabaseTransactionStatus outcome, bool confirmed, TimeSpan duration, ExecutionOperationKind operation,
        ref ExecutionFailures? failures)
    {
        // Confirmed native completion is independent of later notification failure.
        DataLinqMetrics.RecordTransactionCompleted(context, outcome, confirmed, duration);
        if (!TransactionCompleteCounter.Enabled && !TransactionDuration.Enabled) return;
        var reportingScope = ExecutionFailureScope.Current;
        var tags = CreateCommonTags(context);
        tags.Add("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        tags.Add("datalinq.outcome", confirmed ? GetTransactionOutcome(outcome) : "failure");
        if (TransactionCompleteCounter.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { TransactionCompleteCounter.Add(1, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
        if (TransactionDuration.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { TransactionDuration.Record(duration.TotalMilliseconds, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
    }

    internal static Activity? StartMutationActivity(
        DataLinqTelemetryContext context,
        string tableName,
        TransactionChangeType mutationType,
        TransactionType transactionType)
    {
        var activity = ActivitySource.StartActivity("datalinq.db.mutation", ActivityKind.Client);
        if (activity is null)
            return null;

        ApplyCommonTags(activity, context);
        activity.SetTag("datalinq.table", tableName);
        activity.SetTag("datalinq.mutation.type", GetMutationTypeName(mutationType));
        activity.SetTag("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        return activity;
    }

    internal static void RecordMutationExecution(
        DataLinqTelemetryContext context,
        string tableName,
        TransactionChangeType mutationType,
        TransactionType transactionType,
        bool succeeded,
        int affectedRows,
        TimeSpan duration)
    {
        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.mutation.type", GetMutationTypeName(mutationType));
        tags.Add("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        tags.Add("datalinq.outcome", succeeded ? "success" : "failure");

        MutationCounter.Add(1, tags);

        if (affectedRows > 0)
            MutationAffectedRowsCounter.Add(affectedRows, tags);

        MutationDuration.Record(duration.TotalMilliseconds, tags);
        DataLinqMetrics.RecordMutationExecution(context, tableName, mutationType, succeeded, affectedRows, duration);
    }

    internal static Activity? CreateMutationActivity(DataLinqTelemetryContext context, string tableName,
        TransactionChangeType mutationType, TransactionType transactionType)
    {
        var activity = ActivitySource.CreateActivity("datalinq.db.mutation", ActivityKind.Client);
        if (activity is null) return null;
        ApplyCommonTags(activity, context);
        activity.SetTag("datalinq.table", tableName);
        activity.SetTag("datalinq.mutation.type", GetMutationTypeName(mutationType));
        activity.SetTag("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        return activity;
    }

    internal static void RecordMutationExecution(DataLinqTelemetryContext context, string tableName,
        TransactionChangeType mutationType, TransactionType transactionType, bool succeeded, int affectedRows,
        TimeSpan duration, ExecutionOperationKind operation, ref ExecutionFailures? failures)
    {
        // Aggregate counts describe the settled mutation before reporting starts;
        // a throwing observer cannot suppress this non-callback bookkeeping.
        DataLinqMetrics.RecordMutationExecution(context, tableName, mutationType, succeeded, affectedRows, duration);
        if (!MutationCounter.Enabled && !MutationAffectedRowsCounter.Enabled && !MutationDuration.Enabled) return;
        var reportingScope = ExecutionFailureScope.Current;
        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.mutation.type", GetMutationTypeName(mutationType));
        tags.Add("datalinq.transaction.type", GetTransactionTypeName(transactionType));
        tags.Add("datalinq.outcome", succeeded ? "success" : "failure");
        if (MutationCounter.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { MutationCounter.Add(1, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
        if (affectedRows > 0 && MutationAffectedRowsCounter.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { MutationAffectedRowsCounter.Add(affectedRows, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
        if (MutationDuration.Enabled)
        {
            using var reporting = ExecutionFailureScope.Begin();
            try { MutationDuration.Record(duration.TotalMilliseconds, tags); }
            catch (Exception failure) { ExecutionActivity.AddFailure(failures ??= new(reportingScope), failure, operation); }
        }
    }

    internal static void RecordException(Activity? activity, Exception exception)
    {
        if (activity is null)
            return;

        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.SetTag("error.type", exception.GetType().FullName);
    }

    internal static void RegisterTableCache(
        DataLinqTelemetryContext context,
        string tableName,
        Func<CacheOccupancyMetricsSnapshot> getOccupancySnapshot,
        Func<CacheNotificationMetricsSnapshot> getNotificationSnapshot)
    {
        CacheGaugeRegistrations[GetTableRegistrationKey(context, tableName)] = new CacheGaugeRegistration(
            context,
            tableName,
            getOccupancySnapshot,
            getNotificationSnapshot);
    }

    internal static void UnregisterTableCache(DataLinqTelemetryContext context, string tableName)
    {
        CacheGaugeRegistrations.TryRemove(GetTableRegistrationKey(context, tableName), out _);
    }

    internal static void RecordCacheMaintenance(
        DataLinqTelemetryContext context,
        string tableName,
        string operation,
        int rowsRemoved,
        TimeSpan duration,
        string? cleanupTrigger = null,
        string? cleanupReason = null,
        string? cleanupBasis = null,
        long? estimatedBytesBefore = null,
        long? estimatedBytesAfter = null,
        long? targetEstimatedBytes = null)
    {
        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.cache.operation", operation);
        tags.Add("datalinq.cache.cleanup.trigger", NormalizeDimension(cleanupTrigger, GetDefaultCacheMaintenanceTrigger(operation)));
        tags.Add("datalinq.cache.cleanup.reason", NormalizeDimension(cleanupReason, GetDefaultCacheMaintenanceReason(operation)));
        tags.Add("datalinq.cache.cleanup.basis", NormalizeDimension(cleanupBasis, GetDefaultCacheMaintenanceBasis(operation)));

        CacheMaintenanceCounter.Add(1, tags);
        CacheMaintenanceDuration.Record(duration.TotalMilliseconds, tags);
        RecordCleanupEstimatedBytes(estimatedBytesBefore, "before", tags);
        RecordCleanupEstimatedBytes(estimatedBytesAfter, "after", tags);
        RecordCleanupEstimatedBytes(targetEstimatedBytes, "target", tags);

        if (rowsRemoved > 0)
            CacheRowsRemovedCounter.Add(rowsRemoved, tags);
    }

    internal static void RecordCacheInvalidation(
        DataLinqTelemetryContext context,
        string tableName,
        string source,
        CacheInvalidationScope scope,
        CacheFreshnessState freshnessState,
        int rowsRemoved,
        int tablesCleared,
        int providerKeyCount,
        int changedColumnCount,
        int changedIndexValueCount,
        bool usedConservativeFallback,
        TimeSpan duration)
    {
        var tags = CreateTableTags(context, tableName);
        var approximateWork = CacheInvalidationMetricsSnapshot.GetApproximateWork(
            rowsRemoved,
            tablesCleared,
            providerKeyCount,
            changedColumnCount,
            changedIndexValueCount);

        tags.Add("datalinq.cache.invalidation.source", NormalizeDimension(source, CacheInvalidationSources.External));
        tags.Add("datalinq.cache.invalidation.scope", GetCacheInvalidationScopeName(scope));
        tags.Add("datalinq.cache.invalidation.path", usedConservativeFallback ? "conservative_fallback" : "provider_key_precise");
        tags.Add("datalinq.cache.invalidation.work", GetCacheInvalidationWorkName(scope, tablesCleared, providerKeyCount, approximateWork));
        tags.Add("datalinq.cache.freshness_state", CacheFreshnessStateNames.GetName(freshnessState));

        CacheInvalidationCounter.Add(1, tags);

        if (rowsRemoved > 0)
            CacheInvalidationRowsRemovedCounter.Add(rowsRemoved, tags);

        if (tablesCleared > 0)
            CacheInvalidationTablesClearedCounter.Add(tablesCleared, tags);

        if (approximateWork > 0)
            CacheInvalidationWorkCounter.Add(approximateWork, tags);

        CacheInvalidationDuration.Record(duration.TotalMilliseconds, tags);
        DataLinqMetrics.RecordCacheInvalidation(
            context,
            tableName,
            scope,
            rowsRemoved,
            tablesCleared,
            providerKeyCount,
            changedColumnCount,
            changedIndexValueCount,
            usedConservativeFallback,
            duration);
    }

    internal static void RecordRowCacheAccess(
        DataLinqTelemetryContext context,
        string tableName,
        string result,
        int count)
    {
        if (count <= 0)
            return;

        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.cache.result", result);
        CacheRowAccessCounter.Add(count, tags);
    }

    internal static void RecordRelationAccess(
        DataLinqTelemetryContext context,
        string tableName,
        string relationKind,
        string result)
    {
        var tags = CreateTableTags(context, tableName);
        tags.Add("datalinq.relation.kind", relationKind);
        tags.Add("datalinq.cache.result", result);
        RelationAccessCounter.Add(1, tags);
    }

    private static TagList CreateCommonTags(DataLinqTelemetryContext context)
    {
        var tags = new TagList
        {
            { "db.system", GetDatabaseSystemName(context.DatabaseType) },
            { "datalinq.provider.type", context.ProviderTypeName }
        };

        if (!string.IsNullOrWhiteSpace(context.DatabaseName))
            tags.Add("db.namespace", context.DatabaseName);

        return tags;
    }

    private static TagList CreateTableTags(DataLinqTelemetryContext context, string tableName)
    {
        var tags = CreateCommonTags(context);
        tags.Add("datalinq.table", tableName);
        return tags;
    }

    private static void ApplyCommonTags(Activity activity, DataLinqTelemetryContext context)
    {
        activity.SetTag("db.system", GetDatabaseSystemName(context.DatabaseType));
        activity.SetTag("datalinq.provider.type", context.ProviderTypeName);

        if (!string.IsNullOrWhiteSpace(context.DatabaseName))
            activity.SetTag("db.namespace", context.DatabaseName);
    }

    private static string GetDatabaseSystemName(DatabaseType databaseType)
        => databaseType switch
        {
            DatabaseType.MySQL => "mysql",
            DatabaseType.MariaDB => "mariadb",
            DatabaseType.SQLite => "sqlite",
            DatabaseType.Default => "default",
            _ => "unknown"
        };

    private static string GetTransactionTypeName(TransactionType transactionType)
        => transactionType switch
        {
            TransactionType.ReadAndWrite => "read_write",
            TransactionType.ReadOnly => "read_only",
            TransactionType.WriteOnly => "write_only",
            _ => "unknown"
        };

    private static string GetMutationTypeName(TransactionChangeType mutationType)
        => mutationType switch
        {
            TransactionChangeType.Insert => "insert",
            TransactionChangeType.Update => "update",
            TransactionChangeType.Delete => "delete",
            _ => "unknown"
        };

    private static string GetCacheInvalidationScopeName(CacheInvalidationScope scope)
        => scope switch
        {
            CacheInvalidationScope.Database => "database",
            CacheInvalidationScope.Table => "table",
            CacheInvalidationScope.Row => "row",
            CacheInvalidationScope.Rows => "rows",
            _ => "unknown"
        };

    private static string GetCacheInvalidationWorkName(
        CacheInvalidationScope scope,
        int tablesCleared,
        int providerKeyCount,
        long approximateWork)
    {
        if (scope is CacheInvalidationScope.Database)
            return "database";

        if (tablesCleared > 0 || scope is CacheInvalidationScope.Table)
            return "table";

        if (providerKeyCount <= 1)
            return "single_row";

        if (providerKeyCount <= 32)
            return "rows_small";

        if (approximateWork <= 256)
            return "rows_medium";

        return "rows_many";
    }

    private static string GetDefaultCacheMaintenanceTrigger(string operation)
        => operation switch
        {
            CacheMaintenanceOperations.StateChangePrecise => CacheMaintenanceTriggers.Mutation,
            CacheMaintenanceOperations.StateChangeTable => CacheMaintenanceTriggers.Mutation,
            CacheMaintenanceOperations.TransactionStateChange => CacheMaintenanceTriggers.Transaction,
            CacheMaintenanceOperations.TransactionStateChangeTable => CacheMaintenanceTriggers.Transaction,
            CacheMaintenanceOperations.TransactionRemove => CacheMaintenanceTriggers.Transaction,
            CacheMaintenanceOperations.ManualInvalidate => CacheMaintenanceTriggers.Manual,
            CacheMaintenanceOperations.Clear => CacheMaintenanceTriggers.Manual,
            CacheMaintenanceOperations.RowLimit => CacheMaintenanceTriggers.Manual,
            CacheMaintenanceOperations.SizeLimit => CacheMaintenanceTriggers.Manual,
            CacheMaintenanceOperations.AgeLimit => CacheMaintenanceTriggers.Manual,
            CacheMaintenanceOperations.MemoryPressure => CacheMaintenanceTriggers.MemoryPressure,
            CacheMaintenanceOperations.Limit => CacheMaintenanceTriggers.Manual,
            _ => CacheMaintenanceTriggers.Unknown
        };

    private static string GetDefaultCacheMaintenanceReason(string operation)
        => operation switch
        {
            CacheMaintenanceOperations.StateChangePrecise => CacheMaintenanceReasons.StateChange,
            CacheMaintenanceOperations.StateChangeTable => CacheMaintenanceReasons.StateChange,
            CacheMaintenanceOperations.TransactionStateChange => CacheMaintenanceReasons.StateChange,
            CacheMaintenanceOperations.TransactionStateChangeTable => CacheMaintenanceReasons.StateChange,
            CacheMaintenanceOperations.TransactionRemove => CacheMaintenanceReasons.Transaction,
            CacheMaintenanceOperations.ManualInvalidate => CacheMaintenanceReasons.Manual,
            CacheMaintenanceOperations.Clear => CacheMaintenanceReasons.Clear,
            CacheMaintenanceOperations.RowLimit => CacheMaintenanceReasons.RowLimit,
            CacheMaintenanceOperations.SizeLimit => CacheMaintenanceReasons.SizeLimit,
            CacheMaintenanceOperations.AgeLimit => CacheMaintenanceReasons.AgeLimit,
            CacheMaintenanceOperations.MemoryPressure => CacheMaintenanceReasons.MemoryPressure,
            CacheMaintenanceOperations.Limit => CacheMaintenanceReasons.Limit,
            _ => CacheMaintenanceReasons.Unknown
        };

    private static string GetDefaultCacheMaintenanceBasis(string operation)
        => operation switch
        {
            CacheMaintenanceOperations.StateChangePrecise => CacheMaintenanceBases.StateChange,
            CacheMaintenanceOperations.StateChangeTable => CacheMaintenanceBases.StateChange,
            CacheMaintenanceOperations.TransactionStateChange => CacheMaintenanceBases.StateChange,
            CacheMaintenanceOperations.TransactionStateChangeTable => CacheMaintenanceBases.StateChange,
            CacheMaintenanceOperations.TransactionRemove => CacheMaintenanceBases.Transaction,
            CacheMaintenanceOperations.ManualInvalidate => CacheMaintenanceBases.Manual,
            CacheMaintenanceOperations.Clear => CacheMaintenanceBases.Manual,
            CacheMaintenanceOperations.RowLimit => CacheMaintenanceBases.RowCount,
            CacheMaintenanceOperations.SizeLimit => CacheMaintenanceBases.EstimatedCacheBytes,
            CacheMaintenanceOperations.AgeLimit => CacheMaintenanceBases.CacheAge,
            CacheMaintenanceOperations.MemoryPressure => CacheMaintenanceBases.EstimatedCacheBytes,
            CacheMaintenanceOperations.Limit => CacheMaintenanceBases.Unknown,
            _ => CacheMaintenanceBases.Unknown
        };

    private static void RecordCleanupEstimatedBytes(long? bytes, string phase, TagList tags)
    {
        if (!bytes.HasValue)
            return;

        var phaseTags = tags;
        phaseTags.Add("datalinq.cache.cleanup.estimate", phase);
        CacheCleanupEstimatedBytes.Record(bytes.Value, phaseTags);
    }

    private static string NormalizeDimension(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value)
            ? fallback
            : value.Trim().ToLowerInvariant();

    private static IEnumerable<Measurement<long>> ObserveCacheRows()
        => ObserveCacheGauge(snapshot => snapshot.Rows);

    private static IEnumerable<Measurement<long>> ObserveCacheTransactionRows()
        => ObserveCacheGauge(snapshot => snapshot.TransactionRows);

    private static IEnumerable<Measurement<long>> ObserveCacheBytes()
        => ObserveCacheGauge(snapshot => snapshot.Bytes);

    private static IEnumerable<Measurement<long>> ObserveCacheRowPayloadBytes()
        => ObserveCacheGauge(snapshot => snapshot.RowPayloadBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheEstimatedBytes()
        => ObserveCacheGauge(snapshot => snapshot.EstimatedCacheBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheRowStoreOverheadBytes()
        => ObserveCacheGauge(snapshot => snapshot.RowStoreOverheadBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheTransactionRowPayloadBytes()
        => ObserveCacheGauge(snapshot => snapshot.TransactionRowPayloadBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheTransactionRowStoreOverheadBytes()
        => ObserveCacheGauge(snapshot => snapshot.TransactionRowStoreOverheadBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheIndexPayloadBytes()
        => ObserveCacheGauge(snapshot => snapshot.IndexPayloadBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheIndexOverheadBytes()
        => ObserveCacheGauge(snapshot => snapshot.IndexOverheadBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheRelationObjectBytes()
        => ObserveCacheGauge(snapshot => snapshot.RelationObjectBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheNotificationBytes()
        => ObserveCacheGauge(snapshot => snapshot.NotificationBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheSnapshotBytes()
        => ObserveCacheGauge(snapshot => snapshot.SnapshotBytes);

    private static IEnumerable<Measurement<long>> ObserveCacheIndexEntries()
        => ObserveCacheGauge(snapshot => snapshot.IndexEntries);

    private static IEnumerable<Measurement<long>> ObserveCacheNotificationQueueDepth()
        => ObserveNotificationGauge(snapshot => snapshot.ApproximateCurrentQueueDepth);

    private static IEnumerable<Measurement<long>> ObserveCacheNotificationPeakQueueDepth()
        => ObserveNotificationGauge(snapshot => snapshot.ApproximatePeakQueueDepth);

    private static IEnumerable<Measurement<long>> ObserveCacheGauge(Func<CacheOccupancyMetricsSnapshot, long> selector)
    {
        foreach (var registration in CacheGaugeRegistrations.Values)
        {
            CacheOccupancyMetricsSnapshot snapshot;
            try
            {
                snapshot = registration.GetOccupancySnapshot();
            }
            catch
            {
                continue;
            }

            yield return new Measurement<long>(selector(snapshot), CreateTableTags(registration.Context, registration.TableName));
        }
    }

    private static IEnumerable<Measurement<long>> ObserveNotificationGauge(Func<CacheNotificationMetricsSnapshot, long> selector)
    {
        foreach (var registration in CacheGaugeRegistrations.Values)
        {
            CacheNotificationMetricsSnapshot snapshot;
            try
            {
                snapshot = registration.GetNotificationSnapshot();
            }
            catch
            {
                continue;
            }

            yield return new Measurement<long>(selector(snapshot), CreateTableTags(registration.Context, registration.TableName));
        }
    }

    private static string GetTableRegistrationKey(DataLinqTelemetryContext context, string tableName)
        => $"{context.ProviderInstanceId}:{tableName}";

    private readonly record struct CacheGaugeRegistration(
        DataLinqTelemetryContext Context,
        string TableName,
        Func<CacheOccupancyMetricsSnapshot> GetOccupancySnapshot,
        Func<CacheNotificationMetricsSnapshot> GetNotificationSnapshot);
}
