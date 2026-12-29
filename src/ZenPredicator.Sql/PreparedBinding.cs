using System.Data;
using System.Runtime.CompilerServices;

namespace ZenPredicator;

internal struct PreparedSlot
{
    public IDbDataParameter Parameter { readonly get; private set; }
    private string _name;
    private PreparedInteger _integer;

    public void Initialize(IDbDataParameter parameter)
    {
        Parameter = parameter;
        _name = parameter.ParameterName;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Matches<TProfile>(object? candidate)
    {
        if (!ReferenceEquals(candidate, Parameter)) return false;
        var name = Parameter.ParameterName;
        return ReferenceEquals(name, _name) || EqualName(name, _name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool EqualName(string actual, string expected) => actual == expected;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetInteger<TProfile>(int value) => _integer.Set<TProfile>(Parameter, value);
}

internal struct PreparedInteger
{
    private int _currentValue;
    private int _previousValue;
    private object? _previousBox;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<TProfile>(IDbDataParameter parameter, int value)
    {
        object? next = null;
        if (_currentValue == value)
        {
            if (parameter.Value is int current && current == value) return;
        }
        else
        {
            if (_previousValue == value)
            {
                if (_previousBox is int previous && previous == value) next = _previousBox;
                var box = parameter.Value;
                _previousBox = box is int ? box : null;
            }
            _previousValue = _currentValue;
            _currentValue = value;
        }
        parameter.Value = next ?? value;
    }
}

public sealed class PreparedBinding<TArgs>
{
    private readonly IDbCommand _command;
    private readonly PreparedSlot[] _slots;
    private readonly int _start;
    private readonly SqlDialectKind _dialect;
    private readonly Action<PreparedParameters, TArgs>? _bind;

    internal PreparedBinding(IDbCommand command, SqlDialectKind dialect, int count,
        Action<PreparedParameters, TArgs> bind)
    {
        _command = command;
        _dialect = dialect;
        if (typeof(TArgs) == typeof((int, int)) && ReferenceEquals(bind, GeneratedParameter.Int32Pair))
        {
            if (count != 2) throw new ArgumentException("An integer pair requires two parameters.", nameof(count));
        }
        else
            _bind = bind;
        var parameters = command.Parameters;
        _start = parameters.Count;
        _slots = CreateSlots(command, parameters, dialect, _start, count);
    }

    private static PreparedSlot[] CreateSlots(IDbCommand command, IDataParameterCollection parameters,
        SqlDialectKind dialect, int start, int count)
    {
        var slots = new PreparedSlot[checked(start + count)];
        for (int i = 0; i < start; i++)
        {
            if (parameters[i] is not IDbDataParameter existing)
                throw new ZenPredicatorTranslationException("Invalid parameter on this command.");
            slots[i].Initialize(existing);
        }
        var prefix = dialect == SqlDialectKind.Oracle ? ":zp" : "@zp";
        for (int i = 0; i < count; i++)
        {
            var name = ParameterBinding.Name(prefix, i);
            ParameterBinding.CheckName(parameters, name);
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            slots[start + i].Initialize(parameter);
        }
        for (int i = start; i < slots.Length; i++)
            parameters.Add(slots[i].Parameter);
        return slots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Bind(TArgs values)
    {
        var target = new PreparedParameters(_slots, _start, _dialect, _command);
        if (_bind is null)
        {
            target.BindPair(((int, int))(object)values!);
            return;
        }
        target.CheckLayout();
        _bind(target, values);
    }
}

public readonly ref struct PreparedParameters
{
    private readonly PreparedSlot[] _slots;
    private readonly int _start;
    private readonly IDbCommand _command;

    internal PreparedParameters(PreparedSlot[] slots, int start, SqlDialectKind dialect, IDbCommand command)
    {
        _slots = slots;
        _start = start;
        Dialect = dialect;
        _command = command;
    }

    private readonly struct PostgreSqlProfile { }
    private readonly struct SqliteProfile { }
    private readonly struct SqlServerProfile { }
    private readonly struct MySqlProfile { }
    private readonly struct MariaDbProfile { }
    private readonly struct OracleProfile { }
    private readonly struct DefaultProfile { }

    public SqlDialectKind Dialect { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref PreparedSlot Slot(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return ref _slots[_start + index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CheckLayout() => CheckLayout<DefaultProfile>();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckLayout<TProfile>()
    {
        var parameters = _command.Parameters;
        var slots = _slots;
        if (parameters.Count != slots.Length || !slots[0].Matches<TProfile>(parameters[0]) ||
            slots.Length > 1 && !slots[1].Matches<TProfile>(parameters[1]))
            ThrowChanged();
        if (slots.Length > 2) ValidateTail<TProfile>(parameters, slots);
    }

    private static void ValidateTail<TProfile>(IDataParameterCollection parameters, PreparedSlot[] slots)
    {
        for (int i = 2; i < slots.Length; i++)
            if (!slots[i].Matches<TProfile>(parameters[i])) ThrowChanged();
    }

    private static void ThrowChanged() =>
        throw new ZenPredicatorTranslationException("The command parameters changed after preparation.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void BindPair((int, int) values)
    {
        switch (Dialect)
        {
            case SqlDialectKind.PostgreSql: BindPair<PostgreSqlProfile>(values); break;
            case SqlDialectKind.Sqlite: BindPair<SqliteProfile>(values); break;
            case SqlDialectKind.SqlServer: BindPair<SqlServerProfile>(values); break;
            case SqlDialectKind.MySql: BindPair<MySqlProfile>(values); break;
            case SqlDialectKind.MariaDb: BindPair<MariaDbProfile>(values); break;
            default: BindPair<OracleProfile>(values); break;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BindPair<TProfile>((int, int) values)
    {
        CheckLayout<TProfile>();
        ref var first = ref Slot(0);
        ref var second = ref Slot(1);
        first.SetInteger<TProfile>(values.Item1);
        second.SetInteger<TProfile>(values.Item2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int index, int value) => Slot(index).SetInteger<DefaultProfile>(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<T>(int index, T value, DbType? dbType = null)
    {
        var parameter = Slot(index).Parameter;
        if (dbType is null)
        {
            if (typeof(T).IsPrimitive)
            {
                if (typeof(T) != typeof(float) && typeof(T) != typeof(double) &&
                    parameter.Value is T previous && EqualityComparer<T>.Default.Equals(previous, value)) return;
                parameter.Value = value;
                return;
            }
            if (typeof(T) == typeof(string) && Dialect != SqlDialectKind.SqlServer && value is string text)
            {
                ParameterBinding.ExpandIfNeeded(parameter, text);
                parameter.Value = text;
                return;
            }
        }
        var normalized = GeneratedParameter.Normalize(value, Dialect, ref dbType);
        ParameterBinding.Set(parameter, Dialect, normalized, null, dbType);
    }
}
