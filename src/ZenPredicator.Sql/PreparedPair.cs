using System.Data;
using System.Runtime.CompilerServices;

namespace ZenPredicator;

public static class PairBindingExtensions
{
    public static PreparedPair PreparePair<TEntity>(this CompiledQuery<TEntity, (int, int)> query,
        IDbCommand command, SqlDialectKind dialect)
    {
        ArgumentNullException.ThrowIfNull(query);
        var result = query.Predicate.PreparePair(command, dialect);
        command.CommandText = query.GetSql(dialect);
        return result;
    }

    public static PreparedPair PreparePair<TEntity>(this CompiledPredicate<TEntity, (int, int)> predicate,
        IDbCommand command, SqlDialectKind dialect)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(command);
        if (!predicate.HasInt32Pair || dialect is not (SqlDialectKind.Sqlite or SqlDialectKind.PostgreSql or SqlDialectKind.SqlServer) ||
            command.Parameters.Count != 0)
            return new(predicate.Prepare(command, dialect));
        _ = predicate.GetSql(dialect);
        return new(command, dialect);
    }
}

public readonly struct PreparedPair
{
    private readonly struct SqliteProfile { }
    private readonly struct PostgreSqlProfile { }
    private readonly struct SqlServerProfile { }

    private sealed class History
    {
        internal PreparedInteger First;
        internal PreparedInteger Second;
    }

    private readonly struct Slot
    {
        internal readonly IDbDataParameter Parameter;
        private readonly string _name;

        internal Slot(IDbCommand command, string name)
        {
            Parameter = command.CreateParameter();
            Parameter.ParameterName = name;
            _name = Parameter.ParameterName;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Matches<TProfile>(object? candidate) =>
            ReferenceEquals(candidate, Parameter) && Parameter.ParameterName == _name;
    }

    private readonly PreparedBinding<(int, int)>? _fallback;
    private readonly SqlDialectKind _dialect;
    private readonly IDbCommand? _command;
    private readonly History? _history;
    private readonly Slot _first;
    private readonly Slot _second;

    internal PreparedPair(PreparedBinding<(int, int)> fallback) => _fallback = fallback;

    internal PreparedPair(IDbCommand command, SqlDialectKind dialect)
    {
        _command = command;
        _dialect = dialect;
        _history = new();
        _first = new(command, "@zp0");
        _second = new(command, "@zp1");
        var parameters = command.Parameters;
        parameters.Add(_first.Parameter);
        parameters.Add(_second.Parameter);
    }

    public void Bind((int, int) args) => Bind(args.Item1, args.Item2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Bind(int first, int second)
    {
        if (_command is null)
        {
            if (_fallback is null) throw new InvalidOperationException("The binding was not initialized.");
            _fallback.Bind((first, second));
            return;
        }
        switch (_dialect)
        {
            case SqlDialectKind.Sqlite: Bind<SqliteProfile>(first, second); break;
            case SqlDialectKind.PostgreSql: Bind<PostgreSqlProfile>(first, second); break;
            default: Bind<SqlServerProfile>(first, second); break;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Bind<TProfile>(int first, int second)
    {
        var parameters = _command!.Parameters;
        if (parameters.Count != 2 || !_first.Matches<TProfile>(parameters[0]) || !_second.Matches<TProfile>(parameters[1]))
            throw new ZenPredicatorTranslationException("The command parameters changed after preparation.");
        _history!.First.Set<TProfile>(_first.Parameter, first);
        _history.Second.Set<TProfile>(_second.Parameter, second);
    }
}
