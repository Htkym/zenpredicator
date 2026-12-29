using System.Buffers;

namespace ZenPredicator;

public static class SqlPattern
{
    private static readonly SearchValues<char> Common = SearchValues.Create(@"\%_");
    private static readonly SearchValues<char> Server = SearchValues.Create(@"\%_[");
    private static readonly SearchValues<char> MySql = SearchValues.Create("!%_");

    public static string Escape(string value, StringMatchKind kind, SqlDialectKind dialect)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (kind == StringMatchKind.Like) return value;
        bool prefix = kind is StringMatchKind.Contains or StringMatchKind.EndsWith;
        bool suffix = kind is StringMatchKind.Contains or StringMatchKind.StartsWith;
        char escape = dialect is SqlDialectKind.MySql or SqlDialectKind.MariaDb ? '!' : '\\';
        return value.Length <= 64
            ? EscapeShort(value, prefix, suffix, escape, dialect == SqlDialectKind.SqlServer)
            : EscapeLong(value, prefix, suffix, escape, dialect);
    }

    private static string EscapeLong(string value, bool prefix, bool suffix, char escape, SqlDialectKind dialect)
    {
        var chars = dialect switch
        {
            SqlDialectKind.SqlServer => Server,
            SqlDialectKind.MySql or SqlDialectKind.MariaDb => MySql,
            _ => Common
        };
        int first = value.AsSpan().IndexOfAny(chars);
        if (first < 0)
            return prefix ? suffix ? "%" + value + "%" : "%" + value : suffix ? value + "%" : value;
        int count = value.AsSpan(first).CountAny(chars);
        return string.Create(checked(value.Length + count + (prefix ? 1 : 0) + (suffix ? 1 : 0)),
            (value, chars, prefix, suffix, escape), static (buffer, state) =>
            {
                int i = 0;
                if (state.prefix) buffer[i++] = '%';
                foreach (char c in state.value)
                {
                    if (state.chars.Contains(c)) buffer[i++] = state.escape;
                    buffer[i++] = c;
                }
                if (state.suffix) buffer[i] = '%';
            });
    }

    private static string EscapeShort(string value, bool prefix, bool suffix, char escape, bool server)
    {
        char extra = server ? '[' : escape;
        Span<char> buffer = stackalloc char[130];
        int i = 0;
        if (prefix) buffer[i++] = '%';
        foreach (var c in value)
        {
            if (c is '%' or '_' || c == escape || c == extra) buffer[i++] = escape;
            buffer[i++] = c;
        }
        if (suffix) buffer[i++] = '%';
        return new string(buffer[..i]);
    }
}
