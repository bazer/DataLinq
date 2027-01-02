using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using DataLinq.Cache;
using DataLinq.Diagnostics;
using DataLinq.Instances;
using DataLinq.Interfaces;
using DataLinq.Linq;
using DataLinq.Linq.Planning;
using DataLinq.Linq.Planning.Expressions;
using DataLinq.Metadata;
using DataLinq.Mutation;
using DataLinq.TestInfrastructure;
using DataLinq.Tests.Models.Employees;

namespace DataLinq.Benchmark;

internal sealed class BenchmarkContext : IDisposable
{
    private const int SeedEmployeeCount = 1000;
    internal const int BatchOperationCount = 1000;
    internal const int V09SqlAdapterOperationCount = 3000;
    internal const int MutationBatchOperationCount = 1000;
    internal const int CrudWorkflowSmallOperationCount = 50;
    internal const int CrudWorkflowOperationCount = 300;

    private readonly EmployeesTestDatabase databaseScope;
    private readonly int[] sampleEmployeeNumbers;
    private readonly Employee[] sampleEmployees;
    private readonly int[] sampleEmployeeWithDepartmentNumbers;
    private readonly Employee[] sampleEmployeesWithDepartments;
    private readonly DataLinqKey[] sampleEmployeePrimaryKeys;
    private readonly RowData[] sampleEmployeeRowData;
    private readonly int[] sampleMutationEmployeeNumbers;
    private readonly int[] sampleCrudWorkflowEmployeeNumbers;
    private readonly string[] sampleEmployeeLastNames;
    private readonly Employee.Employeegender[] sampleEmployeeGenders;
    private readonly int[][] sampleInPredicateEmployeeNumbers;
    private readonly Expression<Func<bool>> v09QueryExpression;
    private readonly QueryPlanInvocation v09QueryInvocation;
    private readonly QueryPlanInvocationValue[] v09QueryBindingValues;
    private readonly QueryExecutionRequest v09QueryExecutionRequest;
    private readonly PreparedQuery<EmployeesDb, int, Employee> preparedPrimaryKeySingle;
    private readonly PreparedQuery<EmployeesDb, string, Employee> preparedNonPrimaryKeyFirst;
    private readonly PreparedQuery<EmployeesDb, PreparedAnyArgument, bool> preparedScalarAny;
    private readonly PreparedQuery<EmployeesDb, int[], int> preparedInCount;
    private readonly InsertEmployeeTemplate[] insertEmployeeTemplates;
    private readonly Dictionary<int, string> originalMutationLastNames;
    private readonly TableDefinition allocationTable;
    private readonly object?[] allocationCanonicalValues;
    private readonly PrecomputedProviderDataReader allocationProviderReader;
    private readonly CanonicalProviderValueRow allocationProviderRow;
    private readonly CanonicalProviderValueRow[] allocationProviderRows;
    private readonly IModelMaterializationServices allocationMaterializationServices;
    private readonly CanonicalKeyPropagationAllocationFixture canonicalKeyAllocations;
    private readonly SourceLoadingAllocationFixture sourceLoadingAllocations;
    private readonly MutableEmployee[] allocationMutationModels;
    private readonly int startupEmployeeNumber;
    private readonly TestConnectionDefinition startupConnection;
    private readonly List<Employee> insertedEmployees = [];
    private RowCache scalarRowCacheProbe = new();
    private Transaction? allocationPreflightTransaction;
    private StateChange? allocationPreflightStateChange;

    public BenchmarkContext(TestProviderDescriptor provider)
    {
        databaseScope = EmployeesTestDatabase.CreateIsolatedBogus(
            provider,
            "benchmark",
            SeedEmployeeCount);

        Database = databaseScope.Database;
        sampleEmployeeNumbers = Database.Query().Employees
            .OrderBy(x => x.emp_no)
            .Select(x => x.emp_no!.Value)
            .Take(BatchOperationCount)
            .ToArray();
        sampleEmployees = Database.Query().Employees
            .OrderBy(x => x.emp_no)
            .Take(BatchOperationCount)
            .ToArray();
        sampleEmployeeLastNames = sampleEmployees
            .Select(x => x.last_name)
            .ToArray();
        sampleEmployeeGenders = sampleEmployees
            .Select(x => x.gender)
            .ToArray();
        sampleEmployeePrimaryKeys = sampleEmployees
            .Select(static x => KeyFactory.CreateKeyFromValue(x.emp_no!.Value))
            .ToArray();
        sampleEmployeeRowData = sampleEmployees
            .Select(static x => (RowData)x.GetRowData())
            .ToArray();
        allocationTable = sampleEmployees[0].Metadata().Table;
        allocationCanonicalValues = allocationTable.Columns
            .Select(column => ModelValueConverter.ToCanonicalProviderValue(
                column,
                sampleEmployeeRowData[0][column],
                "benchmark.allocation"))
            .ToArray();
        allocationProviderRow = CanonicalProviderValueRow.Create(
            allocationTable,
            allocationCanonicalValues);
        allocationProviderRows = sampleEmployeeRowData
            .Select(rowData => CanonicalProviderValueRow.Create(
                allocationTable,
                allocationTable.Columns
                    .Select(column => ModelValueConverter.ToCanonicalProviderValue(
                        column,
                        rowData[column],
                        "benchmark.singular-source"))
                    .ToArray()))
            .ToArray();
        allocationProviderReader = new PrecomputedProviderDataReader(allocationCanonicalValues);
        allocationMaterializationServices =
            ((IDataLinqReadServices)Database.Provider.ReadOnlyAccess).MaterializationServices;
        canonicalKeyAllocations = new CanonicalKeyPropagationAllocationFixture();
        sourceLoadingAllocations = new SourceLoadingAllocationFixture();
        allocationMutationModels = sampleEmployees
            .Select(employee =>
            {
                var mutable = employee.Mutate();
                mutable.last_name = $"{employee.last_name}-allocation";
                return mutable;
            })
            .ToArray();
        sampleInPredicateEmployeeNumbers = Enumerable.Range(0, BatchOperationCount)
            .Select(index => new[]
            {
                sampleEmployeeNumbers[index],
                sampleEmployeeNumbers[(index + 1) % BatchOperationCount],
                sampleEmployeeNumbers[(index + 2) % BatchOperationCount]
            })
            .ToArray();

        var v09LastName = sampleEmployees[0].last_name;
        var v09EmployeeNumbers = sampleEmployeeNumbers.Take(3).ToArray();
        v09QueryExpression = () => Database.Query().Employees.Any(employee =>
            employee.last_name == v09LastName &&
            v09EmployeeNumbers.Contains(employee.emp_no!.Value));
        v09QueryInvocation = ExpressionQueryPlanParser.Convert(Database, v09QueryExpression);
        v09QueryBindingValues = v09QueryInvocation.Values.Items.ToArray();
        v09QueryExecutionRequest = new QueryExecutionRequest(
            v09QueryInvocation,
            new QueryExecutionContext(Database.Provider.ReadOnlyAccess, CancellationToken.None));
        preparedPrimaryKeySingle = Database.PrepareQuery(
            sampleEmployeeNumbers[0],
            employeeNumber => Database.Query().Employees.Single(employee => employee.emp_no == employeeNumber));
        preparedNonPrimaryKeyFirst = Database.PrepareQuery(
            sampleEmployeeLastNames[0],
            lastName => Database.Query().Employees
                .Where(employee => employee.last_name == lastName)
                .OrderBy(employee => employee.emp_no)
                .First());
        preparedScalarAny = Database.PrepareQuery(
            new PreparedAnyArgument(sampleEmployeeNumbers[0], sampleEmployeeGenders[0]),
            argument => Database.Query().Employees.Any(employee =>
                employee.emp_no == argument.EmployeeNumber &&
                employee.gender == argument.Gender));
        preparedInCount = Database.PrepareQuery(
            sampleInPredicateEmployeeNumbers[0],
            employeeNumbers => Database.Query().Employees.Count(employee =>
                employeeNumbers.Contains(employee.emp_no!.Value)));

        ValidateV09QueryScenario();
        sampleEmployeeWithDepartmentNumbers = Database.Query().DepartmentEmployees
            .OrderBy(x => x.emp_no)
            .Select(x => x.emp_no)
            .ToList()
            .Distinct()
            .Take(BatchOperationCount)
            .ToArray();
        sampleMutationEmployeeNumbers = Database.Query().Employees
            .OrderBy(x => x.emp_no)
            .Select(x => x.emp_no!.Value)
            .Take(MutationBatchOperationCount)
            .ToArray();
        sampleCrudWorkflowEmployeeNumbers = sampleMutationEmployeeNumbers
            .Take(CrudWorkflowOperationCount)
            .ToArray();
        insertEmployeeTemplates = Enumerable.Range(0, MutationBatchOperationCount)
            .Select(CreateInsertTemplate)
            .ToArray();
        originalMutationLastNames = Database.Query().Employees
            .OrderBy(x => x.emp_no)
            .Take(MutationBatchOperationCount)
            .ToDictionary(x => x.emp_no!.Value, x => x.last_name);

        if (sampleEmployeeNumbers.Length != BatchOperationCount)
            throw new InvalidOperationException(
                $"The deterministic employees benchmark dataset only yielded {sampleEmployeeNumbers.Length} primary-key samples. Expected at least {BatchOperationCount}.");

        if (sampleEmployeeLastNames.Length != BatchOperationCount || sampleEmployeeGenders.Length != BatchOperationCount)
            throw new InvalidOperationException(
                $"The deterministic employees benchmark dataset only yielded {sampleEmployees.Length} query hot-path samples. Expected at least {BatchOperationCount}.");

        if (sampleEmployeePrimaryKeys.Length != BatchOperationCount || sampleEmployeeRowData.Length != BatchOperationCount)
            throw new InvalidOperationException(
                $"The deterministic employees benchmark dataset only yielded {sampleEmployees.Length} row-cache samples. Expected at least {BatchOperationCount}.");

        if (sampleEmployeeWithDepartmentNumbers.Length != BatchOperationCount)
            throw new InvalidOperationException(
                $"The deterministic employees benchmark dataset only yielded {sampleEmployeeWithDepartmentNumbers.Length} relation-traversal samples. Expected at least {BatchOperationCount}.");

        sampleEmployeesWithDepartments = sampleEmployeeWithDepartmentNumbers
            .Select(employeeNumber => Database.Query().Employees.Single(x => x.emp_no == employeeNumber))
            .ToArray();

        if (sampleMutationEmployeeNumbers.Length != MutationBatchOperationCount)
            throw new InvalidOperationException(
                $"The deterministic employees benchmark dataset only yielded {sampleMutationEmployeeNumbers.Length} mutation samples. Expected at least {MutationBatchOperationCount}.");

        if (sampleCrudWorkflowEmployeeNumbers.Length != CrudWorkflowOperationCount)
            throw new InvalidOperationException(
                $"The deterministic employees benchmark dataset only yielded {sampleCrudWorkflowEmployeeNumbers.Length} CRUD workflow samples. Expected at least {CrudWorkflowOperationCount}.");

        using var startupScope = EmployeesTestDatabase.OpenSharedSeeded(
            provider,
            "benchmark-startup",
            EmployeesFixtureProfile.FullSeeded);

        startupConnection = startupScope.Connection;
        startupEmployeeNumber = startupScope.Database.Query().Employees
            .OrderBy(x => x.emp_no)
            .Select(x => x.emp_no!.Value)
            .First();
    }

