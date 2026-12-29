namespace ZenPredicator;

public sealed partial class Filter<TEntity> : IParameterPrefix
{
    int IParameterPrefix.SlotCount => RootNode.SlotCount;
    ParameterSlotValue IParameterPrefix.this[int index] => Parameters[index];
    internal PredicateNode RootNode { get; }
    internal ParameterBag Parameters { get; }
    public static Filter<TEntity> Empty { get; } = new(new(PredicateKind.Empty));
    public static Filter<TEntity> AlwaysTrue { get; } = new(new(PredicateKind.True));
    public static Filter<TEntity> AlwaysFalse { get; } = new(new(PredicateKind.False));
    public bool IsEmpty => RootNode.Kind == PredicateKind.Empty;

    internal Filter(PredicateNode root, ParameterBag parameters = default)
    {
        RootNode = root;
        Parameters = parameters;
    }

    internal Filter<TEntity> AppendValue(PredicateNode node, ParameterSlotValue value, bool or)
    {
        if (RootNode.SlotCount >= 8) return Append(node, new(value), or);
        var root = IsEmpty ? node : PredicateNode.Compose(or ? PredicateKind.Or : PredicateKind.And, RootNode, node);
        return new(root, new ParameterBag(RootNode.SlotCount == 0 ? null : this, value));
    }

    internal Filter<TEntity> Append(PredicateNode node, in ParameterBag values, bool or)
    {
        if (node.Kind == PredicateKind.Empty) return this;
        if (IsEmpty) return new(node, values);
        return new(PredicateNode.Compose(or ? PredicateKind.Or : PredicateKind.And, RootNode, node), Parameters.Concat(this, node.SlotCount, values));
    }

    public Filter<TEntity> And(Filter<TEntity> other) => IsEmpty ? other : Append(other.RootNode, other.Parameters, false);
    public Filter<TEntity> Or(Filter<TEntity> other) => IsEmpty ? other : Append(other.RootNode, other.Parameters, true);

    public Filter<TEntity> Not() => RootNode.Kind switch
    {
        PredicateKind.Empty => this,
        PredicateKind.True => AlwaysFalse,
        PredicateKind.False => AlwaysTrue,
        PredicateKind.Not => new(RootNode.Left!, Parameters),
        _ => new(PredicateNode.Compose(PredicateKind.Not, RootNode), Parameters)
    };

    private Filter<TEntity> Group(Filter<TEntity> group, bool or) => group.IsEmpty ? this :
        Append(PredicateNode.Compose(PredicateKind.Group, group.RootNode), group.Parameters, or);
    public Filter<TEntity> AndGroup(Filter<TEntity> group) => Group(group, false);
    public Filter<TEntity> OrGroup(Filter<TEntity> group) => Group(group, true);
    public Filter<TEntity> AndGroup(Func<Filter<TEntity>, Filter<TEntity>> configure) => AndGroup(configure(Empty));
    public Filter<TEntity> OrGroup(Func<Filter<TEntity>, Filter<TEntity>> configure) => OrGroup(configure(Empty));
    public Filter<TEntity> AndGroupIf(bool condition, Func<Filter<TEntity>, Filter<TEntity>> configure) =>
        condition ? AndGroup(configure) : this;
    public Filter<TEntity> OrGroupIf(bool condition, Func<Filter<TEntity>, Filter<TEntity>> configure) =>
        condition ? OrGroup(configure) : this;

    public static Filter<TEntity> operator &(Filter<TEntity> left, Filter<TEntity> right) => left.And(right);
    public static Filter<TEntity> operator |(Filter<TEntity> left, Filter<TEntity> right) => left.Or(right);
    public static Filter<TEntity> operator !(Filter<TEntity> filter) => filter.Not();
}
