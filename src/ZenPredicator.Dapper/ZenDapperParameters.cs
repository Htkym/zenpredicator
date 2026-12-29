using System.Data;
using Dapper;

namespace ZenPredicator;

public sealed class ZenDapperParameters(SqlPredicateResult predicate) : SqlMapper.IDynamicParameters
{
    public void AddParameters(IDbCommand command, SqlMapper.Identity? identity) => predicate.ApplyTo(command);
}

public static class DapperExtensions
{
    public static ZenDapperParameters ToDapperParameters(this SqlPredicateResult predicate) => new(predicate);
}
