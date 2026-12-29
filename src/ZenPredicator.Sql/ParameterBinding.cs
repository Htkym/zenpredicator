using System.Buffers;
using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ZenPredicator;

internal static class ParameterBinding
{
    private static readonly string[] DefaultNames = ["@zp0", "@zp1", "@zp2", "@zp3", "@zp4", "@zp5", "@zp6", "@zp7"];
    private static readonly string[] OracleNames = [":zp0", ":zp1", ":zp2", ":zp3", ":zp4", ":zp5", ":zp6", ":zp7"];

    internal static string Name(string prefix, int index)
    {
        if (index < DefaultNames.Length)
        {
            if (prefix == "@zp") return DefaultNames[index];
            if (prefix == ":zp") return OracleNames[index];
        }
        return prefix + index.ToString(CultureInfo.InvariantCulture);
    }

    internal static DbType? Infer(Type type) => Type.GetTypeCode(type) switch
    {
        TypeCode.Int32 => DbType.Int32,
        TypeCode.Int16 => DbType.Int16,
        TypeCode.Int64 => DbType.Int64,
        TypeCode.Byte => DbType.Byte,
        TypeCode.Boolean => DbType.Boolean,
        TypeCode.Decimal => DbType.Decimal,
        TypeCode.Single => DbType.Single,
        TypeCode.Double => DbType.Double,
        TypeCode.String => DbType.String,
        TypeCode.DateTime => DbType.DateTime2,
        _ when type == typeof(Guid) => DbType.Guid,
        _ when type == typeof(DateOnly) => DbType.Date,
        _ when type == typeof(TimeOnly) => DbType.Time,
        _ when type == typeof(DateTimeOffset) => DbType.DateTimeOffset,
        _ => null
    };

    public static object? Normalize(object? value, SqlDialectKind dialect) => value switch
    {
        Enum e => Convert.ChangeType(e, e.GetTypeCode(), CultureInfo.InvariantCulture),
        DateOnly date when dialect == SqlDialectKind.Sqlite => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time when dialect == SqlDialectKind.Sqlite => time.ToString(
            time.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        _ => value
    };

    internal static ReadOnlySpan<char> BareName(string name)
    {
        var span = name.AsSpan();
        return span is ['@' or ':' or '?' or '$', var first, ..] && char.IsAsciiLetter(first) && char.IsAsciiDigit(span[^1])
            ? span[1..]
            : span.TrimStart("@:$?").Trim("'\"`");
    }

    public static void CheckName(IDataParameterCollection parameters, string name, IDataParameter? expected = null)
    {
        if (parameters.Count != 0 && (expected is null && parameters.Contains(name) ||
            ContainsAlias(parameters, BareName(name), expected)))
            throw new ZenPredicatorTranslationException($"Duplicate command parameter '{name}'.");
    }

    private static bool ContainsAlias(IDataParameterCollection parameters, ReadOnlySpan<char> name, IDataParameter? expected)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            if (parameters[i] is not IDataParameter p) continue;
            if (ReferenceEquals(p, expected)) expected = null;
            else if (BareName(p.ParameterName).Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return expected is not null;
    }

    internal static void ExpandIfNeeded(IDbDataParameter parameter, string value)
    {
        if (parameter.Size is > 0 and int size && size < value.Length) parameter.Size = -1;
    }

    public static void Set(IDbDataParameter parameter, SqlDialectKind dialect, object? value, ColumnMapping? mapping, DbType? dbType)
    {
        if (dialect == SqlDialectKind.SqlServer && (value is string ||
            value is null && dbType is DbType.AnsiString or DbType.AnsiStringFixedLength or DbType.String or DbType.StringFixedLength))
        {
            bool ansi = mapping?.IsAnsiString == true || dbType is DbType.AnsiString or DbType.AnsiStringFixedLength;
            dbType = ansi ? DbType.AnsiString : DbType.String;
            int limit = ansi ? 8000 : 4000;
            parameter.Size = (value as string)?.Length > limit ? -1 : limit;
        }
        else if (value is string s)
        {
            if (dialect == SqlDialectKind.Sqlite && dbType is DbType.Date or DbType.Time) dbType = DbType.String;
            if (mapping?.Size is > 0 and int size) parameter.Size = size >= s.Length ? size : -1;
            else ExpandIfNeeded(parameter, s);
        }
        else if (value is DateOnly) dbType = DbType.Date;
        else if (value is TimeOnly) dbType = DbType.Time;
        if (dbType.HasValue) parameter.DbType = dbType.Value;
        if (mapping?.Precision is { } precision) parameter.Precision = precision;
        if (mapping?.Scale is { } scale) parameter.Scale = scale;
        parameter.Value = value ?? DBNull.Value;
    }

    internal static Array CopyArray(Array values)
    {
        if (values.GetType() == typeof(int[]) && values.Length is > 0 and <= 512) return ((int[])values).AsSpan().ToArray();
        return values is byte[][] blobs
            ? Array.ConvertAll(blobs, static b => (byte[])b.Clone())
            : (Array)values.Clone();
    }

