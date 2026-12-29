using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using static ZenPredicator.PredicateKind;
using static ZenPredicator.SqlDialectKind;

namespace ZenPredicator;

internal enum Binding { Scalar, Literal, Element, Array, Json, Table }

internal readonly record struct SqlParameterTemplate(string Name, int SlotIndex, FieldRef? Field,
    ColumnMapping? Mapping, Binding Binding, int ElementIndex, StringMatchKind Match, string[]? Path);

internal sealed record CompiledSqlPlan(string Text, SqlDialect Provider, ImmutableArray<SqlParameterTemplate> Templates,
    PredicateNode Shape, long MappingVersion)
{
    internal SqlDialectKind Dialect => Provider.Kind;
}

internal readonly record struct FilterShapeKey(Type EntityType, PredicateNode Root, SqlDialectKind Dialect,
    int Compatibility, NullSemanticsMode NullSemantics, string? Alias, string Prefix, int StartIndex,
    InExpansionStrategy Strategy, long MappingVersion, object? Query, string? TableColumn);

public static class SqlCompiler
{
    internal static readonly System.Buffers.SearchValues<char> ParameterNameCharacters = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");
    private static readonly BoundedShapeCache<FilterShapeKey, CompiledSqlPlan> Shared = new();
    private static readonly WeakReference<CompiledSqlPlan>?[] Recent = new WeakReference<CompiledSqlPlan>[128];
    private static readonly ConditionalWeakTable<SqlCompileOptions, BoundedShapeCache<FilterShapeKey, CompiledSqlPlan>> Custom = new();

    private static BoundedShapeCache<FilterShapeKey, CompiledSqlPlan> Cache(SqlCompileOptions options) =>
        options.CacheCapacity == 2048 ? Shared : Custom.GetValue(options, static o => new(o.CacheCapacity));

    public static int CachedShapeCount(SqlCompileOptions? options = null) => Cache(options ?? SqlCompileOptions.Default).Count;

    public static SqlPredicateResult ToSql<TEntity>(this Filter<TEntity> filter, ISqlDialect dialect,
        SqlCompileOptions? options = null) => filter.ToSql(dialect, EntityMap<TEntity>.Generated, options);

    public static SqlPredicateResult ToSql<TEntity>(this ScopedFilter<TEntity> filter, ISqlDialect dialect,
        SqlCompileOptions? options = null) => filter.Build().ToSql(dialect, options);

    public static SqlPredicateResult ToSql<TEntity>(this ScopedFilter<TEntity> filter, ISqlDialect dialect,
        EntityMap<TEntity> map, SqlCompileOptions? options = null) => filter.Build().ToSql(dialect, map, options);

    public static SqlPredicateResult ToSql<TEntity>(this Filter<TEntity> filter, ISqlDialect dialect,
        EntityMap<TEntity> map, SqlCompileOptions? options = null) => Compile(filter, dialect, map, options, null);

    public static SqlPredicateResult ToSql<TEntity>(this QuerySpec<TEntity> query, ISqlDialect dialect,
        EntityMap<TEntity> map, SqlCompileOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Compile(query.Filter, dialect, map, options, query);
    }

