using System.Collections.Immutable;
using System.Linq.Expressions;

namespace ZenPredicator;

public enum SortDirection { Ascending, Descending }
public enum NullSortOrder { DialectDefault, NullsFirst, NullsLast }

public sealed record OrderClause<TEntity>(FieldRef Field, SortDirection Direction,
    NullSortOrder Nulls = NullSortOrder.DialectDefault);

public sealed class QuerySpec<TEntity>
{
    public QuerySpec(Filter<TEntity> filter) : this(filter, Array.Empty<OrderClause<TEntity>>(), null, null, null) { }
    public QuerySpec(ScopedFilter<TEntity> filter) : this(filter.Build()) { }

    private QuerySpec(Filter<TEntity> filter, IReadOnlyList<OrderClause<TEntity>> orderBy,
        int? skip, int? take, IReadOnlyList<FieldRef>? selected)
    {
        Filter = filter ?? throw new ArgumentNullException(nameof(filter));
        OrderBy = orderBy;
        Skip = skip;
        Take = take;
        SelectedFields = selected;
    }

    public Filter<TEntity> Filter { get; }
    public IReadOnlyList<OrderClause<TEntity>> OrderBy { get; }
    public int? Skip { get; }
    public int? Take { get; }
    public IReadOnlyList<FieldRef>? SelectedFields { get; }

    public Filter<TEntity> ForCount() => Filter;

    public QuerySpec<TEntity> SeekAfter<TKey>(FieldRef<TEntity, TKey> key, TKey cursor,
        SortDirection direction = SortDirection.Ascending) where TKey : notnull
    {
        CheckCursor();
        ArgumentNullException.ThrowIfNull(cursor);
        if (key.IsNullable) throw new ArgumentException("Use a non-null unique key.", nameof(key));
        return new QuerySpec<TEntity>(Filter.And(After(key, cursor, direction)))
            .OrderByField(key, direction);
    }

    public QuerySpec<TEntity> SeekAfter<TValue, TKey>(FieldRef<TEntity, TValue> field, TValue value,
        FieldRef<TEntity, TKey> key, TKey cursor, SortDirection direction = SortDirection.Ascending,
        NullSortOrder nulls = NullSortOrder.DialectDefault) where TKey : notnull
    {
        CheckCursor();
        ArgumentNullException.ThrowIfNull(cursor);
        if (key.IsNullable || key.PropertyPath == field.PropertyPath)
            throw new ArgumentException("Use a distinct non-null tie-breaker.", nameof(key));
        if (field.IsNullable && nulls == NullSortOrder.DialectDefault)
            throw new ArgumentException("Specify the position of NULLs for a nullable cursor.", nameof(nulls));

        var next = Filter<TEntity>.Empty.Equal(field, value).And(After(key, cursor, direction));
        if (value is not null) next = next.Or(After(field, value, direction));
        if (field.IsNullable)
        {
            if (value is null && nulls == NullSortOrder.NullsFirst) next = next.OrIsNotNull(field);
            if (value is not null && nulls == NullSortOrder.NullsLast) next = next.OrIsNull(field);
        }
        return new QuerySpec<TEntity>(Filter.AndGroup(next))
            .OrderByField(field, direction, nulls).OrderByField(key, direction);
    }

    private void CheckCursor()
    {
        if (OrderBy.Count != 0 || SelectedFields is not null || Skip.HasValue || Take.HasValue)
            throw new InvalidOperationException("Apply the cursor before ordering, projection and paging.");
    }

    private static Filter<TEntity> After<TValue>(FieldRef<TEntity, TValue> field, TValue cursor, SortDirection direction) =>
        direction == SortDirection.Ascending ? Filter<TEntity>.Empty.GreaterThan(field, cursor)
            : Filter<TEntity>.Empty.LessThan(field, cursor);

    public QuerySpec<TEntity> OrderByField<TValue>(Expression<Func<TEntity, TValue>> selector,
        SortDirection direction = SortDirection.Ascending, NullSortOrder nulls = NullSortOrder.DialectDefault) =>
        OrderByField(EntityExpressionParser.Parse(selector), direction, nulls);

    public QuerySpec<TEntity> OrderByField<TValue>(FieldRef<TEntity, TValue> field,
        SortDirection direction = SortDirection.Ascending, NullSortOrder nulls = NullSortOrder.DialectDefault)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!Enum.IsDefined(nulls)) throw new ArgumentOutOfRangeException(nameof(nulls));
        ImmutableArray<OrderClause<TEntity>> order = [.. OrderBy, new(field, direction, nulls)];
        return new(Filter, order, Skip, Take, SelectedFields);
    }

    public QuerySpec<TEntity> Page(int? skip = null, int? take = null)
    {
        if (skip is < 0) throw new ArgumentOutOfRangeException(nameof(skip));
        if (take is < 0) throw new ArgumentOutOfRangeException(nameof(take));
        return new(Filter, OrderBy, skip, take, SelectedFields);
    }

    public QuerySpec<TEntity> SelectFields(params ReadOnlySpan<FieldRef> fields)
    {
        if (fields.IsEmpty) throw new ArgumentException("Select at least one field.", nameof(fields));
        foreach (var field in fields)
            if (field is null || field.EntityType != typeof(TEntity))
                throw new ArgumentException("Select fields on this entity.", nameof(fields));
        return new(Filter, OrderBy, Skip, Take, ImmutableArray.Create(fields));
    }
}
