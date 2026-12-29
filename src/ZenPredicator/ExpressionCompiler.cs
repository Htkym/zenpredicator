using System.Linq.Expressions;

namespace ZenPredicator;

public sealed record ExpressionCompileOptions
{
    public EmptyFilterBehavior EmptyFilterBehavior { get; init; }
    public Func<Expression, Expression, Expression>? Like { get; init; }
    public Func<Expression, Expression, Expression>? ILike { get; init; }
    public Func<string, StringMatchKind, string>? LiteralPattern { get; init; }
    public bool UseCache { get; init; } = true;
}

public static partial class FilterExtensions
{
    public static Expression<Func<T, bool>> ToExpression<T>(this Filter<T> filter, ExpressionCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.IsEmpty)
            return options?.EmptyFilterBehavior switch
            {
                EmptyFilterBehavior.MatchAll => ExpressionCompiler<T>.All,
                EmptyFilterBehavior.MatchNone => ExpressionCompiler<T>.None,
                _ => throw new ZenPredicatorTranslationException("An empty filter requires an explicit match policy.")
            };
        return ExpressionCompiler<T>.Compile(filter, options);
    }
}

internal static class ExpressionCompiler<T>
{
    private sealed class Plan
    {
        public Plan(PredicateNode node, ParameterExpression parameter)
        {
            Node = node;
            Member = node.Field?.Access(parameter);
            ChildParameter = node.Quantifier is { } quantifier
                ? Expression.Parameter(quantifier.ElementType, "child") : parameter;
            if (node.Left is not null) Left = new(node.Left, ChildParameter);
            if (node.Right is not null) Right = new(node.Right, parameter);
            CanBind = node.Kind switch
            {
                PredicateKind.And or PredicateKind.Or => Left!.CanBind && Right!.CanBind,
                PredicateKind.Not or PredicateKind.Group => Left!.CanBind,
                PredicateKind.True or PredicateKind.False or PredicateKind.IsNull or PredicateKind.IsNotNull => true,
                PredicateKind.Equal or PredicateKind.NotEqual or PredicateKind.Greater or PredicateKind.GreaterOrEqual
                    or PredicateKind.Less or PredicateKind.LessOrEqual or PredicateKind.Range =>
                    node.Field!.ValueType.IsValueType || node.Field.ValueType == typeof(string),
                _ => false
            };
            if (!CanBind || node.SlotCount == 0) return;
            if (node.Field is not null) CommonField = node.Field;
            else if (node.Left!.SlotCount == 0) CommonField = Right?.CommonField;
            else if (node.Right is null || node.Right.SlotCount == 0 || Left!.CommonField?.ValueType == Right!.CommonField?.ValueType)
                CommonField = Left!.CommonField;
        }

        public FieldRef? CommonField { get; }
        public bool CanBind { get; }
        public PredicateNode Node { get; }
        public Expression? Member { get; }
        public ParameterExpression ChildParameter { get; }
        public Plan? Left { get; }
        public Plan? Right { get; }
    }

    private readonly struct Bindings(Plan plan, ParameterBag values)
    {
        private readonly Expression? _frame = plan.Node.SlotCount is >= 2 and <= 8
            ? plan.CommonField?.Capture(values, plan.Node.SlotCount) : null;

        public ParameterSlotValue this[int index] => values[index];

        public Expression Read(FieldRef field, int index) =>
            _frame is null ? field.Hold(values[index]) : field.Read(_frame, index);
    }

    private static readonly ParameterExpression Parameter = ExpressionRoot<T>.Parameter;
    private static readonly System.Collections.ObjectModel.ReadOnlyCollection<ParameterExpression> Parameters =
        Expression.RuntimeVariables(Parameter).Variables;
    private static readonly BoundedShapeCache<PredicateNode, Plan> Cache = new();
    internal static readonly Expression<Func<T, bool>> All = x => true;
    internal static readonly Expression<Func<T, bool>> None = x => false;

    public static Expression<Func<T, bool>> Compile(Filter<T> filter, ExpressionCompileOptions? options)
    {
        var root = filter.RootNode;
        if (root.Kind == PredicateKind.True) return All;
        if (root.Kind == PredicateKind.False) return None;
        try
        {
            bool cache = root.Cacheable && options?.UseCache != false;
            if (cache && filter.Frame is { } frame)
                return Expression.Lambda<Func<T, bool>>(frame.Body(), Parameters);
            var plan = cache
                ? Cache.GetOrAdd(root, static (node, p) => new Plan(node, p), Parameter)
                : new Plan(root, Parameter);
            var body = Build(plan, new Bindings(plan, filter.Parameters), 0, options);
            if (cache && plan.CanBind && root.SlotCount is > 0 and <= 8 && body is BinaryExpression binary)
                filter.Publish(new ScalarFrame(binary));
            return Expression.Lambda<Func<T, bool>>(body, Parameters);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException && ex is not ZenPredicatorTranslationException)
        {
            throw new ZenPredicatorTranslationException("Cannot translate this predicate into an expression.", ex);
        }
    }

