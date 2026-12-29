using System.Buffers;
using System.Collections;
using System.Data;
using System.Runtime.CompilerServices;

namespace ZenPredicator;

public readonly struct SqlPredicateResult
{
    internal SqlPredicateResult(CompiledSqlPlan plan, in ParameterBag values, IColumnMap map, int skip, int take, SqlServerTableParameter? table)
    {
        _parameters = new(plan, values, map, skip, take, table);
    }

    internal SqlPredicateResult(in ZenSqlParameterCollection parameters) => _parameters = parameters;

    public string Text => Parameters.Plan?.Text ?? string.Empty;
    public bool IsEmpty => Text.Length == 0;
    public string WhereClause => IsEmpty ? string.Empty : "WHERE " + Text;
    public string AndClause => IsEmpty ? string.Empty : "AND (" + Text + ")";
    private readonly ZenSqlParameterCollection _parameters;
    public ZenSqlParameterCollection Parameters => _parameters;
    internal string ParameterName(int index) => Parameters.Plan!.Templates[index].Name;
    public SqlPredicateResult PrepareSets() => _parameters.PrepareSets();
    public void ApplyTo(IDbCommand command) => _parameters.Apply(command, false);
    public void Rebind(IDbCommand command) => _parameters.Apply(command, true);
}

public readonly record struct ZenSqlParameter(string Name, object? Value);