    public Database<EmployeesDb> Database { get; }

    public void ResetState(bool clearCache)
    {
        if (clearCache)
            Database.Provider.State.ClearCache();

        DataLinqMetrics.Reset();
    }

    public int LoadEmployeesByPrimaryKeyBatch()
    {
        var checksum = 0;

        foreach (var employeeNumber in sampleEmployeeNumbers)
        {
            var employee = Database.Query().Employees.Single(x => x.emp_no == employeeNumber);
            checksum += employee.emp_no!.Value;
        }

        return checksum;
    }

    public int LoadEmployeesByGeneratedStaticGetBatch()
    {
        var checksum = 0;

        foreach (var employeeNumber in sampleEmployeeNumbers)
        {
            var employee = Employee.Get(employeeNumber, Database)
                ?? throw new InvalidOperationException($"Generated static Get returned no employee for primary key {employeeNumber}.");
            checksum += employee.emp_no!.Value;
        }

        return checksum;
    }

    public int LoadEmployeesByPrimaryKeyBatchWithCacheEstimate()
    {
        var checksum = LoadEmployeesByPrimaryKeyBatch();
        return AddEstimatedCacheBytesChecksum(checksum);
    }

    public int LoadEmployeesByNonPrimaryKeyEqualityBatch()
    {
        var checksum = 0;

        foreach (var lastName in sampleEmployeeLastNames)
        {
            var employee = Database.Query().Employees
                .Where(x => x.last_name == lastName)
                .OrderBy(x => x.emp_no)
                .First();
            checksum += employee.emp_no!.Value;
        }

        return checksum;
    }

    public int LoadEmployeesByInPredicateBatch()
    {
        var checksum = 0;

        foreach (var employeeNumbers in sampleInPredicateEmployeeNumbers)
        {
            var employees = Database.Query().Employees
                .Where(x => employeeNumbers.Contains(x.emp_no!.Value))
                .OrderBy(x => x.emp_no)
                .ToList();

            foreach (var employee in employees)
                checksum += employee.emp_no!.Value;
        }

        return checksum;
    }

    public int ExecuteScalarAnyBatch()
    {
        var checksum = 0;

        for (var i = 0; i < BatchOperationCount; i++)
        {
            var employeeNumber = sampleEmployeeNumbers[i];
            var gender = sampleEmployeeGenders[i];
            if (Database.Query().Employees.Any(x => x.emp_no == employeeNumber && x.gender == gender))
                checksum++;
        }

        return checksum;
    }

    public int PreparePrimaryKeySingleBatch()
    {
        object? lastPrepared = null;
        for (var i = 0; i < BatchOperationCount; i++)
        {
            lastPrepared = Database.PrepareQuery(
                sampleEmployeeNumbers[i],
                employeeNumber => Database.Query().Employees.Single(employee => employee.emp_no == employeeNumber));
        }

        GC.KeepAlive(lastPrepared);
        return BatchOperationCount;
    }

    public int ExecutePreparedPrimaryKeySingleBatch()
    {
        var checksum = 0;
        foreach (var employeeNumber in sampleEmployeeNumbers)
            checksum += preparedPrimaryKeySingle.Execute(Database, employeeNumber).emp_no!.Value;

        return checksum;
    }

    public int ExecutePreparedNonPrimaryKeyEqualityBatch()
    {
        var checksum = 0;
        foreach (var lastName in sampleEmployeeLastNames)
            checksum += preparedNonPrimaryKeyFirst.Execute(Database, lastName).emp_no!.Value;

        return checksum;
    }

    public int ExecutePreparedScalarAnyBatch()
    {
        var checksum = 0;
        for (var i = 0; i < BatchOperationCount; i++)
        {
            if (preparedScalarAny.Execute(
                    Database,
                    new PreparedAnyArgument(sampleEmployeeNumbers[i], sampleEmployeeGenders[i])))
            {
                checksum++;
            }
        }

        return checksum;
    }

    public int ExecutePreparedInCountBatch()
    {
        var checksum = 0;
        foreach (var employeeNumbers in sampleInPredicateEmployeeNumbers)
            checksum += preparedInCount.Execute(Database, employeeNumbers);

        return checksum;
    }

    public int ExecuteOrdinaryInCountBatch()
    {
        var checksum = 0;
        foreach (var employeeNumbers in sampleInPredicateEmployeeNumbers)
        {
            checksum += Database.Query().Employees.Count(employee =>
                employeeNumbers.Contains(employee.emp_no!.Value));
        }

        return checksum;
    }

    public int ParseExpressionTemplateAndInitialBindBatch()
    {
        var checksum = 0;

        for (var i = 0; i < BatchOperationCount; i++)
        {
            var invocation = ExpressionQueryPlanParser.Convert(Database, v09QueryExpression);
            checksum += invocation.Template.Operations.Count + invocation.Values.Count;
        }

        return checksum;
    }

