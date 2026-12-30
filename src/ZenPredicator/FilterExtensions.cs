using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static ZenPredicator.EntityExpressionParser;

namespace ZenPredicator;

public static partial class FilterExtensions
{
    public static Filter<T> Any<T, TChild>(this Filter<T> filter, Expression<Func<T, IEnumerable<TChild>>> navigation,
        Filter<TChild> predicate) => Quantify(filter, Parse(navigation), predicate, PredicateKind.Any);

    public static Filter<T> All<T, TChild>(this Filter<T> filter, Expression<Func<T, IEnumerable<TChild>>> navigation,
        Filter<TChild> predicate) => Quantify(filter, Parse(navigation), predicate, PredicateKind.All);

    private static Filter<T> Quantify<T, TChild>(Filter<T> filter, FieldRef<T, IEnumerable<TChild>> navigation,
        Filter<TChild> predicate, PredicateKind kind)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (predicate.IsEmpty) throw new ZenPredicatorTranslationException("Specify a child predicate or Filter.True.");
        return filter.Append(new(kind, navigation, left: predicate.RootNode, quantifier: Collection<TChild>.Operator),
            predicate.Parameters, false);
    }

    private static class Collection<TChild>
    {
        internal static readonly Quantifier Operator = new(typeof(TChild), static (source, parameter, predicate, all) =>
        {
            Func<IEnumerable<TChild>, Func<TChild, bool>, bool> method = all ? Enumerable.All : Enumerable.Any;
            return Expression.Call(method.Method, source, Expression.Lambda<Func<TChild, bool>>(predicate, parameter));
        });
    }

    public static Filter<T> RawSql<T>(this Filter<T> filter,
        [StringSyntax(StringSyntaxAttribute.CompositeFormat)] string fragment, params ReadOnlySpan<object?> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragment);
        return filter.Append(new(PredicateKind.Raw, slots: values.Length, fragment: fragment), ParameterBag.Copy(values), false);
    }

    private static Filter<T> Compare<T, TValue>(Filter<T> filter, FieldRef<T, TValue> field, TValue value, PredicateKind op, bool or)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (value is null)
        {
            var check = op switch
            {
                PredicateKind.Equal => PredicateKind.IsNull,
                PredicateKind.NotEqual => PredicateKind.IsNotNull,
                _ => throw new ArgumentNullException(nameof(value))
            };
            return filter.Append(field.Leaf(check), default, or);
        }
        return filter.AppendValue(field.Leaf(op), ParameterSlotValue.From(value), or);
    }

    private static bool Present<TValue>(TValue value, StringPresencePolicy policy) => value is not null && policy switch
    {
        StringPresencePolicy.IgnoreNull => true,
        StringPresencePolicy.IgnoreEmpty => value is not "",
        StringPresencePolicy.IgnoreWhiteSpace => value is not string text || !string.IsNullOrWhiteSpace(text),
        _ => throw new ArgumentOutOfRangeException(nameof(policy))
    };

    private static Filter<T> Range<T, TValue>(Filter<T> filter, FieldRef<T, TValue> field, TValue min, TValue max,
        RangeBounds bounds, InvalidRangeBehavior invalid, bool or)
    {
        ArgumentNullException.ThrowIfNull(min);
        ArgumentNullException.ThrowIfNull(max);
        if (!Enum.IsDefined(bounds)) throw new ArgumentOutOfRangeException(nameof(bounds));
        if (Comparer<TValue>.Default.Compare(min, max) > 0)
        {
            if (invalid != InvalidRangeBehavior.AlwaysFalse)
                throw new ArgumentOutOfRangeException(nameof(min), "Lower bound exceeds upper bound.");
            return or ? filter.Or(Filter.False<T>()) : filter.And(Filter.False<T>());
        }
        return filter.Append(new(PredicateKind.Range, field, 2, bounds: bounds),
            new ParameterBag(ParameterSlotValue.From(min), ParameterSlotValue.From(max)), or);
    }

    private static Filter<T> Match<T>(Filter<T> filter, FieldRef field, string value,
        StringMatchKind kind, StringMatchOptions options, bool or)
    {
        ArgumentNullException.ThrowIfNull(value);
        if ((options & ~(StringMatchOptions.TrimInput | StringMatchOptions.TrimColumn | StringMatchOptions.IgnoreCase)) != 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        if ((options & StringMatchOptions.TrimInput) != 0) value = value.Trim();
        var node = options == StringMatchOptions.Default ? field.Leaf(kind) :
            new PredicateNode(PredicateKind.String, field, 1, match: kind, options: options);
        return filter.AppendValue(node, ParameterSlotValue.From(value), or);
    }

    private static ReadOnlySpan<TValue> Required<TValue>(TValue[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values;
    }

    private static Filter<T> SetEnumerable<T, TValue>(Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue> values, bool negated, bool or)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values is TValue[] array) return Set(filter, field, array, negated, or);
        var snapshot = Materialize(values, false);
        return Set(filter, field, snapshot, negated, or, snapshot);
    }

    private static Filter<T> Set<T, TValue>(Filter<T> filter, FieldRef<T, TValue> field, ReadOnlySpan<TValue> values,
        bool negated, bool or, TValue[]? owned = null)
    {
        if (values.IsEmpty)
        {
            var constant = negated ? Filter.True<T>() : Filter.False<T>();
            return or ? filter.Or(constant) : filter.And(constant);
        }

        var count = values.Length;
        if (default(TValue) is null) count = NonNullCount(values);
        if (count == 0)
            return filter.Append(field.Leaf(negated ? PredicateKind.IsNotNull : PredicateKind.IsNull), default, or);
        var snapshot = default(TValue) is null ? Snapshot(values, owned, count) : owned ?? Copy(values);
        var node = field.Membership(negated ? PredicateKind.NotIn : PredicateKind.In, count, count != values.Length);
        return filter.AppendValue(node, ParameterSlotValue.Collection(snapshot), or);
    }

    internal static TValue[] Snapshot<TValue>(TValue[] values) => Snapshot(Required(values));

    internal static TValue[] Snapshot<TValue>(ReadOnlySpan<TValue> values) =>
        default(TValue) is null ? Snapshot(values, null, NonNullCount(values)) : Copy(values);

    private const int LargeCopyThreshold = 512;

    private static TValue[] Copy<TValue>(ReadOnlySpan<TValue> values) =>
        !RuntimeHelpers.IsReferenceOrContainsReferences<TValue>() && values.Length > LargeCopyThreshold ? CopyLarge(values) : values.ToArray();

    private static TValue[] CopyLarge<TValue>(ReadOnlySpan<TValue> values)
    {
        var copy = GC.AllocateUninitializedArray<TValue>(values.Length);
        values.CopyTo(copy);
        return copy;
    }

    internal static TValue[] Snapshot<TValue>(IEnumerable<TValue> values, out int length)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values is TValue[] array)
        {
            length = array.Length;
            return Snapshot(array);
        }
        var owned = Materialize(values);
        length = owned.Length;
        return Snapshot<TValue>(owned, owned, NonNullCount<TValue>(owned));
    }

    private static class IntegerRange
    {
        internal static readonly Type Type = Enumerable.Range(0, 1).GetType();
    }

    private static TValue[] Materialize<TValue>(IEnumerable<TValue> source, bool direct = true)
    {
        var type = source.GetType();
        if (type == typeof(List<TValue>))
        {
            var list = (List<TValue>)source;
            return direct && typeof(TValue) == typeof(int) && list.Count > LargeCopyThreshold
                ? CopyLarge<TValue>(CollectionsMarshal.AsSpan(list))
                : list.ToArray();
        }
        if (type == typeof(HashSet<TValue>) || typeof(TValue) == typeof(int) && type == IntegerRange.Type)
            return source.ToArray();
        if (source is ArraySegment<TValue> segment) return direct ? Copy<TValue>(segment.AsSpan()) : segment.AsSpan().ToArray();
        if (source is ImmutableArray<TValue> { IsDefault: false } items) return direct ? Copy(items.AsSpan()) : items.AsSpan().ToArray();
        if (source is not ICollection<TValue> collection)
            return type.Assembly == typeof(Enumerable).Assembly ? source.Select(static item => item).ToArray() : source.ToArray();
        var count = collection.Count;
        TValue[] copy = count == 0 ? [] : GC.AllocateUninitializedArray<TValue>(count);
        var i = 0;
        foreach (var item in source)
        {
            if (i == copy.Length) throw new InvalidOperationException("Collection length changed while reading values.");
            copy[i++] = item;
        }
        if (i != copy.Length) throw new InvalidOperationException("Collection length changed while reading values.");
        return copy;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int NonNullCount<TValue>(ReadOnlySpan<TValue> values)
    {
        var count = values.Length;
        if (default(TValue) is null)
            foreach (var value in values)
                if (value is null) count--;
        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TValue[] Snapshot<TValue>(ReadOnlySpan<TValue> values, TValue[]? owned, int count)
    {
        if (count == 0) return [];
        TValue[] snapshot;
        if (count == values.Length) snapshot = owned ?? values.ToArray();
        else
        {
            snapshot = new TValue[count];
            var i = 0;
            foreach (var value in values)
                if (value is not null) snapshot[i++] = value;
        }

        if (snapshot is byte[][] blobs)
            for (int i = 0; i < blobs.Length; i++) blobs[i] = (byte[])blobs[i].Clone();
        return snapshot;
    }
}
