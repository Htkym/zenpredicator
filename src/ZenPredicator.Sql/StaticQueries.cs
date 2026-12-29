using System.Data;

namespace ZenPredicator;

public enum ZenOperator { Equal, NotEqual, Contains, StartsWith, EndsWith, Between, In, NotIn }

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ZenWhereAttribute(string member, ZenOperator operation) : Attribute
{
    public string Member { get; } = member;
    public ZenOperator Operation { get; } = operation;
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class ZenNpgsqlBindingAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Method)]
public sealed class ZenQueryAttribute(Type entityType, string table, params string[] select) : Attribute
{
    public Type EntityType { get; } = entityType;
    public string Table { get; } = table;
    public IReadOnlyList<string> Select { get; } = select;
    public string? Schema { get; set; }
    public string? Skip { get; set; }
    public string? Take { get; set; }
    public SqlDialectFlags Dialects { get; set; } = SqlDialectFlags.All;
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ZenOrderByAttribute(string member, SortDirection direction = SortDirection.Ascending,
    NullSortOrder nulls = NullSortOrder.DialectDefault) : Attribute
{
    public string Member { get; } = member;
    public SortDirection Direction { get; } = direction;
    public NullSortOrder Nulls { get; } = nulls;
}

public sealed class CompiledQuery<TEntity, TArgs>(CompiledPredicate<TEntity, TArgs> plan,
    Func<TArgs, QuerySpec<TEntity>> specification)
{
    internal CompiledPredicate<TEntity, TArgs> Predicate => plan;
    public string GetSql(SqlDialectKind dialect) => plan.GetSql(dialect);
    public QuerySpec<TEntity> ToQuerySpec(TArgs values) => specification(values);

    public PreparedBinding<TArgs> Prepare(IDbCommand command, SqlDialectKind dialect)
    {
        var binding = plan.Prepare(command, dialect);
        command.CommandText = GetSql(dialect);
        return binding;
    }

    public void ApplyTo(IDbCommand command, SqlDialectKind dialect, TArgs values)
    {
        ArgumentNullException.ThrowIfNull(command);
        plan.ApplyTo(command, dialect, values);
        command.CommandText = GetSql(dialect);
    }
}

public readonly struct GeneratedSet
{
    private static readonly ColumnMapping Column = new("Element", "Element");

    private GeneratedSet(object payload, bool containsNull)
    {
        _payload = payload;
        ContainsNull = containsNull ? 1 : 0;
    }

    private readonly object _payload;
    public object Payload => _payload is Array array ? ParameterBinding.CopyArray(array) : _payload;
    public int ContainsNull { get; }

    public static GeneratedSet Create<T>(T[] items, SqlDialectKind dialect)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items is string?[] strings && dialect is SqlDialectKind.MySql or SqlDialectKind.MariaDb or SqlDialectKind.Oracle)
        {
            foreach (var text in strings)
            {
                if (text is null) continue;
                if (dialect == SqlDialectKind.Oracle
                    ? text.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(text) > 4000
                    : text.Length > 4000)
                    throw new ZenPredicatorTranslationException("A text item exceeds the JSON_TABLE column contract for this dialect.");
            }
        }
        var values = items;
        if (default(T) is null && Array.IndexOf(items, default!) >= 0)
            values = Array.FindAll(items, static item => item is not null);
        var binding = dialect == SqlDialectKind.PostgreSql ? Binding.Array : Binding.Json;
        object payload = ParameterBinding.Collection(values, null, Column, dialect, binding, typeof(T));
        return new(payload, values.Length != items.Length);
    }
}
