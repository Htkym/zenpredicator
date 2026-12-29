using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace ZenPredicator;

public static class QueryableExtensions
{
    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private static readonly MethodInfo Like = ((Func<DbFunctions, string?, string?, string?, bool>)DbFunctionsExtensions.Like).Method;
    private static readonly MemberExpression Functions = Expression.Property(null, typeof(EF), nameof(EF.Functions));
    private static readonly ConstantExpression Escape = Expression.Constant("\\");
    private static readonly ExpressionCompileOptions SqlServer = CreateOptions(SqlDialectKind.SqlServer);
    private static readonly ExpressionCompileOptions PostgreSql = CreateOptions(SqlDialectKind.PostgreSql);
    private static readonly ExpressionCompileOptions Sqlite = CreateOptions(SqlDialectKind.Sqlite);
    private static readonly ExpressionCompileOptions MySql = CreateOptions(SqlDialectKind.MySql);

    public static Expression<Func<TEntity, bool>> ToEfExpression<TEntity>(this Filter<TEntity> filter, SqlDialectKind? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.ToExpression(dialect switch
        {
            null or SqlDialectKind.SqlServer => SqlServer,
            SqlDialectKind.PostgreSql => PostgreSql,
            SqlDialectKind.Sqlite or SqlDialectKind.Oracle => Sqlite,
            SqlDialectKind.MySql or SqlDialectKind.MariaDb => MySql,
            _ => throw new ZenPredicatorTranslationException($"Unsupported EF dialect {dialect}.")
        });
    }

    public static IQueryable<TEntity> Apply<TEntity>(this IQueryable<TEntity> source, Filter<TEntity> filter, SqlDialectKind? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (dialect is null && source is IInfrastructure<IServiceProvider> services)
        {
            var provider = services.GetService<IDatabaseProvider>().Name;
            dialect = provider switch
            {
                NpgsqlProvider => SqlDialectKind.PostgreSql,
                "Microsoft.EntityFrameworkCore.Sqlite" => SqlDialectKind.Sqlite,
                "Microsoft.EntityFrameworkCore.SqlServer" => SqlDialectKind.SqlServer,
                "Pomelo.EntityFrameworkCore.MySql" or "MySql.EntityFrameworkCore" => SqlDialectKind.MySql,
                "Oracle.EntityFrameworkCore" => SqlDialectKind.Oracle,
                _ => throw new ZenPredicatorTranslationException($"Unsupported EF provider {provider}.")
            };
        }

        return source.Where(filter.ToEfExpression(dialect));
    }

    public static IQueryable<TEntity> Apply<TEntity>(this IQueryable<TEntity> source, ScopedFilter<TEntity> filter, SqlDialectKind? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return source.Apply(filter.Build(), dialect);
    }

    public static IQueryable<TEntity> Apply<TEntity>(this IQueryable<TEntity> source, QuerySpec<TEntity> spec, SqlDialectKind? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.SelectedFields is not null)
        {
            throw new ZenPredicatorTranslationException("Use ApplyProjection for a query with selected fields.");
        }

        return ApplyQuery(source, spec, dialect);
    }

    public static IQueryable<object?[]> ApplyProjection<TEntity>(this IQueryable<TEntity> source, QuerySpec<TEntity> spec, SqlDialectKind? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.SelectedFields is not { Count: > 0 } fields)
        {
            throw new ZenPredicatorTranslationException("Select one or more fields before calling ApplyProjection.");
        }

        var parameter = Expression.Parameter(typeof(TEntity), "x");
        var values = new Expression[fields.Count];
        for (int i = 0; i < fields.Count; i++)
        {
            values[i] = Expression.Convert(fields[i].Access(parameter), typeof(object));
        }

        var projection = Expression.Lambda<Func<TEntity, object?[]>>(Expression.NewArrayInit(typeof(object), values), parameter);
        return ApplyQuery(source, spec, dialect).Select(projection);
    }

    private static IQueryable<TEntity> ApplyQuery<TEntity>(IQueryable<TEntity> source, QuerySpec<TEntity> spec, SqlDialectKind? dialect)
    {
        var query = source.Apply(spec.Filter, dialect);
        if (spec.OrderBy.Count != 0)
        {
            var parameter = Expression.Parameter(typeof(TEntity), "x");
            for (int i = 0; i < spec.OrderBy.Count; i++)
            {
                var clause = spec.OrderBy[i];
                var key = clause.Field.Access(parameter);
                var then = i != 0;
                if (clause.Nulls != NullSortOrder.DialectDefault && (!key.Type.IsValueType || Nullable.GetUnderlyingType(key.Type) is not null))
                {
                    var isNull = Expression.Equal(key, Expression.Constant(null, key.Type));
                    query = Sort(query, parameter, isNull, then, clause.Nulls == NullSortOrder.NullsFirst);
                    then = true;
                }

                query = Sort(query, parameter, key, then, clause.Direction == SortDirection.Descending);
            }
        }

        if (spec.Skip is int skip)
        {
            query = query.Skip(skip);
        }

        return spec.Take is int take ? query.Take(take) : query;
    }

    private static IQueryable<TEntity> Sort<TEntity>(IQueryable<TEntity> source, ParameterExpression parameter, Expression key, bool then, bool descending)
    {
        var method = (then, descending) switch
        {
            (false, false) => nameof(Queryable.OrderBy),
            (false, true) => nameof(Queryable.OrderByDescending),
            (true, false) => nameof(Queryable.ThenBy),
            (true, true) => nameof(Queryable.ThenByDescending)
        };
        var call = Expression.Call(typeof(Queryable), method, [typeof(TEntity), key.Type],
            source.Expression, Expression.Quote(Expression.Lambda(key, parameter)));
        return source.Provider.CreateQuery<TEntity>(call);
    }

    private static ExpressionCompileOptions CreateOptions(SqlDialectKind dialect)
    {
        var escape = dialect == SqlDialectKind.MySql ? Expression.Constant("!") : Escape;
        return new ExpressionCompileOptions
        {
            LiteralPattern = (value, kind) => SqlPattern.Escape(value, kind, dialect),
            Like = (member, pattern) => Expression.Call(Like, Functions, member, pattern, escape),
            ILike = dialect == SqlDialectKind.PostgreSql ? CreateILike : null
        };
    }

    private static MethodCallExpression CreateILike(Expression member, Expression pattern)
    {
        var method = Npgsql.ILike
            ?? throw new ZenPredicatorTranslationException("PostgreSQL ILIKE requires the Npgsql EF Core provider.");
        return Expression.Call(method, Functions, member, pattern, Escape);
    }

    private static class Npgsql
    {
        internal static readonly MethodInfo? ILike = Type.GetType("Microsoft.EntityFrameworkCore.NpgsqlDbFunctionsExtensions, " + NpgsqlProvider)?
            .GetMethod("ILike", [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)]);
    }
}