    internal static DataTable Table(Array values, FieldRef field, ColumnMapping mapping, string column)
    {
        var table = new DataTable { Locale = CultureInfo.InvariantCulture };
        for (int i = 0; i < values.Length; i++)
        {
            var item = field.Element(values, i, mapping.ValueConverter is null);
            if (mapping.ValueConverter is { } convert) item = convert(item is byte[] data ? data.Clone() : item);
            item = Normalize(item, SqlDialectKind.SqlServer);
            if (i == 0)
                table.Columns.Add(column, item switch
                {
                    int => typeof(int),
                    long => typeof(long),
                    short => typeof(short),
                    byte => typeof(byte),
                    string => typeof(string),
                    bool => typeof(bool),
                    Guid => typeof(Guid),
                    DateTime => typeof(DateTime),
                    decimal => typeof(decimal),
                    _ => throw new ZenPredicatorTranslationException("Unsupported SQL Server table-valued parameter type.")
                });
            table.Rows.Add(item);
        }
        return table;
    }

    private static string IntegerArray(int[] values)
    {
        var text = new ValueStringBuilder(stackalloc char[256]);
        try
        {
            text.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i != 0) text.Append(',');
                text.Append(values[i]);
            }
            text.Append(']');
            return text.ToString();
        }
        finally
        {
            text.Dispose();
        }
    }

    public static object Collection(Array values, FieldRef? field, ColumnMapping mapping, SqlDialectKind dialect,
        Binding binding, Type? elementType = null)
    {
        var convert = mapping.ValueConverter;
        object? Element(int i)
        {
            object? value = field is null ? values.GetValue(i) : field.Element(values, i, convert is null);
            return Normalize(convert is null ? value : convert(value is byte[] data ? data.Clone() : value), dialect);
        }

        if (binding == Binding.Array)
        {
            var declared = field?.ValueType ?? elementType!;
            var type = Nullable.GetUnderlyingType(declared) ?? declared;
            if (convert is null && !type.IsEnum && type != typeof(byte))
                return CopyArray(values);
            if (values.Length == 0)
                return Type.GetTypeCode(type) switch
                {
                    TypeCode.Int32 => Array.Empty<int>(),
                    TypeCode.Int64 => Array.Empty<long>(),
                    TypeCode.Int16 or TypeCode.Byte => Array.Empty<short>(),
                    _ => throw new ZenPredicatorTranslationException("Unsupported PostgreSQL array conversion.")
                };
            return Element(0) switch
            {
                int first => ConvertArray(first),
                long first => ConvertArray(first),
                short first => ConvertArray(first),
                byte first => ConvertArray((short)first, true),
                string first => ConvertArray(first),
                Guid first => ConvertArray(first),
                DateOnly first => ConvertArray(first),
                DateTime first => ConvertArray(first),
                bool first => ConvertArray(first),
                decimal first => ConvertArray(first),
                _ => throw new ZenPredicatorTranslationException("Unsupported PostgreSQL array conversion.")
            };
        }

        if (convert is null && values.GetType() == typeof(int[]))
            return IntegerArray((int[])values);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();
        for (int i = 0; i < values.Length; i++)
        {
            switch (Element(i))
            {
                case int number: writer.WriteNumberValue(number); break;
                case uint number: writer.WriteNumberValue(number); break;
                case long number: writer.WriteNumberValue(number); break;
                case short number: writer.WriteNumberValue(number); break;
                case byte number: writer.WriteNumberValue(number); break;
                case decimal number when dialect == SqlDialectKind.Sqlite:
                    writer.WriteStringValue(number.ToString("0.0###########################", CultureInfo.InvariantCulture));
                    break;
                case decimal number: writer.WriteNumberValue(number); break;
                case double number: writer.WriteNumberValue(number); break;
                case float number: writer.WriteNumberValue(number); break;
                case bool flag: writer.WriteNumberValue(flag ? 1 : 0); break;
                case string text: writer.WriteStringValue(text); break;
                case Guid id: writer.WriteStringValue(id.ToString("D").ToUpperInvariant()); break;
                case DateOnly date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
                case TimeOnly time: writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture)); break;
                case DateTime time when dialect == SqlDialectKind.Sqlite:
                    writer.WriteStringValue(time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                    break;
                case DateTime time: writer.WriteStringValue(time); break;
                case DateTimeOffset time when dialect == SqlDialectKind.Sqlite:
                    writer.WriteStringValue(time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                    break;
                case DateTimeOffset time: writer.WriteStringValue(time); break;
                default: throw new ZenPredicatorTranslationException("Unsupported JSON collection element.");
            }
        }
        writer.WriteEndArray();
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);

        T[] ConvertArray<T>(T first, bool widen = false)
        {
            var array = new T[values.Length];
            array[0] = first;
            for (int i = 1; i < array.Length; i++)
                array[i] = (T)(widen ? (object)(short)(byte)Element(i)! : Element(i)!);
            return array;
        }
    }
}
