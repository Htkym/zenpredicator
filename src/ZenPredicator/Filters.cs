using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ZenPredicator.Sql")]

namespace ZenPredicator;

public static class Filter
{
    public static Filter<TEntity> For<TEntity>() => Filter<TEntity>.Empty;
    public static Filter<TEntity> True<TEntity>() => Filter<TEntity>.AlwaysTrue;
    public static Filter<TEntity> False<TEntity>() => Filter<TEntity>.AlwaysFalse;
}

public sealed class ScopedFilter<TEntity>
{
    public Filter<TEntity> Mandatory { get; }
    public Filter<TEntity> Optional { get; }

    private ScopedFilter(Filter<TEntity> mandatory, Filter<TEntity> optional)
    {
        ArgumentNullException.ThrowIfNull(mandatory);
        ArgumentNullException.ThrowIfNull(optional);
        if (mandatory.IsEmpty) throw new ArgumentException("Mandatory filter cannot be empty.", nameof(mandatory));
        Mandatory = mandatory;
        Optional = optional;
    }

    public static ScopedFilter<TEntity> Create(Filter<TEntity> mandatory, Filter<TEntity>? optional = null) =>
        new(mandatory, optional ?? Filter<TEntity>.Empty);

    public ScopedFilter<TEntity> WithOptional(Filter<TEntity> optional) => new(Mandatory, optional);
    public ScopedFilter<TEntity> AndMandatory(Filter<TEntity> additional) => new(Mandatory.And(additional), Optional);
    public Filter<TEntity> Build() => Optional.IsEmpty ? Mandatory : Mandatory.AndGroup(Optional);
    public Expression<Func<TEntity, bool>> ToExpression(ExpressionCompileOptions? options = null) =>
        Build().ToExpression(options);
}

public static class EntityExpressionParser
{
    private static class Fields<TEntity, TValue>
    {
        internal static readonly ConcurrentDictionary<MemberInfo, FieldRef<TEntity, TValue>> Direct = new();
        internal static readonly ConcurrentDictionary<string, FieldRef<TEntity, TValue>> Nested = new(StringComparer.Ordinal);
    }

    public static FieldRef<TEntity, TValue> Parse<TEntity, TValue>(Expression<Func<TEntity, TValue>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (selector.Body is not MemberExpression member)
            throw FieldRef<TEntity, TValue>.InvalidSelector();

        if (member.Expression == selector.Parameters[0])
            return Fields<TEntity, TValue>.Direct.GetOrAdd(member.Member,
                static (_, s) => FieldRef<TEntity, TValue>.Create(s, default(TValue) is null), selector);

        var field = FieldRef<TEntity, TValue>.Create(selector, default(TValue) is null);
        return Fields<TEntity, TValue>.Nested.GetOrAdd(field.PropertyPath, field);
    }
}