    public int ParseExpressionStructuralTemplateBatch()
    {
        var checksum = 0;

        for (var i = 0; i < BatchOperationCount; i++)
        {
            var parsed = ExpressionQueryPlanParser.ParseUnbound(
                Database.Provider.Metadata,
                v09QueryExpression.Body,
                typeof(bool));
            checksum += parsed.Template.Operations.Count + parsed.InvocationValues.Count;
        }

        return checksum;
    }

    public int FreezeAndValidateTemplateBatch()
    {
        var source = v09QueryInvocation.Template;
        var checksum = 0;

        for (var i = 0; i < BatchOperationCount; i++)
        {
            var template = new QueryPlanTemplate(
                source.Sources,
                source.Operations,
                source.Projection,
                source.Result,
                source.BindingDeclarations,
                source.Specialization);
            checksum += template.Operations.Count + template.BindingDeclarations.Count;
        }

        return checksum;
    }

    public int BindScalarAndLocalSequenceBatch()
    {
        var checksum = 0;

        for (var i = 0; i < BatchOperationCount; i++)
        {
            var invocation = QueryPlanInvocation.Bind(
                v09QueryInvocation.Template,
                v09QueryBindingValues);
            checksum += invocation.Values.Count;
        }

        return checksum;
    }

    public int PrepareSqlRequestAndCapabilitiesBatch()
    {
        var checksum = 0;

        for (var i = 0; i < BatchOperationCount; i++)
        {
            var request = ValidatedQueryExecutionRequest.Prepare(v09QueryExecutionRequest);
            // Requirements is diagnostic-only and intentionally lazy. Keep this receipt scoped to
            // runtime preparation rather than explicit requirement introspection.
            checksum +=
                request.Invocation.Template.StructuralRequirementFeatures.Length +
                request.Invocation.Values.Count;
        }

        return checksum;
    }

    public int ExecutePreparsedSqlAdapterScalarAnyBatch()
    {
        var checksum = 0;

        for (var i = 0; i < V09SqlAdapterOperationCount; i++)
        {
            if (ExpressionQueryPlanExecutor.Execute<bool>(
                    Database.Provider.ReadOnlyAccess,
                    v09QueryInvocation))
            {
                checksum++;
            }
        }

        return checksum;
    }

    public void WarmV09SqlAdapter()
    {
        if (!ExpressionQueryPlanExecutor.Execute<bool>(
                Database.Provider.ReadOnlyAccess,
                v09QueryInvocation))
        {
            throw new InvalidOperationException("The v0.9 SQL adapter benchmark query did not match its deterministic employee row.");
        }

        DataLinqMetrics.Reset();
    }

    public int TraverseDepartmentNamesBatch()
    {
        var checksum = 0;

        foreach (var employeeNumber in sampleEmployeeWithDepartmentNumbers)
        {
            var employee = Database.Query().Employees.Single(x => x.emp_no == employeeNumber);
            checksum += employee.dept_emp.First().departments.Name.Length;
        }

        return checksum;
    }

    public int TraverseWarmDepartmentNamesBatch()
    {
        var checksum = 0;

        foreach (var employee in sampleEmployeesWithDepartments)
            checksum += employee.dept_emp.First().departments.Name.Length;

        return checksum;
    }

    public int TraverseWarmDepartmentNamesBatchWithCacheEstimate()
    {
        var checksum = TraverseWarmDepartmentNamesBatch();
        return AddEstimatedCacheBytesChecksum(checksum);
    }

    public int PreloadLargeRelationIndex()
    {
        var checksum = 0;
        var departments = Database.Query().Departments
            .OrderBy(x => x.DeptNo)
            .ToArray();

        foreach (var department in departments)
        {
            var employees = department.DepartmentEmployees.ToArray();
            checksum += employees.Length;
            if (employees.Length > 0)
                checksum += employees[0].emp_no;
        }

        return AddEstimatedCacheBytesChecksum(checksum);
    }

    public int CreateCompositeDynamicKeys()
    {
        var checksum = 0;

        for (var i = 0; i < sampleEmployeeNumbers.Length; i++)
        {
            var key = DataLinqKey.FromValues(
            [
                sampleEmployeeNumbers[i],
                sampleEmployeeLastNames[i],
                sampleEmployeeGenders[i]
            ]);

            checksum += key.GetHashCode();
        }

        return checksum;
    }

    public int DecodeCanonicalProviderRows()
    {
        var checksum = 0;

        for (var index = 0; index < BatchOperationCount; index++)
        {
            var row = ProviderRowDecoder.DecodeFullRow(
                allocationProviderReader,
                allocationTable,
                "benchmark.allocation");
            checksum = unchecked(checksum + row.EstimatedPayloadSize);
        }

        return checksum;
    }

    public int MaterializeProviderRows()
    {
        var checksum = 0;

        for (var index = 0; index < BatchOperationCount; index++)
        {
            var row = ProviderRowMaterializer.Materialize(
                allocationProviderRow,
                "benchmark.allocation");
            checksum = unchecked(checksum + row.Size);
        }

        return checksum;
    }

    public int DecodeAndMaterializeProviderRows()
    {
        var checksum = 0;

        for (var index = 0; index < BatchOperationCount; index++)
        {
            var providerRow = ProviderRowDecoder.DecodeFullRow(
                allocationProviderReader,
                allocationTable,
                "benchmark.allocation");
            var modelRow = ProviderRowMaterializer.Materialize(
                providerRow,
                "benchmark.allocation");
            checksum = unchecked(
                checksum + providerRow.EstimatedPayloadSize + modelRow.Size);
        }

        return checksum;
    }

    public int ValidateSingularSourceArguments()
    {
        var checksum = 0;
        for (var index = 0; index < sampleEmployeePrimaryKeys.Length; index++)
        {
            var key = sampleEmployeePrimaryKeys[index];
            SourceRowLoadingValidation.ValidatePrimaryKeyTable(allocationTable);
            SourceRowLoadingValidation.ValidateCanonicalKey(
                allocationTable,
                key,
                keyIndex: 0,
                nameof(key));
            checksum = unchecked(checksum + key.ValueCount);
        }

        return checksum;
    }

    public int PrepareSingularSourceSqlQueries()
    {
        var checksum = 0;
        var column = allocationTable.PrimaryKeyColumns[0];
        var dataSource = Database.Provider.ReadOnlyAccess;
        var writer = dataSource.Provider.GetWriter();

        for (var index = 0; index < sampleEmployeePrimaryKeys.Length; index++)
        {
            var query = new ScalarColumnRowsQuery(
                allocationTable,
                dataSource,
                column,
                writer.ConvertColumnValue(
                    column,
                    sampleEmployeePrimaryKeys[index].GetValue(0)));
            checksum = unchecked(checksum + query.ToSql().Text.Length);
        }

        return checksum;
    }

    public int ValidateSingularSourceResults()
    {
        var checksum = 0;
        for (var index = 0; index < allocationProviderRows.Length; index++)
        {
            var key = sampleEmployeePrimaryKeys[index];
            var row = allocationProviderRows[index];
            SourceRowLoadingValidation.ValidateSingleResult(
                allocationTable,
                in key,
                row,
                "Benchmark singular source");
            checksum = unchecked(checksum + row.EstimatedPayloadSize);
        }

        return checksum;
    }

    public void ResetKnownMissMaterialization() =>
        ResetState(clearCache: true);

    public int MaterializeAndPublishKnownMissRows()
    {
        var checksum = 0;
        for (var index = 0; index < allocationProviderRows.Length; index++)
        {
            var instance = allocationMaterializationServices
                .MaterializeAfterKnownCacheMiss(
                    new LoadedCanonicalRow(
                        allocationProviderRows[index],
                        sampleEmployeePrimaryKeys[index]));
            checksum = unchecked(checksum + ((RowData)instance.GetRowData()).Size);
        }

        return checksum;
    }

    public int ReconstructCompositeCanonicalKeys() =>
        canonicalKeyAllocations.ReconstructCompositeKeys();

    public int PropagateScalarCanonicalKeys() =>
        canonicalKeyAllocations.PropagateScalarKeys();