    private static Expression Build(Plan plan, in Bindings values, int slot, ExpressionCompileOptions? options)
    {
        var node = plan.Node;
        var member = plan.Member!;
        switch (node.Kind)
        {
            case PredicateKind.True:
            case PredicateKind.False:
                return Expression.Constant(node.Kind == PredicateKind.True);
            case PredicateKind.And:
            case PredicateKind.Or:
                var left = Build(plan.Left!, values, slot, options);
                var right = Build(plan.Right!, values, slot + node.Left!.SlotCount, options);
                return node.Kind == PredicateKind.And ? Expression.AndAlso(left, right) : Expression.OrElse(left, right);
            case PredicateKind.Not:
                return Expression.Not(Build(plan.Left!, values, slot, options));
            case PredicateKind.Group:
                return Build(plan.Left!, values, slot, options);
            case PredicateKind.Any:
            case PredicateKind.All:
                return node.Quantifier!.Compose(member, plan.ChildParameter, Build(plan.Left!, values, slot, options),
                    node.Kind == PredicateKind.All);
            case PredicateKind.Raw:
                throw new ZenPredicatorTranslationException("Raw SQL cannot be translated into an expression.");
            case PredicateKind.IsNull:
            case PredicateKind.IsNotNull:
                return NullTest(member, node.Kind == PredicateKind.IsNull);
            case PredicateKind.Range:
                var lower = values.Read(node.Field!, slot);
                var upper = values.Read(node.Field!, slot + 1);
                return Expression.AndAlso(node.Bounds is RangeBounds.Inclusive or RangeBounds.LowerInclusive
                    ? Expression.GreaterThanOrEqual(member, lower) : Expression.GreaterThan(member, lower),
                    node.Bounds is RangeBounds.Inclusive or RangeBounds.UpperInclusive
                    ? Expression.LessThanOrEqual(member, upper) : Expression.LessThan(member, upper));
            case PredicateKind.In:
            case PredicateKind.NotIn:
                var contains = node.Field!.Contains(member, values[slot]);
                var negated = node.Kind == PredicateKind.NotIn;
                if (!node.ContainsNull) return negated ? Expression.Not(contains) : contains;
                return negated ? Expression.AndAlso(Expression.Not(contains), NullTest(member, false))
                    : Expression.OrElse(contains, NullTest(member, true));
            case PredicateKind.String:
                return StringMatch(node, member, values[slot].Read<string>(), options);
            default:
                var value = values.Read(node.Field!, slot);
                if (node.Field!.ValueType == typeof(byte[]) && node.Kind is PredicateKind.Equal or PredicateKind.NotEqual)
                {
                    var equal = FieldRef.BinaryEqual(member, value);
                    return node.Kind == PredicateKind.Equal ? equal : Expression.Not(equal);
                }
                return node.Kind switch
                {
                    PredicateKind.Equal => Expression.Equal(member, value),
                    PredicateKind.NotEqual => Expression.NotEqual(member, value),
                    PredicateKind.Greater => Expression.GreaterThan(member, value),
                    PredicateKind.GreaterOrEqual => Expression.GreaterThanOrEqual(member, value),
                    PredicateKind.Less => Expression.LessThan(member, value),
                    PredicateKind.LessOrEqual => Expression.LessThanOrEqual(member, value),
                    _ => throw new ZenPredicatorTranslationException("Unsupported expression node.")
                };
        }
    }

    private static Expression NullTest(Expression member, bool isNull)
    {
        if (member.Type.IsValueType && Nullable.GetUnderlyingType(member.Type) is null)
            return Expression.Constant(!isNull);
        var nil = Expression.Constant(null, member.Type);
        return isNull ? Expression.Equal(member, nil) : Expression.NotEqual(member, nil);
    }

    private static Expression StringMatch(PredicateNode node, Expression member, string input, ExpressionCompileOptions? options)
    {
        Expression column = member;
        if ((node.Options & StringMatchOptions.TrimColumn) != 0)
            column = Expression.Call(column, ((Func<string>)string.Empty.Trim).Method);

        bool like = node.Match == StringMatchKind.Like || options?.LiteralPattern is not null;
        bool ignoreCase = (node.Options & StringMatchOptions.IgnoreCase) != 0;
        bool ilike = ignoreCase && like && options?.ILike is not null;
        if (node.Match != StringMatchKind.Like && options?.LiteralPattern is { } escape)
            input = escape(input, node.Match);
        Expression pattern = ValueHolder<string>.Wrap(input);
        if (ignoreCase && !ilike)
        {
            var lower = ((Func<string>)string.Empty.ToLower).Method;
            column = Expression.Call(column, lower);
            pattern = Expression.Call(pattern, lower);
        }

        Expression match;
        if (like)
        {
            var hook = (ilike ? options?.ILike : options?.Like) ??
                throw new ZenPredicatorTranslationException("Like requires an EF Core translation hook.");
            match = hook(column, pattern);
        }
        else
        {
            Func<string, bool> method = node.Match switch
            {
                StringMatchKind.Contains => string.Empty.Contains,
                StringMatchKind.StartsWith => string.Empty.StartsWith,
                StringMatchKind.EndsWith => string.Empty.EndsWith,
                _ => throw new ZenPredicatorTranslationException("Unknown string operation.")
            };
            match = Expression.Call(column, method.Method, pattern);
        }
        return node.Field!.IsNullable ? Expression.AndAlso(NullTest(member, false), match) : match;
    }
}
