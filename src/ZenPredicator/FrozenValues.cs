using System.Runtime.CompilerServices;

namespace ZenPredicator;

public static class FrozenValues
{
    public static FrozenValues<T> Create<T>(T[] values) => new(FilterExtensions.Snapshot(values), values.Length);

    public static FrozenValues<T> Create<T>(ReadOnlySpan<T> values) => new(FilterExtensions.Snapshot(values), values.Length);

    public static FrozenValues<T> Create<T>(IEnumerable<T> values) =>
        new(FilterExtensions.Snapshot(values, out var length), length);
}

public readonly struct FrozenValues<T>
{
    private readonly T[]? _items;

    internal FrozenValues(T[] items, int length)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() && typeof(T) != typeof(string) && typeof(T) != typeof(byte[]))
            throw new NotSupportedException("Keep reference-containing elements on the ordinary In or NotIn path.");
        _items = items;
        Count = length;
    }

    internal T[] Items => _items ?? throw new InvalidOperationException("Create the snapshot before using it.");
    public int Count { get; }
    public int NullCount => Count - Items.Length;
}

public static partial class FilterExtensions
{
    public static Filter<T> In<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, FrozenValues<TValue> values) =>
        AppendFrozen(filter, field, values, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, FrozenValues<TValue> values) =>
        AppendFrozen(filter, field, values, true);

    private static Filter<T> AppendFrozen<T, TValue>(Filter<T> filter, FieldRef<T, TValue> field,
        FrozenValues<TValue> values, bool negated)
    {
        ArgumentNullException.ThrowIfNull(field);
        var items = values.Items;
        if (values.Count == 0) return filter.And(negated ? Filter.True<T>() : Filter.False<T>());
        var node = Membership(field, items, values.Count, negated);
        return items.Length == 0
            ? filter.Append(node, default, false)
            : filter.AppendValue(node, ParameterSlotValue.Collection(items), false);
    }

    internal static PredicateNode Membership<T, TValue>(FieldRef<T, TValue> field, TValue[] items,
        int length, bool negated) =>
        items.Length == 0
            ? field.Leaf(negated ? PredicateKind.IsNotNull : PredicateKind.IsNull)
            : field.Membership(negated ? PredicateKind.NotIn : PredicateKind.In, items.Length, items.Length != length);
}
