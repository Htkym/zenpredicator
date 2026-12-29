using System.Linq.Expressions;

namespace ZenPredicator;

internal sealed record Quantifier(Type ElementType,
    Func<Expression, ParameterExpression, Expression, bool, Expression> Compose);

internal enum PredicateKind
{
    Empty, True, False, And, Or, Not, Group, Equal, NotEqual, Greater, GreaterOrEqual, Less,
    LessOrEqual, IsNull, IsNotNull, Range, String, In, NotIn, Raw, Any, All
}

internal sealed class PredicateNode : IEquatable<PredicateNode>
{
    private readonly record struct Composition(PredicateKind Kind, PredicateNode Left, PredicateNode? Right);
    private static readonly BoundedShapeCache<Composition, PredicateNode> Compositions = new();

    public static PredicateNode Compose(PredicateKind kind, PredicateNode left, PredicateNode? right = null) =>
        left.Cacheable && right?.Cacheable != false
            ? Compositions.GetOrAdd(new(kind, left, right), static key =>
                new(key.Kind, left: key.Left, right: key.Right))
            : new(kind, left: left, right: right);

    public PredicateKind Kind { get; }
    public FieldRef? Field { get; }
    public PredicateNode? Left { get; }
    public PredicateNode? Right { get; }
    public int SlotCount { get; }
    public int ExpandedCount { get; }
    public int ElementCount { get; }
    public bool ContainsNull { get; }
    public RangeBounds Bounds { get; }
    public StringMatchKind Match { get; }
    public StringMatchOptions Options { get; }
    public string? Fragment { get; }
    public int StructuralHashCode { get; }
    public bool Cacheable { get; }
    public Quantifier? Quantifier { get; }

    public PredicateNode(PredicateKind kind, FieldRef? field = null, int slots = 0,
        PredicateNode? left = null, PredicateNode? right = null,
        int count = 0, bool containsNull = false, RangeBounds bounds = default,
        StringMatchKind match = default, StringMatchOptions options = default, string? fragment = null,
        Quantifier? quantifier = null)
    {
        Kind = kind;
        Quantifier = quantifier;
        Field = field;
        Left = left;
        Right = right;
        SlotCount = checked(slots + (left?.SlotCount ?? 0) + (right?.SlotCount ?? 0));
        ExpandedCount = checked(Math.Max(count, slots) + (left?.ExpandedCount ?? 0) + (right?.ExpandedCount ?? 0));
        ElementCount = count;
        ContainsNull = containsNull;
        Bounds = bounds;
        Match = match;
        Options = options;
        Fragment = fragment;
        Cacheable = field?.Cacheable != false && left?.Cacheable != false && right?.Cacheable != false && fragment is null;
        StructuralHashCode = HashCode.Combine(kind, field, left, right, count, containsNull,
            ((int)bounds << 16) | ((int)match << 8) | (int)options, fragment);
    }

    public bool StructuralEquals(PredicateNode other) =>
        ReferenceEquals(this, other) || StructuralHashCode == other.StructuralHashCode &&
        Kind == other.Kind && Field == other.Field && Quantifier == other.Quantifier && ElementCount == other.ElementCount &&
        ContainsNull == other.ContainsNull && Bounds == other.Bounds && Match == other.Match &&
        Options == other.Options && Fragment == other.Fragment && SlotCount == other.SlotCount &&
        Equals(Left, other.Left) && Equals(Right, other.Right);

    public bool Equals(PredicateNode? other) => other is not null && StructuralEquals(other);
    public override bool Equals(object? obj) => obj is PredicateNode other && StructuralEquals(other);
    public override int GetHashCode() => StructuralHashCode;
}
