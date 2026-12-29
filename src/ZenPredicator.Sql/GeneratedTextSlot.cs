using System.Data;
using System.Runtime.CompilerServices;

namespace ZenPredicator;

public readonly struct GeneratedTextSlot
{
    private readonly IDbCommand _command;
    private readonly SqlDialectKind _dialect;
    private readonly IDbDataParameter _parameter;
    private readonly string _name;

    public GeneratedTextSlot(IDbCommand command, SqlDialectKind dialect)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameters = command.Parameters;
        if (parameters.Count != 0)
            throw new ZenPredicatorTranslationException("A text slot requires an empty command.");
        _command = command;
        _dialect = dialect;
        _parameter = command.CreateParameter();
        _parameter.ParameterName = dialect == SqlDialectKind.Oracle ? ":zp0" : "@zp0";
        _name = _parameter.ParameterName;
        parameters.Add(_parameter);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CheckLayout()
    {
        if (_command is null) throw new InvalidOperationException("The binding was not initialized.");
        var parameters = _command.Parameters;
        if (parameters.Count != 1 || !ReferenceEquals(parameters[0], _parameter) || _parameter.ParameterName != _name)
            throw new ZenPredicatorTranslationException("The command parameters changed after preparation.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(string? value)
    {
        CheckLayout();
        if (value is not null && _dialect != SqlDialectKind.SqlServer)
        {
            ParameterBinding.ExpandIfNeeded(_parameter, value);
            _parameter.Value = value;
            return;
        }
        ParameterBinding.Set(_parameter, _dialect, value, null, value is null ? DbType.String : null);
    }
}
