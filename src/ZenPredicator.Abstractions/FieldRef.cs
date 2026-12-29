using System.Collections.ObjectModel;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace ZenPredicator;

internal static class ExpressionRoot<TEntity>
{
    internal static readonly ParameterExpression Parameter = Expression.Parameter(typeof(TEntity), "x");
}

public abstract class FieldRef
{
    private PredicateNode?[]? _leaves;
    private PredicateNode? _singleSet;
    private PredicateNode? _expandedSet;
    public Type EntityType { get; }
    public Type ValueType { get; }
    public string PropertyPath { get; }
    public string MemberName { get; }
    public bool IsNullable { get; }
    public int? GeneratedFieldId { get; }
    public string? ColumnName { get; }
    internal bool Cacheable { get; }

    private protected FieldRef(Type entityType, Type valueType, string propertyPath, string memberName,
        bool isNullable, int? generatedFieldId, string? columnName, bool cacheable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberName);
        EntityType = entityType;
        ValueType = valueType;
        PropertyPath = propertyPath;
        MemberName = memberName;
        IsNullable = isNullable;
        GeneratedFieldId = generatedFieldId;
        ColumnName = columnName;
        Cacheable = cacheable;
    }

    internal static BinaryExpression BinaryEqual(Expression member, Expression value) =>
        Expression.Equal(member, value, false, ((Func<byte[]?, byte[]?, bool>)SameBytes).Method);

    private static bool SameBytes(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    private protected sealed class BinaryValues(byte[][] items) : ReadOnlyCollection<byte[]>(items), ICollection<byte[]>
    {
        bool ICollection<byte[]>.Contains(byte[]? value)
        {
            for (int i = 0; i < Count; i++)
                if (SameBytes(this[i], value)) return true;
            return false;
        }
    }

    public abstract Expression Access(ParameterExpression parameter);
    internal abstract Expression Hold(ParameterSlotValue slot);
    internal abstract Expression Capture(in ParameterBag values, int count);
    internal abstract Expression Read(Expression frame, int index);
    internal abstract Expression Contains(Expression member, ParameterSlotValue slot);
    internal abstract object? Element(Array values, int index, bool provider);
    internal abstract object? ReadOnlySet(Array values);

    internal PredicateNode Leaf(PredicateKind kind) =>
        Leaf(kind - PredicateKind.Equal, kind, default);

    private const int Comparisons = PredicateKind.IsNotNull - PredicateKind.Equal + 1;

    internal PredicateNode Leaf(StringMatchKind match) =>
        Leaf(Comparisons + (int)match, PredicateKind.String, match);

    private PredicateNode Leaf(int index, PredicateKind kind, StringMatchKind match) =>
        _leaves?[index] ?? CreateLeaf(index, kind, match);

    private PredicateNode CreateLeaf(int index, PredicateKind kind, StringMatchKind match)
    {
        const int patterns = (int)StringMatchKind.Like + 1;
        var leaves = _leaves ?? Interlocked.CompareExchange(ref _leaves,
            new PredicateNode?[ValueType == typeof(string) ? Comparisons + patterns : Comparisons], null) ?? _leaves!;
        var node = new PredicateNode(kind, this, kind is PredicateKind.IsNull or PredicateKind.IsNotNull ? 0 : 1, match: match);
        return Interlocked.CompareExchange(ref leaves[index], node, null) ?? node;
    }

    internal PredicateNode Membership(PredicateKind kind, int count, bool containsNull)
    {
        ref var slot = ref (count == 1 ? ref _singleSet : ref _expandedSet);
        var node = Volatile.Read(ref slot);
        if (node is not null && node.Kind == kind && node.ElementCount == count && node.ContainsNull == containsNull)
            return node;
        node = new(kind, this, 1, count: count, containsNull: containsNull);
        Volatile.Write(ref slot, node);
        return node;
    }
}

public interface IFieldRef<TEntity, out TValue>
{
    internal FieldRef Descriptor { get; }
}

public sealed class FieldRef<TEntity, TValue> : FieldRef, IFieldRef<TEntity, TValue>
{
    FieldRef IFieldRef<TEntity, TValue>.Descriptor => this;
    private readonly Func<ParameterExpression, Expression> _accessor;

    public FieldRef(string propertyPath, string memberName, bool isNullable,
        Func<ParameterExpression, Expression> memberAccessor, int? generatedFieldId = null)
        : this(propertyPath, memberName, isNullable, memberAccessor, generatedFieldId, null, false) { }

