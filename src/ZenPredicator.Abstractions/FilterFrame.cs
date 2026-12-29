using System.Linq.Expressions;

namespace ZenPredicator;

public sealed partial class Filter<TEntity>
{
    private ScalarFrame? _frame;

    internal ScalarFrame? Frame => Volatile.Read(ref _frame);

    internal void Publish(ScalarFrame frame) => Interlocked.CompareExchange(ref _frame, frame, null);
}

internal sealed class ScalarFrame(BinaryExpression operation)
{
    private readonly ExpressionType _operator = operation.NodeType;
    private readonly Expression _left = operation.Left;
    private readonly Expression _right = operation.Right;

    public Expression Body() => _operator switch
    {
        ExpressionType.AndAlso => Expression.AndAlso(_left, _right),
        ExpressionType.OrElse => Expression.OrElse(_left, _right),
        _ => Expression.MakeBinary(_operator, _left, _right)
    };
}

internal class ScalarValues<T>(in ParameterBag values)
{
    public readonly T Item1 = values[0].Read<T>();
    public readonly T Item2 = values[1].Read<T>();

    private sealed class More(in ParameterBag values, int count) : ScalarValues<T>(values)
    {
        public readonly T Item3 = values[2].Read<T>();
        public readonly T Item4 = count >= 4 ? values[3].Read<T>() : default!;
        public readonly T Item5 = count >= 5 ? values[4].Read<T>() : default!;
        public readonly T Item6 = count >= 6 ? values[5].Read<T>() : default!;
        public readonly T Item7 = count >= 7 ? values[6].Read<T>() : default!;
        public readonly T Item8 = count >= 8 ? values[7].Read<T>() : default!;
    }

    private static readonly MemberExpression[] Accessors = [
        Member<ScalarValues<T>>(x => x.Item1), Member<ScalarValues<T>>(x => x.Item2),
        Member<More>(x => x.Item3), Member<More>(x => x.Item4), Member<More>(x => x.Item5),
        Member<More>(x => x.Item6), Member<More>(x => x.Item7), Member<More>(x => x.Item8)
    ];

    private static MemberExpression Member<TFrame>(Expression<Func<TFrame, T>> read) => (MemberExpression)read.Body;

    public static ConstantExpression Capture(in ParameterBag values, int count) =>
        Expression.Constant(count == 2 ? new ScalarValues<T>(values) : new More(values, count));

    public static MemberExpression Read(Expression frame, int index) => Accessors[index].Update(frame);
}
