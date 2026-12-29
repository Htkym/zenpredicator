using System.Runtime.CompilerServices;

namespace ZenPredicator;

public readonly struct InPredicate<TEntity, TValue>
{
    private readonly PredicateNode? _node;
    private readonly ParameterBag _parameters;

    internal InPredicate(FieldRef<TEntity, TValue> field, TValue[] items, int length, bool negated)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (items.Length != 0) _parameters = new(ParameterSlotValue.Collection(items));
        _node = length == 0
            ? (negated ? Filter<TEntity>.AlwaysTrue : Filter<TEntity>.AlwaysFalse).RootNode
            : FilterExtensions.Membership(field, items, length, negated);
    }

    private PredicateNode Node => _node ?? throw new InvalidOperationException("Initialize a membership predicate first.");

    public Filter<TEntity> ToFilter() => Node.Kind switch
    {
        PredicateKind.True => Filter<TEntity>.AlwaysTrue,
        PredicateKind.False => Filter<TEntity>.AlwaysFalse,
        _ => new(Node, _parameters)
    };

    public PreparedMembership<TScalar> PrepareWith<TScalar>(FieldRef<TEntity, TScalar> field,
        ISqlDialect dialect, EntityMap<TEntity> map, SqlCompileOptions? options = null) where TScalar : notnull
    {
        ArgumentNullException.ThrowIfNull(field);
        var root = PredicateNode.Compose(PredicateKind.And, Node, field.Leaf(PredicateKind.Equal));
        var plan = SqlCompiler.MembershipPlan(root, dialect, map, options);
        return new(plan, _parameters, map, options?.TableParameter);
    }

    public SqlPredicateResult ToSql(ISqlDialect dialect, SqlCompileOptions? options = null) =>
        ToSql(dialect, EntityMap<TEntity>.Generated, options);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SqlPredicateResult ToSql(ISqlDialect dialect, EntityMap<TEntity> map, SqlCompileOptions? options = null) =>
        new(SqlCompiler.MembershipPlan(Node, dialect, map, options), _parameters, map, 0, 0, options?.TableParameter);
}

public static class MembershipExtensions
{
    public static InPredicate<TEntity, TValue> In<TEntity, TValue>(this FieldRef<TEntity, TValue> field, FrozenValues<TValue> values) =>
        new(field, values.Items, values.Count, false);

    public static InPredicate<TEntity, TValue> NotIn<TEntity, TValue>(this FieldRef<TEntity, TValue> field, FrozenValues<TValue> values) =>
        new(field, values.Items, values.Count, true);

    public static InPredicate<TEntity, TValue> In<TEntity, TValue>(this FieldRef<TEntity, TValue> field, params ReadOnlySpan<TValue> values) =>
        new(field, FilterExtensions.Snapshot(values), values.Length, false);

    public static InPredicate<TEntity, TValue> NotIn<TEntity, TValue>(this FieldRef<TEntity, TValue> field, params ReadOnlySpan<TValue> values) =>
        new(field, FilterExtensions.Snapshot(values), values.Length, true);

    public static InPredicate<TEntity, TValue> In<TEntity, TValue>(this FieldRef<TEntity, TValue> field, TValue[] values) =>
        new(field, FilterExtensions.Snapshot(values), values.Length, false);

    public static InPredicate<TEntity, TValue> NotIn<TEntity, TValue>(this FieldRef<TEntity, TValue> field, TValue[] values) =>
        new(field, FilterExtensions.Snapshot(values), values.Length, true);

    public static InPredicate<TEntity, TValue> In<TEntity, TValue>(this FieldRef<TEntity, TValue> field, IEnumerable<TValue> values) =>
        Create(field, values, false);

    public static InPredicate<TEntity, TValue> NotIn<TEntity, TValue>(this FieldRef<TEntity, TValue> field, IEnumerable<TValue> values) =>
        Create(field, values, true);

    private static InPredicate<TEntity, TValue> Create<TEntity, TValue>(FieldRef<TEntity, TValue> field, IEnumerable<TValue> values, bool negated)
    {
        var items = FilterExtensions.Snapshot(values, out var length);
        return new(field, items, length, negated);
    }
}
