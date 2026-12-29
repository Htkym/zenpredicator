using System.Collections.Frozen;
using System.Data;
using System.Linq.Expressions;
using System.Text.Json;

namespace ZenPredicator;

public sealed record ColumnMapping(
    string PropertyPath,
    string ColumnName,
    DbType? DbType = null,
    int? Size = null,
    byte? Precision = null,
    byte? Scale = null,
    bool IsAnsiString = false,
    bool IsNullable = false,
    Func<object?, object?>? ValueConverter = null);

internal static class Mapping
{
    internal static long LastVersion;
}

internal sealed record CollectionMapping(string Principal, string Foreign, IColumnMap Target);

internal interface IColumnMap
{
    string? TableName { get; }
    string? Schema { get; }
    ColumnMapping GetColumn(string propertyPath);
    CollectionMapping Collection(string path);
    ColumnMapping Resolve(FieldRef field);
}

public sealed class EntityMap<TEntity> : IColumnMap
{
    private readonly FrozenDictionary<string, ColumnMapping> _columns;
    private readonly JsonNamingPolicy? _naming;
    private readonly bool _strict;
    private readonly FrozenDictionary<string, CollectionMapping>? _collections;

    CollectionMapping IColumnMap.Collection(string path) =>
        _collections?.TryGetValue(path, out var relation) == true ? relation : throw Missing(path);

    internal EntityMap(Dictionary<string, ColumnMapping> columns, string? table, string? schema, JsonNamingPolicy? naming, bool strict = false,
        Dictionary<string, CollectionMapping>? collections = null)
    {
        _columns = columns.ToFrozenDictionary(StringComparer.Ordinal);
        TableName = table;
        Schema = schema;
        _naming = naming;
        _strict = strict;
        _collections = collections?.ToFrozenDictionary(StringComparer.Ordinal);
        Version = Interlocked.Increment(ref Mapping.LastVersion);
    }

    public long Version { get; }
    public string? TableName { get; }
    public string? Schema { get; }
    public IReadOnlyDictionary<string, ColumnMapping> Columns => _columns;
    internal static readonly EntityMap<TEntity> Generated = new(new(), null, null, null);

    public ColumnMapping GetColumn(string propertyPath) => GetColumn(propertyPath.AsSpan());

    public ColumnMapping GetColumn(ReadOnlySpan<char> propertyPath) =>
        _columns.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(propertyPath, out var mapping)
            ? mapping : throw Missing(propertyPath.ToString());

    private static ZenPredicatorTranslationException Missing(string path) => new($"No column mapping for '{path}'.");

    ColumnMapping IColumnMap.Resolve(FieldRef field)
    {
        if (field.EntityType != typeof(TEntity)) throw Missing(field.PropertyPath);
        if (_columns.TryGetValue(field.PropertyPath, out var column)) return column;
        if (_strict) throw Missing(field.PropertyPath);
        var name = field.ColumnName ?? _naming?.ConvertName(field.PropertyPath) ?? throw Missing(field.PropertyPath);
        return new(field.PropertyPath, name, IsNullable: field.IsNullable);
    }
}

public sealed class EntityMapBuilder<TEntity>
{
    private readonly Dictionary<string, ColumnMapping> _columns = new(StringComparer.Ordinal);
    private string? _table;
    private string? _schema;
    private JsonNamingPolicy? _naming;
    private bool _strict;
    private Dictionary<string, CollectionMapping>? _collections;

    public EntityMapBuilder<TEntity> Collection<TChild, TKey>(
        Expression<Func<TEntity, IEnumerable<TChild>>> navigation, Expression<Func<TEntity, TKey>> principalKey,
        Expression<Func<TChild, TKey>> foreignKey, EntityMap<TChild> childMap)
    {
        ArgumentNullException.ThrowIfNull(childMap);
        var path = EntityExpressionParser.Parse(navigation).PropertyPath;
        var principal = EntityExpressionParser.Parse(principalKey).PropertyPath;
        var foreign = EntityExpressionParser.Parse(foreignKey).PropertyPath;
        (_collections ??= new(StringComparer.Ordinal))[path] = new(principal, foreign, childMap);
        return this;
    }

    public EntityMapBuilder<TEntity> RequireMappedColumns()
    {
        _strict = true;
        return this;
    }

    public EntityMapBuilder<TEntity> Table(string name, string? schema = null)
    {
        Validate(name);
        if (schema is not null) Validate(schema);
        _table = name;
        _schema = schema;
        return this;
    }

    public EntityMapBuilder<TEntity> UseSnakeCase()
    {
        _naming = JsonNamingPolicy.SnakeCaseLower;
        return this;
    }

    public EntityMapBuilder<TEntity> Column<TValue>(Expression<Func<TEntity, TValue>> selector,
        string name, DbType? dbType = null, int? size = null, byte? precision = null, byte? scale = null,
        bool isAnsi = false, bool? isNullable = null, Func<object?, object?>? valueConverter = null) =>
        Column(EntityExpressionParser.Parse(selector), name, dbType, size, precision, scale, isAnsi, isNullable, valueConverter);

    public EntityMapBuilder<TEntity> Column<TValue>(FieldRef<TEntity, TValue> field, string name,
        DbType? dbType = null, int? size = null, byte? precision = null, byte? scale = null,
        bool isAnsi = false, bool? isNullable = null, Func<object?, object?>? valueConverter = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        return Column(new ColumnMapping(field.PropertyPath, name, dbType, size, precision, scale,
            isAnsi, isNullable ?? field.IsNullable, valueConverter));
    }

    public EntityMapBuilder<TEntity> Column(ColumnMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        Validate(mapping.PropertyPath);
        Validate(mapping.ColumnName);
        _columns[mapping.PropertyPath] = mapping;
        return this;
    }

    private static void Validate(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Contains('\0'))
            throw new ZenPredicatorTranslationException("An identifier cannot be blank or contain NUL.");
    }

    public EntityMap<TEntity> Build() => new(_columns, _table, _schema, _naming, _strict, _collections);
}