    public int PropagateCompositeCanonicalKeys() =>
        canonicalKeyAllocations.PropagateCompositeKeys();

    public int PropagateTypedIdCanonicalKeys() =>
        canonicalKeyAllocations.PropagateTypedIdKeys();

    public int PropagateConverterBackedCanonicalKeys() =>
        canonicalKeyAllocations.PropagateConverterBackedKeys();

    public int PropagateBinaryCanonicalKeys() =>
        canonicalKeyAllocations.PropagateBinaryKeys();

    public int CreateSourceBatchSlices() =>
        sourceLoadingAllocations.CreateBatchSlices();

    public int ConstructSourceRequests() =>
        sourceLoadingAllocations.ConstructBorrowedRequests();

    public int ConstructSourceLoaderResultStorage() =>
        sourceLoadingAllocations.ConstructLoaderResultStorage();

    public int ValidateSourceResults() =>
        sourceLoadingAllocations.ValidateLoaderResults();

    public int PublishSourceCacheResults() =>
        sourceLoadingAllocations.PublishCacheResults();

    public int CaptureMutationStateChanges()
    {
        var checksum = 0;

        foreach (var mutable in allocationMutationModels)
        {
            var change = new StateChange(mutable, allocationTable, TransactionChangeType.Update);
            checksum = unchecked(checksum + change.PrimaryKeys.GetHashCode());
        }

        return checksum;
    }

    public void PrepareMutationExecutionPreflight()
    {
        CleanupMutationExecutionPreflight();
        allocationPreflightTransaction = new Transaction(Database.Provider, TransactionType.ReadAndWrite);
        allocationPreflightStateChange = new StateChange(
            allocationMutationModels[0],
            allocationTable,
            TransactionChangeType.Update);
    }

    public int ValidateMutationExecutionPreflight()
    {
        var transaction = allocationPreflightTransaction
            ?? throw new InvalidOperationException("Mutation preflight benchmark transaction was not prepared.");
        var change = allocationPreflightStateChange
            ?? throw new InvalidOperationException("Mutation preflight benchmark state change was not prepared.");
        var checksum = 0;

        for (var index = 0; index < BatchOperationCount; index++)
        {
            MutationPreflight.EnsureExecution(transaction, change);
            checksum = unchecked(checksum + change.PrimaryKeys.GetHashCode());
        }

        return checksum;
    }

    public int PrepareMutationCommands()
    {
        var transaction = allocationPreflightTransaction
            ?? throw new InvalidOperationException("Mutation command benchmark transaction was not prepared.");
        var change = allocationPreflightStateChange
            ?? throw new InvalidOperationException("Mutation command benchmark state change was not prepared.");
        var checksum = 0;

        for (var index = 0; index < BatchOperationCount; index++)
        {
            using var command = change.PrepareExecutionCommand(transaction);
            checksum = unchecked(checksum + command.Parameters.Count);
        }

        return checksum;
    }

    public void PrepareMutationFinalDriftValidation()
    {
        PrepareMutationExecutionPreflight();
        allocationPreflightStateChange!.CaptureFinalizedMutation();
    }

    public int ValidateFinalMutationDrift()
    {
        var change = allocationPreflightStateChange
            ?? throw new InvalidOperationException("Mutation final-validation state change was not prepared.");
        var checksum = 0;

        for (var index = 0; index < BatchOperationCount; index++)
            checksum = unchecked(checksum + (change.HasSameFinalizedMutation() ? 1 : 0));

        return checksum;
    }

    public void CleanupMutationExecutionPreflight()
    {
        allocationPreflightTransaction?.Dispose();
        allocationPreflightTransaction = null;
        allocationPreflightStateChange = null;
    }

    public void ClearWarmRelationTraversalCache()
    {
        foreach (var employee in sampleEmployeesWithDepartments)
            employee.dept_emp.Clear();
    }

    public void ResetScalarRowCacheProbe()
    {
        scalarRowCacheProbe = new RowCache();
    }

    public int AddGetRemoveScalarRowCacheEntries()
    {
        var checksum = 0;

        for (var i = 0; i < sampleEmployeePrimaryKeys.Length; i++)
        {
            var key = sampleEmployeePrimaryKeys[i];
            var rowData = sampleEmployeeRowData[i];
            var employee = sampleEmployees[i];

            if (!scalarRowCacheProbe.TryAddRow(key, rowData, employee))
                throw new InvalidOperationException($"Scalar row-cache add failed for sample index {i}.");

            if (!scalarRowCacheProbe.TryGetValue(key, out var cached))
                throw new InvalidOperationException($"Scalar row-cache get failed for sample index {i}.");

            checksum += ((Employee)cached!).emp_no!.Value;

            if (!scalarRowCacheProbe.TryRemoveRow(key, out var rowsRemoved) || rowsRemoved != 1)
                throw new InvalidOperationException($"Scalar row-cache remove failed for sample index {i}.");
        }

        return checksum;
    }

    public void WarmEmployeeInvalidationCache()
    {
        ResetState(clearCache: true);
        _ = LoadEmployeesByPrimaryKeyBatch();
        DataLinqMetrics.Reset();
    }

    public void WarmDatabaseInvalidationCache()
    {
        ResetState(clearCache: true);
        _ = LoadEmployeesByPrimaryKeyBatch();
        _ = Database.Query().Departments.OrderBy(x => x.DeptNo).ToList();
        DataLinqMetrics.Reset();
    }

    public int InvalidateOneEmployeeRows()
    {
        var checksum = 0;

        foreach (var employeeNumber in sampleEmployeeNumbers)
        {
            var result = Database.Cache.Invalidate(CacheInvalidationEvent.Row(
                "employees",
                DataLinqKeyComponents.FromValue(employeeNumber),
                changedColumns: [nameof(Employee.first_name)],
                source: CacheInvalidationSources.Manual));

            checksum += result.RowsRemoved;
        }

        return checksum;
    }

    public int InvalidateManyEmployeeRows()
    {
        var keys = sampleEmployeeNumbers
            .Select(static employeeNumber => DataLinqKeyComponents.FromValue(employeeNumber))
            .ToArray();
        var result = Database.Cache.Invalidate(CacheInvalidationEvent.Rows(
            "employees",
            keys,
            changedColumns: [nameof(Employee.first_name)],
            source: CacheInvalidationSources.Manual));

        return result.RowsRemoved;
    }

    public int InvalidateEmployeeTable()
    {
        var result = Database.Cache.Invalidate(CacheInvalidationEvent.Table(
            "employees",
            source: CacheInvalidationSources.Manual));

        return result.RowsRemoved + result.TablesCleared;
    }

    public int InvalidateDatabase()
    {
        var result = Database.Cache.Invalidate(CacheInvalidationEvent.Database(
            source: CacheInvalidationSources.Manual));

        return result.RowsRemoved + result.TablesCleared;
    }

    public int LoadEmployeeByPrimaryKeyOnFreshScope()
    {
        using var startupDatabase = OpenStartupDatabase();

        return LoadStartupEmployee(startupDatabase);
    }

    private int LoadStartupEmployee(Database<EmployeesDb> startupDatabase)
    {
        var employee = startupDatabase.Query().Employees.Single(x => x.emp_no == startupEmployeeNumber);
        return employee.emp_no!.Value;
    }

    public int InitializeProviderAndMetadataOnFreshScope()
    {
        DatabaseDefinition.TryRemoveLoadedDatabase(typeof(EmployeesDb), out _);

        using var startupDatabase = OpenStartupDatabase();

        return startupDatabase.Provider.Metadata.TableModels.Length;
    }

    private Database<EmployeesDb> OpenStartupDatabase()
    {
        var creator = PluginHook.DatabaseProviders.Single(x => x.Key == startupConnection.DatabaseType).Value;
        return creator.GetDatabaseProvider<EmployeesDb>(
            startupConnection.ConnectionString,
            startupConnection.DataSourceName);
    }

