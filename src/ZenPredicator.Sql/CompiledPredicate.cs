using System.Data;
using System.Linq.Expressions;

namespace ZenPredicator;

public sealed class CompiledPredicate<TEntity, TArgs>(string? sqlServer, string? postgreSql, string? sqlite,
    Func<TArgs, Expression<Func<TEntity, bool>>> expression, Action<IDbCommand, SqlDialectKind, TArgs> bind,
    string? mySql = null, string? mariaDb = null, string? oracle = null,
    int parameterCount = 0, Action<PreparedParameters, TArgs>? rebind = null)
{
    public static Func<TArgs, Expression<Func<TEntity, bool>>> CreateExpressionFactory<TFrame>(
        Func<TArgs, TFrame> snapshot, Expression<Func<TEntity, TFrame, bool>> template)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(template);
        var parameters = Expression.RuntimeVariables(template.Parameters[0]).Variables;
        var slot = template.Parameters[1];
        return args =>
        {
            var frame = ValueHolder<TFrame>.Wrap(snapshot(args));
            var body = new BindFrame(slot, frame).Visit(template.Body);
            return Expression.Lambda<Func<TEntity, bool>>(body, parameters);
        };
    }

    private sealed class BindFrame(ParameterExpression slot, Expression frame) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == slot ? frame : node;
    }

    public string GetSql(SqlDialectKind dialect) => (dialect switch
    {
        SqlDialectKind.SqlServer => sqlServer,
        SqlDialectKind.PostgreSql => postgreSql,
        SqlDialectKind.Sqlite => sqlite,
        SqlDialectKind.MySql => mySql,
        SqlDialectKind.MariaDb => mariaDb,
        SqlDialectKind.Oracle => oracle,
        _ => null
    }) ?? throw new ZenPredicatorTranslationException("This SQL dialect was not generated.");

    public Expression<Func<TEntity, bool>> ToExpression(TArgs values) => expression(values);

    internal bool HasInt32Pair => parameterCount == 2 && ReferenceEquals(rebind, GeneratedParameter.Int32Pair);

    public PreparedBinding<TArgs> Prepare(IDbCommand command, SqlDialectKind dialect)
    {
        ArgumentNullException.ThrowIfNull(command);
        _ = GetSql(dialect);
        if (rebind is null || parameterCount <= 0)
            throw new ZenPredicatorTranslationException("This plan does not support prepared binding.");
        return new(command, dialect, parameterCount, rebind);
    }

    public void ApplyTo(IDbCommand command, SqlDialectKind dialect, TArgs values)
    {
        ArgumentNullException.ThrowIfNull(command);
        _ = GetSql(dialect);
        bind(command, dialect, values);
    }
}

public static class GeneratedParameter
{
    public static Action<PreparedParameters, (int, int)> Int32Pair { get; } =
        static (parameters, values) => parameters.BindPair(values);

    public static void CheckNames(IDbCommand command, int count)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameters = command.Parameters;
        if (parameters.Count == 0) return;
        for (int i = 0; i < count; i++)
            ParameterBinding.CheckName(parameters, ParameterBinding.Name("@zp", i));
    }

    public static void Add<T>(IDbCommand command, SqlDialectKind dialect, string name, T value, DbType? dbType = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameters = command.Parameters;
        ParameterBinding.CheckName(parameters, name);
        var normalized = typeof(T) == typeof(int) ? value : Normalize(value, dialect, ref dbType);
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        if (typeof(T) == typeof(int) && !dbType.HasValue)
            parameter.Value = normalized;
        else
            ParameterBinding.Set(parameter, dialect, normalized, null, dbType);
        parameters.Add(parameter);
    }

    internal static object? Normalize<T>(T value, SqlDialectKind dialect, ref DbType? dbType)
    {
        var normalized = ParameterBinding.Normalize(ParameterSlotValue.ProviderValue(value), dialect);
        if (normalized is null) dbType ??= ParameterBinding.Infer(Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
        return normalized;
    }
}
