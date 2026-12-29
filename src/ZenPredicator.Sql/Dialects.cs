using System.Text;

namespace ZenPredicator;

public enum SqlDialectKind { SqlServer, PostgreSql, Sqlite, MySql, MariaDb, Oracle }
public enum NullSemanticsMode { ClrCompatible, Relational }
public enum InExpansionStrategy { Auto, Expand, OpenJson, Array, JsonEach, TableValuedParameter }

public interface ISqlDialect
{
    SqlDialectKind Kind { get; }
    int CompatibilityLevel { get; }
    int ParameterLimit { get; }
    string QuoteIdentifier(string identifier);
}

public abstract class SqlDialect : ISqlDialect
{
    private protected SqlDialect(SqlDialectKind kind, int limit, int compatibilityLevel = 0)
    {
        Kind = kind;
        ParameterLimit = limit;
        CompatibilityLevel = compatibilityLevel;
    }

    public static SqlServerDialect SqlServer { get; } = new();
    public static PostgreSqlDialect PostgreSql { get; } = new();
    public static SqliteDialect Sqlite { get; } = new();
    public static MySqlDialect MySql { get; } = new();
    public static MariaDbDialect MariaDb { get; } = new();
    public static OracleDialect Oracle { get; } = new();
    public SqlDialectKind Kind { get; }
    public int ParameterLimit { get; }
    public int CompatibilityLevel { get; }

    internal static void Validate(string identifier, SqlDialectKind kind)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Contains('\0') || kind switch
        {
            SqlDialectKind.SqlServer => identifier.Length > 128,
            SqlDialectKind.PostgreSql => Encoding.UTF8.GetByteCount(identifier) > 63,
            SqlDialectKind.MySql or SqlDialectKind.MariaDb => identifier.Length > 64,
            SqlDialectKind.Oracle => Encoding.UTF8.GetByteCount(identifier) > 128,
            _ => false
        })
            throw new ZenPredicatorTranslationException($"Invalid identifier for {kind}.");
    }

    public string QuoteIdentifier(string identifier)
    {
        Validate(identifier, Kind);
        return Kind switch
        {
            SqlDialectKind.SqlServer => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]",
            SqlDialectKind.MySql or SqlDialectKind.MariaDb => "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`",
            _ => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
        };
    }
}

public sealed class SqlServerDialect(int compatibilityLevel = 160) : SqlDialect(SqlDialectKind.SqlServer, 2000, compatibilityLevel);
public sealed class PostgreSqlDialect() : SqlDialect(SqlDialectKind.PostgreSql, 60000);
public sealed class SqliteDialect(bool legacyParameterLimit = false) : SqlDialect(SqlDialectKind.Sqlite, legacyParameterLimit ? 999 : 32766);
public sealed class MySqlDialect() : SqlDialect(SqlDialectKind.MySql, 65535);
public sealed class MariaDbDialect() : SqlDialect(SqlDialectKind.MariaDb, 65535);
public sealed class OracleDialect() : SqlDialect(SqlDialectKind.Oracle, 65535);

public sealed record SqlServerTableParameter(string ColumnName, Action<System.Data.IDbDataParameter> Configure);

public sealed record SqlCompileOptions
{
    public EmptyFilterBehavior EmptyFilterBehavior { get; init; }
    public NullSemanticsMode NullSemantics { get; init; }
    public string? TableAlias { get; init; }
    public string ParameterPrefix { get; init; } = "@zp";
    public int StartIndex { get; init; }
    public int? ParameterLimit { get; init; }
    public InExpansionStrategy InStrategy { get; init; }
    public SqlServerTableParameter? TableParameter { get; init; }
    public bool UseCache { get; init; } = true;
    public int CacheCapacity { get; init; } = 2048;

    internal static readonly SqlCompileOptions Default = new();
}
