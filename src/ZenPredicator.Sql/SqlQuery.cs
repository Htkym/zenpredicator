using static ZenPredicator.SqlDialectKind;

namespace ZenPredicator;

internal sealed class QueryShape<TEntity> : IEquatable<QueryShape<TEntity>>
{
    public IReadOnlyList<OrderClause<TEntity>> Order { get; }
    public IReadOnlyList<FieldRef>? Selected { get; }
    public bool Offset { get; }
    public bool Limit { get; }
    public bool TopZero { get; }
    public bool Cacheable { get; } = true;
    public int PagingSlots => (Offset ? 1 : 0) + (Limit ? 1 : 0);
    private readonly int _hash;

    public QueryShape(QuerySpec<TEntity> query, SqlDialectKind dialect)
    {
        Order = query.OrderBy;
        Selected = query.SelectedFields;
        TopZero = dialect == SqlServer && query.Take == 0;
        Limit = query.Take.HasValue;
        Offset = !TopZero && (query.Skip.HasValue || dialect == SqlServer && Limit);
        var hash = new HashCode();
        hash.Add(Offset);
        hash.Add(Limit);
        hash.Add(TopZero);
        for (int i = 0; i < Order.Count; i++)
        {
            Cacheable &= Order[i].Field.Cacheable;
            hash.Add(Order[i]);
        }
        if (Selected is not null)
            for (int i = 0; i < Selected.Count; i++)
            {
                Cacheable &= Selected[i].Cacheable;
                hash.Add(Selected[i]);
            }
        _hash = hash.ToHashCode();
    }

    public bool Equals(QueryShape<TEntity>? other)
    {
        if (other is null || _hash != other._hash || Offset != other.Offset || Limit != other.Limit ||
            TopZero != other.TopZero || Order.Count != other.Order.Count || Selected?.Count != other.Selected?.Count)
            return false;
        for (int i = 0; i < Order.Count; i++) if (Order[i] != other.Order[i]) return false;
        if (Selected is not null)
            for (int i = 0; i < Selected.Count; i++) if (Selected[i] != other.Selected![i]) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is QueryShape<TEntity> other && Equals(other);
    public override int GetHashCode() => _hash;
}

internal ref partial struct SqlWriter
{
    public void Query<TEntity>(QueryShape<TEntity> shape, EntityMap<TEntity> map)
    {
        if (map.TableName is null) throw new ZenPredicatorTranslationException("A query requires a table mapping.");
        if (_db.Kind == SqlServer && shape.PagingSlots != 0 && shape.Order.Count == 0)
            throw new ZenPredicatorTranslationException("SQL Server paging requires ORDER BY.");

        _sql.Append("SELECT ");
        if (shape.TopZero)
        {
            _sql.Append("TOP (");
            _sql.Append(Parameter(-2));
            _sql.Append(") ");
        }
        if (shape.Selected is { } fields)
        {
            for (int i = 0; i < fields.Count; i++)
            {
                if (i != 0) _sql.Append(", ");
                _sql.Append(_alias);
                _sql.Append(_db.QuoteIdentifier(_map.Resolve(fields[i]).ColumnName));
            }
        }
        else _sql.Append('*');
        _sql.Append(" FROM ");
        if (map.Schema is not null)
        {
            _sql.Append(_db.QuoteIdentifier(map.Schema));
            _sql.Append('.');
        }
        _sql.Append(_db.QuoteIdentifier(map.TableName));
        if (_key.Alias is not null)
        {
            _sql.Append(_db.Kind == Oracle ? " " : " AS ");
            _sql.Append(_db.QuoteIdentifier(_key.Alias));
        }
        _sql.Append(" WHERE ");
        Visit(_key.Root, 0);
        for (int i = 0; i < shape.Order.Count; i++)
        {
            var clause = shape.Order[i];
            _sql.Append(i == 0 ? " ORDER BY " : ", ");
            var mapping = _map.Resolve(clause.Field);
            var column = _alias + _db.QuoteIdentifier(mapping.ColumnName);
            bool first = clause.Nulls == NullSortOrder.NullsFirst;
            bool explicitNulls = clause.Nulls != NullSortOrder.DialectDefault;
            bool native = _db.Kind is PostgreSql or Sqlite or Oracle;
            if (explicitNulls && !native)
            {
                _sql.Append("CASE WHEN ");
                _sql.Append(column);
                _sql.Append(first ? " IS NULL THEN 0 ELSE 1 END, " : " IS NULL THEN 1 ELSE 0 END, ");
            }
            _sql.Append(column);
            if (SqliteDecimal(clause.Field, mapping)) _sql.Append(" COLLATE EF_DECIMAL");
            _sql.Append(clause.Direction == SortDirection.Ascending ? " ASC" : " DESC");
            if (explicitNulls && native) _sql.Append(first ? " NULLS FIRST" : " NULLS LAST");
        }
        if (shape.TopZero) return;
        if (_db.Kind is SqlServer or Oracle)
        {
            if (shape.Offset)
            {
                _sql.Append(" OFFSET ");
                _sql.Append(Parameter(-1));
                _sql.Append(" ROWS");
            }
            if (shape.Limit)
            {
                _sql.Append(" FETCH NEXT ");
                _sql.Append(Parameter(-2));
                _sql.Append(" ROWS ONLY");
            }
        }
        else
        {
            if (shape.Limit)
            {
                _sql.Append(" LIMIT ");
                _sql.Append(Parameter(-2));
            }
            else if (shape.Offset && _db.Kind != PostgreSql)
                _sql.Append(_db.Kind == Sqlite ? " LIMIT -1" : " LIMIT 18446744073709551615");
            if (shape.Offset)
            {
                _sql.Append(" OFFSET ");
                _sql.Append(Parameter(-1));
            }
        }
    }
}
