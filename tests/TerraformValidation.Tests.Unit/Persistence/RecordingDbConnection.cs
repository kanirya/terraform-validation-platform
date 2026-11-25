using System.Collections;
using System.Data;
using System.Data.Common;

namespace TerraformValidation.Tests.Unit.Persistence;

/// <summary>
/// Minimal ADO.NET test double that records the commands executed against it. It exists so the
/// interceptor's real logic (statement text, parameter binding, state guards, error handling) can be
/// exercised without a live PostgreSQL server; the end-to-end GUC behavior is covered by the
/// Testcontainers RLS/pooled-connection property tests.
/// </summary>
internal sealed class RecordingDbConnection : DbConnection
{
    private ConnectionState _state;

    public RecordingDbConnection(ConnectionState state = ConnectionState.Open) => _state = state;

    /// <summary>Every command executed, in order: the statement text and its bound parameters.</summary>
    public List<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)> Executed { get; } = new();

    /// <summary>When set, execution throws instead of recording (simulates a server-side failure).</summary>
    public Exception? ExecutionFailure { get; set; }

    public override string ConnectionString { get; set; } = "recording";

    public override string Database => "recording";

    public override string DataSource => "recording";

    public override string ServerVersion => "0.0";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) { }

    public override void Close() => _state = ConnectionState.Closed;

    public override void Open() => _state = ConnectionState.Open;

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        throw new NotSupportedException();

    protected override DbCommand CreateDbCommand() => new RecordingDbCommand(this);

    internal void Record(RecordingDbCommand command)
    {
        if (ExecutionFailure is not null)
        {
            throw ExecutionFailure;
        }

        var parameters = command.RecordedParameters
            .Select(p => (p.ParameterName, p.Value))
            .ToList();

        Executed.Add((command.CommandText, parameters));
    }
}

internal sealed class RecordingDbCommand : DbCommand
{
    private readonly RecordingDbConnection _connection;
    private readonly RecordingParameterCollection _parameters = new();

    public RecordingDbCommand(RecordingDbConnection connection) => _connection = connection;

    public IReadOnlyList<DbParameter> RecordedParameters => _parameters.Items;

    public override string CommandText { get; set; } = string.Empty;

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get => _connection; set { } }

    protected override DbParameterCollection DbParameterCollection => _parameters;

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel() { }

    public override int ExecuteNonQuery()
    {
        _connection.Record(this);
        return 1;
    }

    public override object? ExecuteScalar()
    {
        _connection.Record(this);
        return null;
    }

    public override void Prepare() { }

    protected override DbParameter CreateDbParameter() => new RecordingDbParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
        throw new NotSupportedException();
}

internal sealed class RecordingDbParameter : DbParameter
{
    public override DbType DbType { get; set; } = DbType.String;

    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;

    public override bool IsNullable { get; set; }

    public override string ParameterName { get; set; } = string.Empty;

    public override int Size { get; set; }

    public override string SourceColumn { get; set; } = string.Empty;

    public override bool SourceColumnNullMapping { get; set; }

    public override object? Value { get; set; }

    public override void ResetDbType() => DbType = DbType.String;
}

internal sealed class RecordingParameterCollection : DbParameterCollection
{
    private readonly List<DbParameter> _items = new();

    public IReadOnlyList<DbParameter> Items => _items;

    public override int Count => _items.Count;

    public override object SyncRoot => _items;

    public override int Add(object value)
    {
        _items.Add((DbParameter)value);
        return _items.Count - 1;
    }

    public override void AddRange(Array values)
    {
        foreach (var value in values)
        {
            Add(value!);
        }
    }

    public override void Clear() => _items.Clear();

    public override bool Contains(object value) => _items.Contains((DbParameter)value);

    public override bool Contains(string value) => IndexOf(value) >= 0;

    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);

    public override int IndexOf(string parameterName) =>
        _items.FindIndex(p => p.ParameterName == parameterName);

    public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);

    public override void Remove(object value) => _items.Remove((DbParameter)value);

    public override void RemoveAt(int index) => _items.RemoveAt(index);

    public override void RemoveAt(string parameterName) => RemoveAt(IndexOf(parameterName));

    protected override DbParameter GetParameter(int index) => _items[index];

    protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];

    protected override void SetParameter(int index, DbParameter value) => _items[index] = value;

    protected override void SetParameter(string parameterName, DbParameter value) =>
        _items[IndexOf(parameterName)] = value;
}