    private static SqlPredicateResult Compile<TEntity>(Filter<TEntity> filter, ISqlDialect dialect,
        EntityMap<TEntity> map, SqlCompileOptions? options, QuerySpec<TEntity>? query)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(map);
        if (dialect is not SqlDialect db) throw new ZenPredicatorTranslationException("Unsupported SQL dialect.");
        var root = filter.RootNode;
        if (options is null && query is null && !filter.IsEmpty && root.Cacheable)
            return new(FindRecent(root, db, map.Version, out var hint, out var index) ?? Remember(root, db, map, hint, index),
                filter.Parameters, map, 0, 0, null);
        options ??= SqlCompileOptions.Default;
        if (filter.IsEmpty)
        {
            if (options.EmptyFilterBehavior == EmptyFilterBehavior.MatchAll)
            {
                if (query is null) return default;
                root = Filter<TEntity>.AlwaysTrue.RootNode;
            }
            else if (options.EmptyFilterBehavior == EmptyFilterBehavior.MatchNone)
                root = Filter<TEntity>.AlwaysFalse.RootNode;
            else
                throw new ZenPredicatorTranslationException("An empty filter requires an explicit match policy.");
        }
        var result = Translate(root, db, map, options, query);
        return new(result, filter.Parameters, map, query?.Skip ?? 0, query?.Take ?? 0, options.TableParameter);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static CompiledSqlPlan MembershipPlan<TEntity>(PredicateNode root, ISqlDialect dialect,
        EntityMap<TEntity> map, SqlCompileOptions? options)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (dialect is not SqlDialect db) throw new ZenPredicatorTranslationException("Unsupported SQL dialect.");
        return options is null && root.Cacheable
            ? FindRecent(root, db, map.Version, out var hint, out var index) ?? Remember(root, db, map, hint, index)
            : Translate(root, db, map, options ?? SqlCompileOptions.Default, null);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CompiledSqlPlan? FindRecent(PredicateNode root, SqlDialect db, long version,
        out WeakReference<CompiledSqlPlan>? hint, out int index)
    {
        index = (root.StructuralHashCode ^ (int)version ^ (int)db.Kind) & (Recent.Length - 1);
        hint = Volatile.Read(ref Recent[index]);
        return hint is not null && hint.TryGetTarget(out var plan) &&
            MatchesShape(plan, root) && plan.MappingVersion == version && ReferenceEquals(plan.Provider, db)
            ? plan : null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CompiledSqlPlan Remember<TEntity>(PredicateNode root, SqlDialect db, EntityMap<TEntity> map,
        WeakReference<CompiledSqlPlan>? hint, int index)
    {
        var plan = Translate(root, db, map, SqlCompileOptions.Default, null);
        if (MatchesShape(plan, root) && ReferenceEquals(plan.Provider, db))
        {
            if (hint is null) Volatile.Write(ref Recent[index], new(plan));
            else hint.SetTarget(plan);
        }
        return plan;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesShape(CompiledSqlPlan plan, PredicateNode root) =>
        root.ElementCount == 0 ? ReferenceEquals(plan.Shape, root) : MatchesSet(plan, root);

    private static bool MatchesSet(CompiledSqlPlan plan, PredicateNode root)
    {
        if (plan.Shape.Kind != root.Kind || !ReferenceEquals(plan.Shape.Field, root.Field) ||
            plan.Shape.ContainsNull != root.ContainsNull) return false;
        return plan.Dialect == PostgreSql || (plan.Templates.ItemRef(0).Binding == Binding.Json
            ? root.ElementCount > plan.Provider.ParameterLimit
            : plan.Shape.ElementCount == root.ElementCount);
    }

    private static CompiledSqlPlan Translate<TEntity>(PredicateNode root, SqlDialect db, EntityMap<TEntity> map,
        SqlCompileOptions options, QuerySpec<TEntity>? query)
    {
        var shape = query is null ? null : new QueryShape<TEntity>(query, db.Kind);
        var limit = Limit(db, options) - (shape?.PagingSlots ?? 0);
        var strategy = Strategy(db, options, root, limit);
        if (strategy != InExpansionStrategy.Expand && root.ExpandedCount != root.SlotCount)
            root = NormalizeSets(root);
        var key = new FilterShapeKey(typeof(TEntity), root, db.Kind, db.CompatibilityLevel, options.NullSemantics,
            options.TableAlias, options.ParameterPrefix, options.StartIndex, strategy, map.Version, shape, options.TableParameter?.ColumnName);
        return root.Cacheable && options.UseCache && shape?.Cacheable != false
            ? Cache(options).GetOrAdd(key, static (k, state) => Write(k, state.db, state.map), (db, map))
            : Write(key, db, map);
    }

    internal static int Limit(SqlDialect dialect, SqlCompileOptions options)
    {
        var limit = options.ParameterLimit ?? dialect.ParameterLimit;
        if (limit <= 0 || limit > (dialect.Kind switch
        {
            SqlServer => 2100,
            Sqlite => 32766,
            _ => 65535
        })) throw new ZenPredicatorTranslationException("Invalid parameter limit for the dialect.");
        return limit;
    }

    private static PredicateNode NormalizeSets(PredicateNode node)
    {
        if (node.ExpandedCount == node.SlotCount) return node;
        if (node.Kind is In or NotIn)
            return node.Field!.Membership(node.Kind, 1, node.ContainsNull);
        return new(node.Kind, node.Field, left: NormalizeSets(node.Left!),
            right: node.Right is null ? null : NormalizeSets(node.Right), quantifier: node.Quantifier);
    }

    private static InExpansionStrategy Strategy(SqlDialect db, SqlCompileOptions options, PredicateNode root, int limit)
    {
        var strategy = options.InStrategy;
        if (strategy == InExpansionStrategy.Auto)
            strategy = db.Kind switch
            {
                PostgreSql => InExpansionStrategy.Array,
                SqlServer when root.ExpandedCount > limit => InExpansionStrategy.OpenJson,
                Sqlite when root.ExpandedCount > limit => InExpansionStrategy.JsonEach,
                _ => InExpansionStrategy.Expand
            };
        if (root.SlotCount > limit || strategy == InExpansionStrategy.Expand && root.ExpandedCount > limit)
            throw new ZenPredicatorTranslationException("The query exceeds the parameter limit.");
        if (strategy switch
        {
            InExpansionStrategy.OpenJson => db.Kind != SqlServer || db.CompatibilityLevel < 130,
            InExpansionStrategy.Array => db.Kind != PostgreSql,
            InExpansionStrategy.JsonEach => db.Kind != Sqlite,
            InExpansionStrategy.TableValuedParameter => db.Kind != SqlServer || options.TableParameter?.Configure is null,
            InExpansionStrategy.Expand => false,
            _ => true
        }) throw new ZenPredicatorTranslationException("The dialect does not support this collection strategy.");
        return strategy;
    }

    private static CompiledSqlPlan Write<TEntity>(FilterShapeKey key, SqlDialect db, EntityMap<TEntity> map)
    {
        ValidateOptions(key);
        var query = key.Query as QueryShape<TEntity>;
        int parameterCount = key.Root.ExpandedCount + (query?.PagingSlots ?? 0);
        var writer = new SqlWriter(key, db, map, parameterCount, stackalloc char[256]);
        try
        {
            if (query is not null) writer.Query(query, map);
            else writer.Visit(key.Root, 0);
            return writer.Finish();
        }
        finally
        {
            writer.Dispose();
        }
    }

    internal static void ValidateOptions(FilterShapeKey key)
    {
        if (!Enum.IsDefined(key.NullSemantics) || key.StartIndex < 0 ||
            key.Prefix is not { Length: >= 2 and <= 100 } || key.Prefix[0] != '@' ||
            !char.IsAsciiLetter(key.Prefix[1]) ||
            key.Prefix.AsSpan(2).ContainsAnyExcept(ParameterNameCharacters))
            throw new ZenPredicatorTranslationException("Invalid parameter prefix, starting index or null semantics.");
    }
}

internal ref partial struct SqlWriter
{
    private ValueStringBuilder _sql;
    private readonly FilterShapeKey _key;
    private readonly SqlDialect _db;
    private IColumnMap _map;
    private string[]? _path;
    private readonly SqlParameterTemplate[] _parameters;
    private int _written;
    private readonly string _prefix;
    private string? _alias;
    private readonly bool _clr;

    public SqlWriter(FilterShapeKey key, SqlDialect db, IColumnMap map, int parameterCount, Span<char> buffer)
    {
        _sql = new(buffer);
        _key = key;
        _db = db;
        _map = map;
        _alias = key.Alias is null ? null : db.QuoteIdentifier(key.Alias) + ".";
        _clr = key.NullSemantics == NullSemanticsMode.ClrCompatible;
        _parameters = parameterCount == 0 ? [] : new SqlParameterTemplate[parameterCount];
        _prefix = db.Kind == Oracle ? string.Concat(":", key.Prefix.AsSpan(1)) : key.Prefix;
    }

    public CompiledSqlPlan Finish()
    {
        if (_written != _parameters.Length)
            throw new ZenPredicatorTranslationException("The generated SQL parameter count does not match the plan.");
        var templates = System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(_parameters);
        return new(_sql.ToString(), _db, templates, _key.Root, _key.MappingVersion);
    }
    public void Dispose() => _sql.Dispose();

    private string Parameter(int slot, PredicateNode? node = null, ColumnMapping? mapping = null,
        Binding binding = Binding.Scalar, int index = -1)
    {
        int number = checked(_key.StartIndex + _written);
        string name = ParameterBinding.Name(_prefix, number);
        _parameters[_written++] = new(name, slot, node?.Field,
            mapping?.ValueConverter is null ? mapping : null, binding, index, node?.Match ?? default, _path);
        return name;
    }

    private void Constant(bool value) => _sql.Append(_db.Kind == PostgreSql
        ? value ? "TRUE" : "FALSE"
        : value ? "1 = 1" : "1 = 0");

    public void Visit(PredicateNode node, int slot, bool negate = false, bool parentAnd = false)
    {
        switch (node.Kind)
        {
            case True:
            case False:
                Constant((node.Kind == True) != negate);
                return;
            case Not:
                Visit(node.Left!, slot, !negate, parentAnd);
                return;
            case Group:
                _sql.Append('(');
                Visit(node.Left!, slot, negate);
                _sql.Append(')');
                return;
            case And:
            case Or:
                bool and = (node.Kind == And) != negate;
                bool wrap = parentAnd && !and;
                if (wrap) _sql.Append('(');
                Visit(node.Left!, slot, negate, and);
                _sql.Append(and ? " AND " : " OR ");
                Visit(node.Right!, slot + node.Left!.SlotCount, negate, and);
                if (wrap) _sql.Append(')');
                return;
            case PredicateKind.Any:
            case PredicateKind.All:
                Exists(node, slot, negate);
                return;
            case Raw:
                RawFragment(node, slot, negate);
                return;
            default:
                Leaf(node, slot, negate);
                return;
        }
    }

    private void Exists(PredicateNode node, int slot, bool negate)
    {
        var outer = _map;
        var path = _path;
        var alias = _alias;
        var property = node.Field!.PropertyPath;
        var relation = outer.Collection(property);
        var principal = outer.GetColumn(relation.Principal);
        var foreign = relation.Target.GetColumn(relation.Foreign);
        var table = relation.Target.TableName ?? throw new ZenPredicatorTranslationException("Missing child table name.");
        var parent = alias ?? _db.QuoteIdentifier(outer.TableName ??
            throw new ZenPredicatorTranslationException("Provide the parent alias or table name.")) + ".";
        _path = [.. path ?? [], property];
        _map = relation.Target;
        var inner = _db.QuoteIdentifier("zp_child" + _path.Length.ToString(CultureInfo.InvariantCulture));
        if (parent.Equals(inner + ".", StringComparison.OrdinalIgnoreCase))
            throw new ZenPredicatorTranslationException("The table alias conflicts with a child alias.");
        _alias = inner + ".";
        bool all = node.Kind == PredicateKind.All;
        if (negate != all) _sql.Append("NOT ");
        _sql.Append("EXISTS (SELECT 1 FROM ");
        if (_map.Schema is not null)
        {
            _sql.Append(_db.QuoteIdentifier(_map.Schema));
            _sql.Append('.');
        }
        _sql.Append(_db.QuoteIdentifier(table));
        _sql.Append(' ');
        _sql.Append(inner);
        _sql.Append(" WHERE ");
        _sql.Append(_alias);
        _sql.Append(_db.QuoteIdentifier(foreign.ColumnName));
        _sql.Append(" = ");
        _sql.Append(parent);
        _sql.Append(_db.QuoteIdentifier(principal.ColumnName));
        _sql.Append(" AND ");
        Visit(node.Left!, slot, all, true);
        _sql.Append(')');
        _alias = alias;
        _path = path;
        _map = outer;
    }

    private void Leaf(PredicateNode node, int slot, bool negate)
    {
        var mapping = _map.Resolve(node.Field!);
        var col = _alias + _db.QuoteIdentifier(mapping.ColumnName);
        bool nullable = mapping.IsNullable && _clr;
        switch (node.Kind)
        {
            case IsNull:
            case IsNotNull:
                _sql.Append(col);
                _sql.Append((node.Kind == IsNull) != negate ? " IS NULL" : " IS NOT NULL");
                return;
            case Equal:
            case NotEqual:
                bool ne = (node.Kind == NotEqual) != negate;
                bool distinct = ne && nullable && (_db.Kind is PostgreSql or Sqlite ||
                    _db.Kind == SqlServer && _db.CompatibilityLevel >= 160);
                bool extra = ne && nullable && !distinct;
                if (extra) _sql.Append('(');
                _sql.Append(col);
                _sql.Append(!ne ? " = " : !distinct ? " <> " : _db.Kind == Sqlite ? " IS NOT " : " IS DISTINCT FROM ");
                _sql.Append(Parameter(slot, node, mapping));
                if (extra) AddNull(col);
                return;
            case In:
            case NotIn:
                Set(node, slot, mapping, col, (node.Kind == NotIn) != negate, nullable);
                return;
        }

        bool compensate = negate && nullable;
        if (compensate) _sql.Append('(');
        switch (node.Kind)
        {
            case PredicateKind.Range:
                _sql.Append('(');
                Compare(node, slot, mapping, col, node.Bounds is RangeBounds.Inclusive or RangeBounds.LowerInclusive
                    ? negate ? " < " : " >= " : negate ? " <= " : " > ");
                _sql.Append(negate ? " OR " : " AND ");
                Compare(node, slot + 1, mapping, col, node.Bounds is RangeBounds.Inclusive or RangeBounds.UpperInclusive
                    ? negate ? " > " : " <= " : negate ? " >= " : " < ");
                _sql.Append(')');
                break;
            case PredicateKind.String:
                Match(node, slot, mapping, col, negate);
                break;
            default:
                Compare(node, slot, mapping, col, node.Kind switch
                {
                    Greater => negate ? " <= " : " > ",
                    GreaterOrEqual => negate ? " < " : " >= ",
                    Less => negate ? " >= " : " < ",
                    LessOrEqual => negate ? " > " : " <= ",
                    _ => throw new ZenPredicatorTranslationException("Unknown predicate.")
                });
                break;
        }
        if (compensate) AddNull(col);
    }

    private readonly bool SqliteDecimal(FieldRef field, ColumnMapping mapping)
    {
        if (_db.Kind != Sqlite || mapping.ValueConverter is not null) return false;
        var type = Nullable.GetUnderlyingType(field.ValueType) ?? field.ValueType;
        if (type == typeof(DateTimeOffset) || type == typeof(TimeSpan) || type == typeof(ulong))
            throw new ZenPredicatorTranslationException($"SQLite requires a sortable value converter for {type.Name} comparisons.");
        return type == typeof(decimal);
    }

    private void Compare(PredicateNode node, int slot, ColumnMapping mapping, string column, string op)
    {
        if (SqliteDecimal(node.Field!, mapping))
        {
            _sql.Append("ef_compare(");
            _sql.Append(column);
            _sql.Append(", ");
            _sql.Append(Parameter(slot, node, mapping));
            _sql.Append(')');
            _sql.Append(op);
            _sql.Append('0');
        }
        else
        {
            _sql.Append(column);
            _sql.Append(op);
            _sql.Append(Parameter(slot, node, mapping));
        }
    }

    private void AddNull(string column)
    {
        _sql.Append(" OR ");
        _sql.Append(column);
        _sql.Append(" IS NULL)");
    }

    private void Match(PredicateNode node, int slot, ColumnMapping mapping, string column, bool negate)
    {
        bool ignore = (node.Options & StringMatchOptions.IgnoreCase) != 0;
        bool lower = ignore && _db.Kind != PostgreSql;
        bool trim = (node.Options & StringMatchOptions.TrimColumn) != 0;
        if (lower) _sql.Append("LOWER(");
        if (trim) _sql.Append("TRIM(");
        _sql.Append(column);
        if (trim) _sql.Append(')');
        if (lower) _sql.Append(')');
        if (negate) _sql.Append(" NOT");
        _sql.Append(ignore && !lower ? " ILIKE " : " LIKE ");
        if (lower) _sql.Append("LOWER(");
        _sql.Append(Parameter(slot, node, mapping, Binding.Literal));
        if (lower) _sql.Append(')');
        _sql.Append(_db.Kind is MySql or MariaDb ? " ESCAPE '!'" : @" ESCAPE '\'");
    }

    private void Set(PredicateNode node, int slot, ColumnMapping mapping, string column, bool negated, bool nullable)
    {
        bool nullTerm = node.ContainsNull || negated && nullable;
        if (nullTerm) _sql.Append('(');
        _sql.Append(column);
        if (_key.Strategy == InExpansionStrategy.Array)
        {
            _sql.Append(negated ? " <> ALL(" : " = ANY(");
            _sql.Append(Parameter(slot, node, mapping, Binding.Array));
        }
        else
        {
            _sql.Append(negated ? " NOT IN (" : " IN (");
            switch (_key.Strategy)
            {
                case InExpansionStrategy.TableValuedParameter:
                    _sql.Append("SELECT ");
                    _sql.Append(_db.QuoteIdentifier(_key.TableColumn!));
                    _sql.Append(" FROM ");
                    _sql.Append(Parameter(slot, node, mapping, Binding.Table));
                    break;
                case InExpansionStrategy.OpenJson:
                    _sql.Append("SELECT CAST([value] AS ");
                    _sql.Append(SqlType(mapping, node.Field!.ValueType));
                    _sql.Append(") FROM OPENJSON(");
                    _sql.Append(Parameter(slot, node, mapping, Binding.Json));
                    _sql.Append(')');
                    break;
                case InExpansionStrategy.JsonEach:
                    _sql.Append("SELECT value FROM json_each(");
                    _sql.Append(Parameter(slot, node, mapping, Binding.Json));
                    _sql.Append(')');
                    break;
                default:
                    for (int i = 0; i < node.ElementCount; i++)
                    {
                        if (i > 0) _sql.Append(", ");
                        _sql.Append(Parameter(slot, node, mapping, Binding.Element, i));
                    }
                    break;
            }
        }
        _sql.Append(')');
        if (nullTerm)
        {
            if (negated && node.ContainsNull)
            {
                _sql.Append(" AND ");
                _sql.Append(column);
                _sql.Append(" IS NOT NULL)");
            }
            else AddNull(column);
        }
    }

    private static string SqlType(ColumnMapping mapping, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        var dbType = mapping.DbType ?? ParameterBinding.Infer(type);
        return dbType switch
        {
            DbType.Int32 => "int",
            DbType.Int64 => "bigint",
            DbType.Int16 => "smallint",
            DbType.Byte => "tinyint",
            DbType.Boolean => "bit",
            DbType.Guid => "uniqueidentifier",
            DbType.Date => "date",
            DbType.DateTime or DbType.DateTime2 => "datetime2",
            DbType.DateTimeOffset => "datetimeoffset",
            DbType.Time => "time",
            DbType.Double => "float",
            DbType.Single => "real",
            DbType.Decimal => FormattableString.Invariant($"decimal({mapping.Precision ?? 38},{mapping.Scale ?? 18})"),
            DbType.String or DbType.StringFixedLength => mapping.IsAnsiString ? "varchar(max)" : "nvarchar(max)",
            DbType.AnsiString or DbType.AnsiStringFixedLength => "varchar(max)",
            _ => throw new ZenPredicatorTranslationException("OPENJSON needs a supported provider type.")
        };
    }

    private void RawFragment(PredicateNode node, int slot, bool negate)
    {
        var text = node.Fragment!;
        if (text.Contains(_prefix, StringComparison.OrdinalIgnoreCase))
            throw new ZenPredicatorTranslationException("Raw SQL conflicts with the parameter prefix.");
        _sql.Append(negate ? _clr ? "NOT (CASE WHEN (" : "NOT (" : "(");
        var names = new string?[node.SlotCount];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                int end = text.IndexOf('}', i + 1);
                if (end < 0 || !int.TryParse(text.AsSpan(i + 1, end - i - 1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int index) || (uint)index >= (uint)names.Length)
                    throw new ZenPredicatorTranslationException("Use numbered parameter placeholders in raw SQL.");
                _sql.Append(names[index] ??= Parameter(slot + index));
                i = end;
            }
            else if (text[i] == '}') throw new ZenPredicatorTranslationException("Unmatched SQL placeholder.");
            else _sql.Append(text[i]);
        }
        if (names.Contains(null)) throw new ZenPredicatorTranslationException("Unused raw SQL parameter.");
        _sql.Append(negate && _clr ? ") THEN 1 ELSE 0 END = 1)" : ")");
    }
}