    public int InsertEmployeesBatch()
    {
        insertedEmployees.Clear();

        using var transaction = Database.Transaction();
        var checksum = 0;

        for (var i = 0; i < MutationBatchOperationCount; i++)
        {
            var template = insertEmployeeTemplates[i];
            var employee = transaction.Insert(new MutableEmployee
            {
                birth_date = template.BirthDate,
                first_name = template.FirstName,
                last_name = template.LastName,
                gender = template.Gender,
                hire_date = template.HireDate
            });
            insertedEmployees.Add(employee);
            checksum += employee.emp_no!.Value;
        }

        transaction.Commit();
        return checksum;
    }

    public int RunCrudWorkflowSmall()
        => RunCrudWorkflow(CrudWorkflowSmallOperationCount);

    public int RunCrudWorkflowBatch()
        => RunCrudWorkflow(CrudWorkflowOperationCount);

    private int RunCrudWorkflow(int operationCount)
    {
        var checksum = 0;

        for (var i = 0; i < operationCount; i++)
        {
            var employeeNumber = sampleCrudWorkflowEmployeeNumbers[i];
            var template = insertEmployeeTemplates[i];

            using var transaction = Database.Transaction();

            var employee = transaction.Query().Employees.Single(x => x.emp_no == employeeNumber);
            checksum += employee.emp_no!.Value;
            checksum += employee.dept_emp.First().departments.Name.Length;

            var updated = transaction.Update(employee, mutable => mutable.last_name = $"Workflow-{employeeNumber}");
            checksum += updated.last_name.Length;

            var inserted = transaction.Insert(new MutableEmployee
            {
                birth_date = template.BirthDate,
                first_name = $"{template.FirstName}-Flow",
                last_name = $"{template.LastName}-Flow",
                gender = template.Gender,
                hire_date = template.HireDate
            });
            checksum += inserted.emp_no!.Value;

            var insertedReloaded = transaction.Query().Employees.Single(x => x.emp_no == inserted.emp_no);
            checksum += insertedReloaded.first_name.Length;

            transaction.Delete(insertedReloaded);
            transaction.Commit();
        }

        return checksum;
    }

    public void CleanupInsertedEmployees()
    {
        if (insertedEmployees.Count == 0)
            return;

        using var transaction = Database.Transaction();
        foreach (var employee in insertedEmployees)
            transaction.Delete(employee);

        transaction.Commit();
        insertedEmployees.Clear();
    }

    public int UpdateEmployeesBatch()
    {
        using var transaction = Database.Transaction();
        var checksum = 0;

        foreach (var employeeNumber in sampleMutationEmployeeNumbers)
        {
            var employee = transaction.Query().Employees.Single(x => x.emp_no == employeeNumber);
            var updated = transaction.Update(employee, mutable => mutable.last_name = $"Bench-{employeeNumber}");
            checksum += updated.last_name.Length;
        }

        transaction.Commit();
        return checksum;
    }

    public void CleanupUpdatedEmployees()
    {
        CleanupUpdatedEmployees(sampleMutationEmployeeNumbers);
    }

    public void CleanupCrudWorkflowEmployees()
    {
        CleanupUpdatedEmployees(sampleCrudWorkflowEmployeeNumbers);
    }