public readonly struct ZenSqlParameterCollection : IReadOnlyList<ZenSqlParameter>
{
    internal readonly CompiledSqlPlan? Plan;
    private readonly ParameterBag _values;
    private readonly IColumnMap? _map;
    private readonly SqlServerTableParameter? _table;
    private readonly int _skip;
    private readonly int _take;

    internal ZenSqlParameterCollection(CompiledSqlPlan plan, in ParameterBag values, IColumnMap map, int skip, int take, SqlServerTableParameter? table)
    {
        Plan = plan;
        _values = values;
        _map = map;
        _table = table;
        _skip = skip;
        _take = take;
    }

    private ZenSqlParameterCollection(CompiledSqlPlan plan, ParameterSlotValue preparedSet)
    {
        Plan = plan;
        _values = new(preparedSet);
    }

    public int Count => Plan?.Templates.Length ?? 0;

    public ZenSqlParameter this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_map is null && index == 0 && Plan is { } prepared)
                return new(prepared.Templates.ItemRef(0).Name, _values.SingleValue);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count);
            ref readonly var template = ref Plan!.Templates.ItemRef(index);
            return new(template.Name, Read(template, out _));
        }
    }

    internal SqlPredicateResult PrepareSets()
    {
        if (_map is null) return new(this);
        var values = _values;
        ParameterSlotValue[]? copy = null;
        foreach (ref readonly var template in Plan!.Templates.AsSpan())
        {
            if (template.Binding is not (Binding.Json or Binding.Array) || template.Mapping is null ||
                _values[template.SlotIndex].Value is not Array array) continue;
            object? payload = PrepareSet(template, array, Plan.Dialect);
            if (payload is null) continue;
            var slot = ParameterSlotValue.From(payload);
            if (Plan.Shape.SlotCount == 1)
            {
                if (Plan.Templates.Length == 1 && payload is not Array)
                    return new(new ZenSqlParameterCollection(Plan, slot));
                values = new(slot);
                break;
            }
            if (copy is null)
            {
                copy = new ParameterSlotValue[Plan.Shape.SlotCount];
                _values.CopyTo(copy);
                values = new(copy);
            }
            copy[template.SlotIndex] = slot;
        }
        return new(Plan, values, _map!, _skip, _take, _table);
    }

    internal static object? PrepareSet(in SqlParameterTemplate template, Array items, SqlDialectKind dialect) =>
        template.Mapping is null ? null : template.Binding switch
        {
            Binding.Array => template.Field!.ReadOnlySet(items),
            Binding.Json => ParameterBinding.Collection(items, template.Field, template.Mapping, dialect, Binding.Json),
            _ => null
        };

    private object? Read(in SqlParameterTemplate template, out ColumnMapping? column)
    {
        column = template.Mapping;
        if (template.SlotIndex < 0) return template.SlotIndex == -1 ? _skip : _take;
        var field = template.Field;
        if (column is null && field is not null)
        {
            var map = _map!;
            if (template.Path is { } path)
                foreach (var property in path) map = map.Collection(property).Target;
            column = map.Resolve(field);
        }
        var value = _values[template.SlotIndex].Get(column?.ValueConverter is null);
        switch (template.Binding)
        {
            case Binding.Element:
                value = field!.Element((Array)value!, template.ElementIndex, column?.ValueConverter is null);
                break;
            case Binding.Table:
                var table = ParameterBinding.Table((Array)value!, field!, column!, _table!.ColumnName);
                column = null;
                return table;
            case Binding.Json:
            case Binding.Array:
                var collection = value is Array array
                    ? ParameterBinding.Collection(array, field!, column!, Plan!.Dialect, template.Binding)
                    : value;
                column = null;
                return collection;
        }
        if (value is byte[] bytes) value = bytes.Clone();
        if (column?.ValueConverter is { } convert) value = convert(value);
        if (template.Binding == Binding.Literal)
        {
            if (value is not string text) throw new ZenPredicatorTranslationException("LIKE requires a string column.");
            return SqlPattern.Escape(text, template.Match, Plan!.Dialect);
        }
        return ParameterBinding.Normalize(value, Plan!.Dialect);
    }

    internal void Apply(IDbCommand command, bool reuse)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameters = command.Parameters;
        if (Plan is null) return;
        var templates = Plan.Templates;
        if (!reuse)
        {
            if (parameters.Count != 0)
                for (int i = 0; i < templates.Length; i++)
                    ParameterBinding.CheckName(parameters, templates[i].Name);
            for (int i = 0; i < templates.Length; i++)
                Bind(templates.ItemRef(i), null, command, parameters);
        }
        else if (templates.Length == 1 && parameters.Count == 1)
        {
            ref readonly var single = ref templates.ItemRef(0);
            var target = single.Binding == Binding.Array &&
                parameters[0] is IDbDataParameter first && first.ParameterName == single.Name
                ? first
                : Resolve(parameters, single.Name);
            Bind(single, target);
        }
        else if (templates.Length == 2 && parameters.Count == 2)
        {
            ref readonly var first = ref templates.ItemRef(0);
            ref readonly var second = ref templates.ItemRef(1);
            ResolvePair(parameters, first, second, out var left, out var right);
            Bind(first, left);
            Bind(second, right);
        }
        else if (!templates.IsEmpty)
            RebindAll(parameters, templates.AsSpan());
    }

    private static void ResolvePair(IDataParameterCollection parameters, in SqlParameterTemplate first,
        in SqlParameterTemplate second, out IDbDataParameter left, out IDbDataParameter right)
    {
        if (parameters[0] is IDbDataParameter a && parameters[1] is IDbDataParameter b)
        {
            var an = a.ParameterName;
            var bn = b.ParameterName;
            if (an == first.Name && bn == second.Name)
            {
                left = a;
                right = b;
                return;
            }
            if (an == second.Name && bn == first.Name)
            {
                left = b;
                right = a;
                return;
            }
        }
        left = Resolve(parameters, first.Name);
        right = Resolve(parameters, second.Name);
    }

    private static IDbDataParameter Resolve(IDataParameterCollection parameters, string name) =>
        parameters[name] as IDbDataParameter ?? throw new ZenPredicatorTranslationException($"Missing parameter {name}.");

    [InlineArray(16)]
    private struct SmallReferences
    {
        private IDbDataParameter _first;
    }

    private void RebindAll(IDataParameterCollection parameters, ReadOnlySpan<SqlParameterTemplate> templates)
    {
        if (templates.Length <= 16 && parameters.Count == templates.Length)
        {
            SmallReferences small = default;
            for (int i = 0; i < templates.Length; i++)
            {
                if (parameters[i] is not IDbDataParameter item)
                    throw new ZenPredicatorTranslationException("Invalid parameter on this command.");
                int j = item.ParameterName == templates[i].Name ? i : templates.Length - 1 - i;
                if (item.ParameterName != templates[j].Name || small[j] is not null)
                {
                    RebindByName(parameters, templates);
                    return;
                }
                small[j] = item;
            }
            for (int i = 0; i < templates.Length; i++)
                Bind(templates[i], small[i]);
            return;
        }
        RebindLarge(parameters, templates);
    }

    private void RebindLarge(IDataParameterCollection parameters, ReadOnlySpan<SqlParameterTemplate> templates)
    {
        int count = templates.Length;
        int start = parameters.Count - count;
        if (start >= 0)
        {
            int step = parameters[start] is IDbDataParameter head && head.ParameterName == templates[0].Name ? 1 : -1;
            int offset = start + (step == 1 ? 0 : count - 1);
            int seen = 0;
            while (seen < count && parameters[offset + seen * step] is IDbDataParameter candidate &&
                candidate.ParameterName == templates[seen].Name) seen++;
            if (seen == count)
            {
                if (start > 0) CheckPrefix(parameters, start, templates);
                for (int i = 0; i < count; i++)
                    Bind(templates[i], (IDbDataParameter)parameters[offset + i * step]!);
                return;
            }
        }
        RebindByName(parameters, templates);
    }

    private static void CheckPrefix(IDataParameterCollection parameters, int start, ReadOnlySpan<SqlParameterTemplate> templates)
    {
        for (int i = 0; i < start; i++)
        {
            if (parameters[i] is not IDataParameter existing)
                throw new ZenPredicatorTranslationException("Invalid parameter on this command.");
            var name = ParameterBinding.BareName(existing.ParameterName);
            foreach (ref readonly var template in templates)
                if (name.Equals(template.Name.AsSpan(1), StringComparison.OrdinalIgnoreCase))
                    throw new ZenPredicatorTranslationException($"Duplicate command parameter '{template.Name}'.");
        }
    }

    [InlineArray(128)]
    private struct References
    {
        private IDbDataParameter _first;
    }

    private void RebindByName(IDataParameterCollection parameters, ReadOnlySpan<SqlParameterTemplate> templates)
    {
        References local = default;
        IDbDataParameter[]? buffer = null;
        Span<IDbDataParameter> resolved = templates.Length <= 128
            ? local : (buffer = ArrayPool<IDbDataParameter>.Shared.Rent(templates.Length));
        try
        {
            for (int i = 0; i < templates.Length; i++)
            {
                resolved[i] = Resolve(parameters, templates[i].Name);
                if (parameters.Count > templates.Length)
                    ParameterBinding.CheckName(parameters, templates[i].Name, resolved[i]);
            }
            for (int i = 0; i < templates.Length; i++)
                Bind(templates[i], resolved[i]);
        }
        finally
        {
            if (buffer is not null) ArrayPool<IDbDataParameter>.Shared.Return(buffer, clearArray: true);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Bind(in SqlParameterTemplate template, IDbDataParameter? parameter,
        IDbCommand? command = null, IDataParameterCollection? destination = null)
    {
        var column = template.Mapping;
        bool integer = template.Binding is Binding.Scalar or Binding.Element && template.Field?.ValueType == typeof(int) &&
            column is { ValueConverter: null, DbType: null, Precision: null, Scale: null };
        object? value;
        if (integer)
            value = template.Binding == Binding.Scalar
                ? _values[template.SlotIndex].Read<int>()
                : _values[template.SlotIndex].Read<int[]>()[template.ElementIndex];
        else if (template.Binding == Binding.Scalar && template.Field?.ValueType == typeof(string) &&
            column is { ValueConverter: null })
            value = _values[template.SlotIndex].Read<string>();
        else value = Read(template, out column);
        if (parameter is null)
        {
            parameter = command!.CreateParameter();
            parameter.ParameterName = template.Name;
        }
        if (integer)
            parameter.Value = value;
        else
            ParameterBinding.Set(parameter, Plan!.Dialect, value, column, column?.DbType);
        if (template.Binding == Binding.Table) _table!.Configure(parameter);
        destination?.Add(parameter);
    }

    public IEnumerator<ZenSqlParameter> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class SqlTemplate
{
    private const string Marker = "/*where*/";

    public static CompiledSqlTemplate Compile(string template) => new(template, MarkerIndex(template));

    public static string Apply(string template, SqlPredicateResult predicate) =>
        Render(template, MarkerIndex(template), predicate);

    private static int MarkerIndex(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        int index = template.IndexOf(Marker, StringComparison.Ordinal);
        if (index < 0 || template.AsSpan(index + Marker.Length).Contains(Marker, StringComparison.Ordinal))
            throw new ZenPredicatorTranslationException("Provide exactly one /*where*/ placeholder.");
        return index;
    }

    internal static string Render(string template, int index, in SqlPredicateResult predicate)
    {
        var remaining = template.AsSpan();
        int marker;
        while ((marker = remaining.IndexOfAny("@:$?")) >= 0)
        {
            char markerChar = remaining[marker];
            remaining = remaining[(marker + 1)..];
            if (markerChar is ':' or '@' && !remaining.IsEmpty && remaining[0] == markerChar &&
                predicate.Parameters.Plan?.Dialect == SqlDialectKind.PostgreSql)
            {
                remaining = remaining.TrimStart(markerChar);
                continue;
            }
            remaining = remaining.TrimStart("'\"`");
            int end = remaining.IndexOfAnyExcept(SqlCompiler.ParameterNameCharacters);
            var token = end < 0 ? remaining : remaining[..end];
            for (int p = 0; p < predicate.Parameters.Count; p++)
                if (token.Equals(predicate.ParameterName(p).AsSpan(1), StringComparison.OrdinalIgnoreCase))
                    throw new ZenPredicatorTranslationException("A template parameter conflicts with a predicate parameter.");
        }
        if (predicate.IsEmpty) return string.Concat(template.AsSpan(0, index), template.AsSpan(index + Marker.Length));
        const string prefix = "WHERE (";
        var text = predicate.Text;
        return string.Create(checked(template.Length - Marker.Length + prefix.Length + text.Length + 1),
            (template, index, text), static (span, state) =>
            {
                var (template, index, text) = state;
                template.AsSpan(0, index).CopyTo(span);
                prefix.AsSpan().CopyTo(span[index..]);
                text.AsSpan().CopyTo(span[(index + prefix.Length)..]);
                span[index + prefix.Length + text.Length] = ')';
                template.AsSpan(index + Marker.Length).CopyTo(span[(index + prefix.Length + text.Length + 1)..]);
            });
    }
}

public sealed class CompiledSqlTemplate
{
    private const int Capacity = 8;

    [InlineArray(Capacity)]
    private struct Entries
    {
        private Entry? _first;
    }

    private sealed class Entry(CompiledSqlPlan? plan, string text)
    {
        public readonly CompiledSqlPlan? Plan = plan;
        public readonly string Text = text;
    }

    private readonly string _template;
    private readonly int _marker;
    private Entries _entries;

    internal CompiledSqlTemplate(string template, int marker)
    {
        _template = template;
        _marker = marker;
    }

    public string Apply(in SqlPredicateResult predicate)
    {
        var plan = predicate.Parameters.Plan;
        ref var slot = ref _entries[RuntimeHelpers.GetHashCode(plan) & (Capacity - 1)];
        var entry = Volatile.Read(ref slot);
        return entry is not null && ReferenceEquals(entry.Plan, plan) ? entry.Text : Render(predicate, ref slot);
    }

    private string Render(in SqlPredicateResult predicate, ref Entry? slot)
    {
        var text = SqlTemplate.Render(_template, _marker, predicate);
        var plan = predicate.Parameters.Plan;
        if (plan?.Shape.Cacheable != false) Volatile.Write(ref slot, new Entry(plan, text));
        return text;
    }
}