    private FieldRef(string path, string member, bool nullable, Func<ParameterExpression, Expression> accessor,
        int? id, string? columnName, bool cacheable)
        : base(typeof(TEntity), typeof(TValue), path, member, nullable, id, columnName, cacheable) =>
        _accessor = accessor ?? throw new ArgumentNullException(nameof(accessor));

    public static FieldRef<TEntity, TValue> Create(Expression<Func<TEntity, TValue>> selector,
        bool isNullable, int? generatedFieldId = null, string? columnName = null)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var body = selector.Body;
        if (body is not MemberExpression leaf || !typeof(TValue).IsAssignableFrom(body.Type)) throw InvalidSelector();
        string path = leaf.Member.Name;
        var current = leaf.Expression;
        while (current is MemberExpression parent)
        {
            path = string.Concat(parent.Member.Name, ".", path);
            current = parent.Expression;
        }
        if (current != selector.Parameters[0]) throw InvalidSelector();
        return new(path, leaf.Member.Name, isNullable, AccessMember, generatedFieldId, columnName, true);

        MemberExpression AccessMember(ParameterExpression parameter)
        {
            var currentLeaf = Volatile.Read(ref leaf);
            var bound = ReplaceRoot(currentLeaf, parameter);
            if (!ReferenceEquals(bound, currentLeaf) && ReferenceEquals(parameter, ExpressionRoot<TEntity>.Parameter))
                Volatile.Write(ref leaf, bound);
            return bound;
        }
    }

    internal static ZenPredicatorTranslationException InvalidSelector() =>
        new("Select a property or field path rooted at the entity parameter.");

    private static MemberExpression ReplaceRoot(MemberExpression leaf, ParameterExpression parameter) =>
        leaf.Update(leaf.Expression is MemberExpression parent ? ReplaceRoot(parent, parameter) : parameter);

    public override Expression Access(ParameterExpression parameter) => _accessor(parameter);
    internal override Expression Capture(in ParameterBag values, int count) => ScalarValues<TValue>.Capture(values, count);
    internal override Expression Read(Expression frame, int index) => ScalarValues<TValue>.Read(frame, index);
    internal override Expression Hold(ParameterSlotValue slot) =>
        ValueHolder<TValue>.Wrap(typeof(TValue) == typeof(byte[]) ? (TValue)((byte[])slot.Value!).Clone() : slot.Read<TValue>());
    internal override object? Element(Array values, int index, bool provider)
    {
        var value = ((TValue[])values)[index];
        return provider ? ParameterSlotValue.ProviderValue(value) : value;
    }
    internal override object? ReadOnlySet(Array values)
    {
        var type = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
        if (type == typeof(byte) || type.IsEnum ||
            type != typeof(string) && RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
            return null;
        return new ReadOnlyValues<TValue>((TValue[])values);
    }
    internal override Expression Contains(Expression member, ParameterSlotValue slot)
    {
        var snapshot = (TValue[])((Array)slot.Value!).Clone();
        if (snapshot is byte[][] blobs)
        {
            for (int i = 0; i < blobs.Length; i++) blobs[i] = (byte[])blobs[i].Clone();
            return Expression.Call(((Func<IEnumerable<byte[]>, byte[], bool>)Enumerable.Contains).Method,
                ValueHolder<IList<byte[]>>.Wrap(new BinaryValues(blobs)), member);
        }
        return Expression.Call(((Func<IEnumerable<TValue>, TValue, bool>)Enumerable.Contains).Method,
            ValueHolder<TValue[]>.Wrap(snapshot), member);
    }
}

internal sealed class ReadOnlyValues<T>(T[] values) : ReadOnlyCollection<T>(values), System.Collections.ICollection, IParameterPrefix
{
    object System.Collections.ICollection.SyncRoot => this;
    int IParameterPrefix.SlotCount => 1;
    ParameterSlotValue IParameterPrefix.this[int index] =>
        index == 0 ? ParameterSlotValue.From(this) : throw new ArgumentOutOfRangeException(nameof(index));
}

internal sealed class ValueHolder<T>(T value)
{
    public readonly T Value = value;
    private static readonly Expression<Func<ValueHolder<T>, T>> Accessor = holder => holder.Value;

    public static MemberExpression Wrap(T value) =>
        ((MemberExpression)Accessor.Body).Update(Expression.Constant(new ValueHolder<T>(value)));
}