    public BenchmarkTelemetryDeltaArtifact CaptureTelemetryDelta(BenchmarkScenario scenario, string providerName)
    {
        var method = GetScenarioDisplayName(scenario);
        if (scenario is not BenchmarkScenario.StartupPrimaryKeyFetch)
        {
            ResetState(clearCache: true);

            switch (scenario)
            {
                case BenchmarkScenario.WarmPrimaryKeyFetch:
                    _ = LoadEmployeesByPrimaryKeyBatch();
                    DataLinqMetrics.Reset();
                    break;
                case BenchmarkScenario.PreparedPrimaryKeySingle:
                    _ = ExecutePreparedPrimaryKeySingleBatch();
                    DataLinqMetrics.Reset();
                    break;
                case BenchmarkScenario.WarmGeneratedStaticGet:
                    _ = LoadEmployeesByGeneratedStaticGetBatch();
                    DataLinqMetrics.Reset();
                    break;
                case BenchmarkScenario.WarmRelationTraversal:
                    ClearWarmRelationTraversalCache();
                    _ = TraverseWarmDepartmentNamesBatch();
                    DataLinqMetrics.Reset();
                    break;
                case BenchmarkScenario.WarmPrimaryKeyFetchWithCacheEstimate:
                    _ = LoadEmployeesByPrimaryKeyBatch();
                    DataLinqMetrics.Reset();
                    break;
                case BenchmarkScenario.WarmRelationTraversalWithCacheEstimate:
                    ClearWarmRelationTraversalCache();
                    _ = TraverseWarmDepartmentNamesBatch();
                    DataLinqMetrics.Reset();
                    break;
                case BenchmarkScenario.InvalidateOneEmployeeRow:
                case BenchmarkScenario.InvalidateManyEmployeeRows:
                case BenchmarkScenario.InvalidateEmployeeTable:
                    WarmEmployeeInvalidationCache();
                    break;
                case BenchmarkScenario.InvalidateDatabase:
                    WarmDatabaseInvalidationCache();
                    break;
                case BenchmarkScenario.CrudWorkflowSmall:
                case BenchmarkScenario.CrudWorkflowBatch:
                    CleanupCrudWorkflowEmployees();
                    break;
                case BenchmarkScenario.InsertEmployeesBatch:
                    CleanupInsertedEmployees();
                    break;
                case BenchmarkScenario.UpdateEmployeesBatch:
                    CleanupUpdatedEmployees();
                    break;
                case BenchmarkScenario.SqlAdapterScalarAny:
                    WarmV09SqlAdapter();
                    break;
                case BenchmarkScenario.MutationExecutionPreflight:
                case BenchmarkScenario.MutationCommandPreparation:
                    PrepareMutationExecutionPreflight();
                    break;
                case BenchmarkScenario.MutationFinalDriftValidation:
                    PrepareMutationFinalDriftValidation();
                    break;
            }
        }
        else
        {
            DataLinqMetrics.Reset();
        }

        var before = SnapshotMetrics();

        if (scenario is BenchmarkScenario.ProviderInitialization or BenchmarkScenario.StartupPrimaryKeyFetch)
        {
            // Disposed providers leave the live totals. Sample before the fresh scope ends.
            if (scenario == BenchmarkScenario.ProviderInitialization)
                DatabaseDefinition.TryRemoveLoadedDatabase(typeof(EmployeesDb), out _);

            using var startupDatabase = OpenStartupDatabase();
            _ = scenario == BenchmarkScenario.StartupPrimaryKeyFetch
                ? LoadStartupEmployee(startupDatabase)
                : startupDatabase.Provider.Metadata.TableModels.Length;
            return CreateDeltaArtifact(method, providerName, GetOperationsPerInvoke(scenario), before, SnapshotMetrics());
        }

        _ = scenario switch
        {
            BenchmarkScenario.CrudWorkflowSmall => RunCrudWorkflowSmall(),
            BenchmarkScenario.CrudWorkflowBatch => RunCrudWorkflowBatch(),
            BenchmarkScenario.InsertEmployeesBatch => InsertEmployeesBatch(),
            BenchmarkScenario.UpdateEmployeesBatch => UpdateEmployeesBatch(),
            BenchmarkScenario.ColdPrimaryKeyFetch or BenchmarkScenario.WarmPrimaryKeyFetch => LoadEmployeesByPrimaryKeyBatch(),
            BenchmarkScenario.WarmGeneratedStaticGet => LoadEmployeesByGeneratedStaticGetBatch(),
            BenchmarkScenario.ColdRelationTraversal => TraverseDepartmentNamesBatch(),
            BenchmarkScenario.WarmRelationTraversal => TraverseWarmDepartmentNamesBatch(),
            BenchmarkScenario.ScalarRowCacheAddGetRemove => AddGetRemoveScalarRowCacheEntries(),
            BenchmarkScenario.InvalidateOneEmployeeRow => InvalidateOneEmployeeRows(),
            BenchmarkScenario.InvalidateManyEmployeeRows => InvalidateManyEmployeeRows(),
            BenchmarkScenario.InvalidateEmployeeTable => InvalidateEmployeeTable(),
            BenchmarkScenario.InvalidateDatabase => InvalidateDatabase(),
            BenchmarkScenario.RepeatedNonPrimaryKeyEqualityFetch => LoadEmployeesByNonPrimaryKeyEqualityBatch(),
            BenchmarkScenario.RepeatedInPredicateFetch => LoadEmployeesByInPredicateBatch(),
            BenchmarkScenario.RepeatedScalarAny => ExecuteScalarAnyBatch(),
            BenchmarkScenario.PreparePrimaryKeySingle => PreparePrimaryKeySingleBatch(),
            BenchmarkScenario.PreparedPrimaryKeySingle => ExecutePreparedPrimaryKeySingleBatch(),
            BenchmarkScenario.PreparedNonPrimaryKeyEquality => ExecutePreparedNonPrimaryKeyEqualityBatch(),
            BenchmarkScenario.PreparedScalarAny => ExecutePreparedScalarAnyBatch(),
            BenchmarkScenario.OrdinaryInCount => ExecuteOrdinaryInCountBatch(),
            BenchmarkScenario.PreparedInCount => ExecutePreparedInCountBatch(),
            BenchmarkScenario.ExpressionParseStructuralTemplate => ParseExpressionStructuralTemplateBatch(),
            BenchmarkScenario.ExpressionParseTemplateInitialBind => ParseExpressionTemplateAndInitialBindBatch(),
            BenchmarkScenario.TemplateFreezeValidation => FreezeAndValidateTemplateBatch(),
            BenchmarkScenario.InvocationBindScalarLocalSequence => BindScalarAndLocalSequenceBatch(),
            BenchmarkScenario.SqlRequestCapabilityPreparation => PrepareSqlRequestAndCapabilitiesBatch(),
            BenchmarkScenario.SqlAdapterScalarAny => ExecutePreparsedSqlAdapterScalarAnyBatch(),
            BenchmarkScenario.CanonicalProviderRowDecoding => DecodeCanonicalProviderRows(),
            BenchmarkScenario.ProviderRowModelMaterialization => MaterializeProviderRows(),
            BenchmarkScenario.ProviderRowDecodeMaterialization => DecodeAndMaterializeProviderRows(),
            BenchmarkScenario.SingularSourceArgumentValidation => ValidateSingularSourceArguments(),
            BenchmarkScenario.SingularSourceSqlPreparation => PrepareSingularSourceSqlQueries(),
            BenchmarkScenario.SingularSourceResultValidation => ValidateSingularSourceResults(),
            BenchmarkScenario.KnownMissMaterializationPublication => MaterializeAndPublishKnownMissRows(),
            BenchmarkScenario.CompositeKeyReconstructionBaseline => ReconstructCompositeCanonicalKeys(),
            BenchmarkScenario.ScalarCanonicalKeyPropagation => PropagateScalarCanonicalKeys(),
            BenchmarkScenario.CompositeCanonicalKeyPropagation => PropagateCompositeCanonicalKeys(),
            BenchmarkScenario.TypedIdCanonicalKeyPropagation => PropagateTypedIdCanonicalKeys(),
            BenchmarkScenario.ConverterBackedCanonicalKeyPropagation => PropagateConverterBackedCanonicalKeys(),
            BenchmarkScenario.BinaryCanonicalKeyPropagation => PropagateBinaryCanonicalKeys(),
            BenchmarkScenario.SourceBatchSliceCreation => CreateSourceBatchSlices(),
            BenchmarkScenario.SourceRequestConstruction => ConstructSourceRequests(),
            BenchmarkScenario.SourceLoaderResultConstruction => ConstructSourceLoaderResultStorage(),
            BenchmarkScenario.SourceResultValidation => ValidateSourceResults(),
            BenchmarkScenario.SourceCacheResultPublication => PublishSourceCacheResults(),
            BenchmarkScenario.MutationStateChangeCapture => CaptureMutationStateChanges(),
            BenchmarkScenario.MutationExecutionPreflight => ValidateMutationExecutionPreflight(),
            BenchmarkScenario.MutationCommandPreparation => PrepareMutationCommands(),
            BenchmarkScenario.MutationFinalDriftValidation => ValidateFinalMutationDrift(),
            BenchmarkScenario.WarmPrimaryKeyFetchWithCacheEstimate => LoadEmployeesByPrimaryKeyBatchWithCacheEstimate(),
            BenchmarkScenario.WarmRelationTraversalWithCacheEstimate => TraverseWarmDepartmentNamesBatchWithCacheEstimate(),
            BenchmarkScenario.LargeRelationIndexPreload => PreloadLargeRelationIndex(),
            BenchmarkScenario.CompositeDynamicKeyWorkload => CreateCompositeDynamicKeys(),
            _ => throw new InvalidOperationException($"Unsupported benchmark scenario '{scenario}'.")
        };

        var after = SnapshotMetrics();
        var delta = CreateDeltaArtifact(method, providerName, GetOperationsPerInvoke(scenario), before, after);

        switch (scenario)
        {
            case BenchmarkScenario.CrudWorkflowSmall:
            case BenchmarkScenario.CrudWorkflowBatch:
                CleanupCrudWorkflowEmployees();
                break;
            case BenchmarkScenario.InsertEmployeesBatch:
                CleanupInsertedEmployees();
                break;
            case BenchmarkScenario.UpdateEmployeesBatch:
                CleanupUpdatedEmployees();
                break;
            case BenchmarkScenario.MutationExecutionPreflight:
            case BenchmarkScenario.MutationCommandPreparation:
            case BenchmarkScenario.MutationFinalDriftValidation:
                CleanupMutationExecutionPreflight();
                break;
        }

        return delta;
    }

    public DataLinqMetricsSnapshot SnapshotMetrics() => DataLinqMetrics.Snapshot();

    public void Dispose()
    {
        CleanupMutationExecutionPreflight();
        databaseScope.Dispose();
    }

    internal static BenchmarkTelemetryDeltaArtifact CreateDeltaArtifact(
        string method,
        string providerName,
        int operationsPerInvoke,
        DataLinqMetricsSnapshot before,
        DataLinqMetricsSnapshot after)
    {
        static double Normalize(long afterValue, long beforeValue, int operationsPerInvoke)
            => (afterValue - beforeValue) / (double)operationsPerInvoke;

        var relationHits = Normalize(
            after.Relations.ReferenceCacheHits + after.Relations.CollectionCacheHits,
            before.Relations.ReferenceCacheHits + before.Relations.CollectionCacheHits,
            operationsPerInvoke);
        var relationLoads = Normalize(
            after.Relations.ReferenceLoads + after.Relations.CollectionLoads,
            before.Relations.ReferenceLoads + before.Relations.CollectionLoads,
            operationsPerInvoke);

        return new BenchmarkTelemetryDeltaArtifact(
            Method: method,
            ProviderName: providerName,
            OperationsPerInvoke: operationsPerInvoke,
            EntityQueriesPerOperation: Normalize(after.Queries.EntityExecutions, before.Queries.EntityExecutions, operationsPerInvoke),
            ScalarQueriesPerOperation: Normalize(after.Queries.ScalarExecutions, before.Queries.ScalarExecutions, operationsPerInvoke),
            TransactionStartsPerOperation: Normalize(after.Transactions.Starts, before.Transactions.Starts, operationsPerInvoke),
            TransactionCommitsPerOperation: Normalize(after.Transactions.Commits, before.Transactions.Commits, operationsPerInvoke),
            TransactionRollbacksPerOperation: Normalize(after.Transactions.Rollbacks, before.Transactions.Rollbacks, operationsPerInvoke),
            MutationInsertsPerOperation: Normalize(after.Mutations.Inserts, before.Mutations.Inserts, operationsPerInvoke),
            MutationUpdatesPerOperation: Normalize(after.Mutations.Updates, before.Mutations.Updates, operationsPerInvoke),
            MutationDeletesPerOperation: Normalize(after.Mutations.Deletes, before.Mutations.Deletes, operationsPerInvoke),
            MutationAffectedRowsPerOperation: Normalize(after.Mutations.AffectedRows, before.Mutations.AffectedRows, operationsPerInvoke),
            RowCacheHitsPerOperation: Normalize(after.RowCache.Hits, before.RowCache.Hits, operationsPerInvoke),
            RowCacheMissesPerOperation: Normalize(after.RowCache.Misses, before.RowCache.Misses, operationsPerInvoke),
            RowCacheStoresPerOperation: Normalize(after.RowCache.Stores, before.RowCache.Stores, operationsPerInvoke),
            DatabaseRowsPerOperation: Normalize(after.RowCache.DatabaseRowsLoaded, before.RowCache.DatabaseRowsLoaded, operationsPerInvoke),
            MaterializationsPerOperation: Normalize(after.RowCache.Materializations, before.RowCache.Materializations, operationsPerInvoke),
            RelationHitsPerOperation: relationHits,
            RelationLoadsPerOperation: relationLoads,
            CacheInvalidationOperationsPerOperation: Normalize(after.CacheInvalidations.Operations, before.CacheInvalidations.Operations, operationsPerInvoke),
            CacheInvalidationRowsRemovedPerOperation: Normalize(after.CacheInvalidations.RowsRemoved, before.CacheInvalidations.RowsRemoved, operationsPerInvoke),
            CacheInvalidationTablesClearedPerOperation: Normalize(after.CacheInvalidations.TablesCleared, before.CacheInvalidations.TablesCleared, operationsPerInvoke),
            CacheInvalidationProviderKeysPerOperation: Normalize(after.CacheInvalidations.ProviderKeys, before.CacheInvalidations.ProviderKeys, operationsPerInvoke),
            CacheInvalidationApproximateWorkPerOperation: Normalize(after.CacheInvalidations.ApproximateWork, before.CacheInvalidations.ApproximateWork, operationsPerInvoke),
            CacheInvalidationPreciseOperationsPerOperation: Normalize(after.CacheInvalidations.PreciseOperations, before.CacheInvalidations.PreciseOperations, operationsPerInvoke),
            CacheInvalidationConservativeFallbackOperationsPerOperation: Normalize(after.CacheInvalidations.ConservativeFallbackOperations, before.CacheInvalidations.ConservativeFallbackOperations, operationsPerInvoke),
            ReaderExecutionsPerOperation: Normalize(after.Commands.ReaderExecutions, before.Commands.ReaderExecutions, operationsPerInvoke));
    }

    private static int GetOperationsPerInvoke(BenchmarkScenario scenario)
        => scenario switch
        {
            BenchmarkScenario.ProviderInitialization => 1,
            BenchmarkScenario.StartupPrimaryKeyFetch => 1,
            BenchmarkScenario.CrudWorkflowSmall => CrudWorkflowSmallOperationCount,
            BenchmarkScenario.CrudWorkflowBatch => CrudWorkflowOperationCount,
            BenchmarkScenario.InsertEmployeesBatch => MutationBatchOperationCount,
            BenchmarkScenario.UpdateEmployeesBatch => MutationBatchOperationCount,
            BenchmarkScenario.ColdPrimaryKeyFetch => BatchOperationCount,
            BenchmarkScenario.WarmPrimaryKeyFetch => BatchOperationCount,
            BenchmarkScenario.WarmGeneratedStaticGet => BatchOperationCount,
            BenchmarkScenario.ColdRelationTraversal => BatchOperationCount,
            BenchmarkScenario.WarmRelationTraversal => BatchOperationCount,
            BenchmarkScenario.ScalarRowCacheAddGetRemove => BatchOperationCount,
            BenchmarkScenario.InvalidateOneEmployeeRow => BatchOperationCount,
            BenchmarkScenario.InvalidateManyEmployeeRows => 1,
            BenchmarkScenario.InvalidateEmployeeTable => 1,
            BenchmarkScenario.InvalidateDatabase => 1,
            BenchmarkScenario.RepeatedNonPrimaryKeyEqualityFetch => BatchOperationCount,
            BenchmarkScenario.RepeatedInPredicateFetch => BatchOperationCount,
            BenchmarkScenario.RepeatedScalarAny => BatchOperationCount,
            BenchmarkScenario.PreparePrimaryKeySingle => BatchOperationCount,
            BenchmarkScenario.PreparedPrimaryKeySingle => BatchOperationCount,
            BenchmarkScenario.PreparedNonPrimaryKeyEquality => BatchOperationCount,
            BenchmarkScenario.PreparedScalarAny => BatchOperationCount,
            BenchmarkScenario.OrdinaryInCount => BatchOperationCount,
            BenchmarkScenario.PreparedInCount => BatchOperationCount,
            BenchmarkScenario.ExpressionParseStructuralTemplate => BatchOperationCount,
            BenchmarkScenario.ExpressionParseTemplateInitialBind => BatchOperationCount,
            BenchmarkScenario.TemplateFreezeValidation => BatchOperationCount,
            BenchmarkScenario.InvocationBindScalarLocalSequence => BatchOperationCount,
            BenchmarkScenario.SqlRequestCapabilityPreparation => BatchOperationCount,
            BenchmarkScenario.SqlAdapterScalarAny => V09SqlAdapterOperationCount,
            BenchmarkScenario.CanonicalProviderRowDecoding => BatchOperationCount,
            BenchmarkScenario.ProviderRowModelMaterialization => BatchOperationCount,
            BenchmarkScenario.ProviderRowDecodeMaterialization => BatchOperationCount,
            BenchmarkScenario.SingularSourceArgumentValidation => BatchOperationCount,
            BenchmarkScenario.SingularSourceSqlPreparation => BatchOperationCount,
            BenchmarkScenario.SingularSourceResultValidation => BatchOperationCount,
            BenchmarkScenario.KnownMissMaterializationPublication => BatchOperationCount,
            BenchmarkScenario.CompositeKeyReconstructionBaseline => BatchOperationCount,
            BenchmarkScenario.ScalarCanonicalKeyPropagation => BatchOperationCount,
            BenchmarkScenario.CompositeCanonicalKeyPropagation => BatchOperationCount,
            BenchmarkScenario.TypedIdCanonicalKeyPropagation => BatchOperationCount,
            BenchmarkScenario.ConverterBackedCanonicalKeyPropagation => BatchOperationCount,
            BenchmarkScenario.BinaryCanonicalKeyPropagation => BatchOperationCount,
            BenchmarkScenario.SourceBatchSliceCreation => BatchOperationCount,
            BenchmarkScenario.SourceRequestConstruction => BatchOperationCount,
            BenchmarkScenario.SourceLoaderResultConstruction => BatchOperationCount,
            BenchmarkScenario.SourceResultValidation => BatchOperationCount,
            BenchmarkScenario.SourceCacheResultPublication => BatchOperationCount,
            BenchmarkScenario.MutationStateChangeCapture => BatchOperationCount,
            BenchmarkScenario.MutationExecutionPreflight => BatchOperationCount,
            BenchmarkScenario.MutationCommandPreparation => BatchOperationCount,
            BenchmarkScenario.MutationFinalDriftValidation => BatchOperationCount,
            BenchmarkScenario.WarmPrimaryKeyFetchWithCacheEstimate => BatchOperationCount,
            BenchmarkScenario.WarmRelationTraversalWithCacheEstimate => BatchOperationCount,
            BenchmarkScenario.LargeRelationIndexPreload => 1,
            BenchmarkScenario.CompositeDynamicKeyWorkload => BatchOperationCount,
            _ => throw new InvalidOperationException($"Unsupported benchmark scenario '{scenario}'.")
        };

    private static InsertEmployeeTemplate CreateInsertTemplate(int index)
    {
        var month = (index % 12) + 1;
        var day = (index % 28) + 1;
        return new InsertEmployeeTemplate(
            new DateOnly(1970 + (index % 25), month, day),
            $"BenchFirst{index:0000}",
            $"BenchLast{index:0000}",
            index % 2 == 0 ? Employee.Employeegender.M : Employee.Employeegender.F,
            new DateOnly(2000 + (index % 20), month, day));
    }

    private void CleanupUpdatedEmployees(IEnumerable<int> employeeNumbers)
    {
        using var transaction = Database.Transaction();

        foreach (var employeeNumber in employeeNumbers)
        {
            var employee = transaction.Query().Employees.Single(x => x.emp_no == employeeNumber);
            var originalLastName = originalMutationLastNames[employeeNumber];
            transaction.Update(employee, mutable => mutable.last_name = originalLastName);
        }

        transaction.Commit();
    }

    private static string GetScenarioDisplayName(BenchmarkScenario scenario)
        => scenario switch
        {
            BenchmarkScenario.ProviderInitialization => "Provider initialization",
            BenchmarkScenario.StartupPrimaryKeyFetch => "Startup primary-key fetch",
            BenchmarkScenario.CrudWorkflowSmall => "CRUD workflow small",
            BenchmarkScenario.CrudWorkflowBatch => "CRUD workflow batch",
            BenchmarkScenario.InsertEmployeesBatch => "Insert employees",
            BenchmarkScenario.UpdateEmployeesBatch => "Update employees",
            BenchmarkScenario.ColdPrimaryKeyFetch => "Cold primary-key fetch",
            BenchmarkScenario.WarmPrimaryKeyFetch => "Warm primary-key fetch",
            BenchmarkScenario.WarmGeneratedStaticGet => "Warm generated static Get",
            BenchmarkScenario.ColdRelationTraversal => "Cold relation traversal",
            BenchmarkScenario.WarmRelationTraversal => "Warm relation traversal",
            BenchmarkScenario.ScalarRowCacheAddGetRemove => "Scalar row-cache add/get/remove",
            BenchmarkScenario.InvalidateOneEmployeeRow => "Invalidate one employee row",
            BenchmarkScenario.InvalidateManyEmployeeRows => "Invalidate many employee rows",
            BenchmarkScenario.InvalidateEmployeeTable => "Invalidate employee table",
            BenchmarkScenario.InvalidateDatabase => "Invalidate database",
            BenchmarkScenario.RepeatedNonPrimaryKeyEqualityFetch => "Repeated non-PK equality fetch",
            BenchmarkScenario.RepeatedInPredicateFetch => "Repeated IN predicate fetch",
            BenchmarkScenario.RepeatedScalarAny => "Repeated scalar Any",
            BenchmarkScenario.PreparePrimaryKeySingle => "Prepare primary-key Single",
            BenchmarkScenario.PreparedPrimaryKeySingle => "Prepared warm primary-key Single",
            BenchmarkScenario.PreparedNonPrimaryKeyEquality => "Prepared non-PK equality First",
            BenchmarkScenario.PreparedScalarAny => "Prepared scalar Any",
            BenchmarkScenario.OrdinaryInCount => "Ordinary IN Count",
            BenchmarkScenario.PreparedInCount => "Prepared IN Count",
            BenchmarkScenario.ExpressionParseStructuralTemplate => "Expression parse/structural template",
            BenchmarkScenario.ExpressionParseTemplateInitialBind => "Expression parse/template/initial bind",
            BenchmarkScenario.TemplateFreezeValidation => "Template freeze/validation",
            BenchmarkScenario.InvocationBindScalarLocalSequence => "Invocation bind scalar/local sequence",
            BenchmarkScenario.SqlRequestCapabilityPreparation => "SQL request/capability preparation",
            BenchmarkScenario.SqlAdapterScalarAny => "SQL adapter scalar Any",
            BenchmarkScenario.CanonicalProviderRowDecoding => "Canonical provider-row decoding",
            BenchmarkScenario.ProviderRowModelMaterialization => "Provider-row model materialization",
            BenchmarkScenario.ProviderRowDecodeMaterialization => "Provider-row decode/materialization pipeline",
            BenchmarkScenario.SingularSourceArgumentValidation => "Singular source argument validation",
            BenchmarkScenario.SingularSourceSqlPreparation => "Singular source SQL preparation",
            BenchmarkScenario.SingularSourceResultValidation => "Singular source result validation",
            BenchmarkScenario.KnownMissMaterializationPublication => "Known-miss materialization/publication",
            BenchmarkScenario.CompositeKeyReconstructionBaseline => "Composite key reconstruction baseline",
            BenchmarkScenario.ScalarCanonicalKeyPropagation => "Scalar canonical-key propagation",
            BenchmarkScenario.CompositeCanonicalKeyPropagation => "Composite canonical-key propagation",
            BenchmarkScenario.TypedIdCanonicalKeyPropagation => "Typed-ID canonical-key propagation",
            BenchmarkScenario.ConverterBackedCanonicalKeyPropagation => "Converter-backed canonical-key propagation",
            BenchmarkScenario.BinaryCanonicalKeyPropagation => "Binary canonical-key propagation",
            BenchmarkScenario.SourceBatchSliceCreation => "Source batch slice creation",
            BenchmarkScenario.SourceRequestConstruction => "Source request construction",
            BenchmarkScenario.SourceLoaderResultConstruction => "Source loader result construction",
            BenchmarkScenario.SourceResultValidation => "Source result validation",
            BenchmarkScenario.SourceCacheResultPublication => "Source cache result publication",
            BenchmarkScenario.MutationStateChangeCapture => "Mutation state-change capture",
            BenchmarkScenario.MutationExecutionPreflight => "Mutation execution preflight",
            BenchmarkScenario.MutationCommandPreparation => "Mutation command preparation",
            BenchmarkScenario.MutationFinalDriftValidation => "Mutation final drift validation",
            BenchmarkScenario.WarmPrimaryKeyFetchWithCacheEstimate => "Warm PK with cache estimate",
            BenchmarkScenario.WarmRelationTraversalWithCacheEstimate => "Warm relation with cache estimate",
            BenchmarkScenario.LargeRelationIndexPreload => "Large relation index preload",
            BenchmarkScenario.CompositeDynamicKeyWorkload => "Composite dynamic key workload",
            _ => throw new InvalidOperationException($"Unsupported benchmark scenario '{scenario}'.")
        };

    private void ValidateV09QueryScenario()
    {
        var scalarCount = v09QueryBindingValues.Count(static value =>
            value is QueryPlanInvocationValue.Scalar);
        var sequence = v09QueryBindingValues
            .OfType<QueryPlanInvocationValue.LocalSequence>()
            .SingleOrDefault();

        if (scalarCount != 1 || sequence?.Values.Count != 3)
        {
            throw new InvalidOperationException(
                "The v0.9 query benchmark must capture exactly one scalar and one three-item local sequence.");
        }

        WarmV09SqlAdapter();
    }

    private static int AddEstimatedCacheBytesChecksum(int checksum)
    {
        var estimatedBytes = DataLinqMetrics.Snapshot().Occupancy.EstimatedCacheBytes;
        return unchecked(checksum + (int)(estimatedBytes & 0x7fffffff));
    }

    private readonly record struct InsertEmployeeTemplate(
        DateOnly BirthDate,
        string FirstName,
        string LastName,
        Employee.Employeegender Gender,
        DateOnly HireDate);

    private readonly record struct PreparedAnyArgument(
        int EmployeeNumber,
        Employee.Employeegender Gender);

    private sealed class PrecomputedProviderDataReader(object?[] values) : IDataLinqDataReader
    {
        public object GetValue(int ordinal) => values[ordinal]!;
        public int GetOrdinal(string name) => throw new NotSupportedException();
        public string GetString(int ordinal) => (string)values[ordinal]!;
        public bool GetBoolean(int ordinal) => (bool)values[ordinal]!;
        public int GetInt32(int ordinal) => Convert.ToInt32(values[ordinal]);
        public DateOnly GetDateOnly(int ordinal) => (DateOnly)values[ordinal]!;
        public Guid GetGuid(int ordinal) => (Guid)values[ordinal]!;
        public byte[]? GetBytes(int ordinal) => (byte[]?)values[ordinal];

        public long GetBytes(int ordinal, Span<byte> buffer)
        {
            var bytes = (byte[]?)values[ordinal] ?? [];
            bytes.AsSpan().CopyTo(buffer);
            return bytes.Length;
        }

        public T? GetValue<T>(ColumnDefinition column) => (T?)values[column.Index];
        public T? GetValue<T>(ColumnDefinition column, int ordinal) => (T?)values[ordinal];
        public bool ReadNextRow() => throw new NotSupportedException();
        public bool IsDbNull(int ordinal) => values[ordinal] is null or DBNull;
        public void Dispose() { }
    }
}
