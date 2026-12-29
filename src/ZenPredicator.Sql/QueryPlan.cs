namespace ZenPredicator;

[AttributeUsage(AttributeTargets.Method)]
public sealed class ZenPlanAttribute : Attribute
{
    public SqlDialectFlags Dialects { get; set; } = SqlDialectFlags.All;
}

public interface IQueryPlan<TEntity, TArgs>
{
    IQueryPlan<TEntity, TArgs> Equal<T>(Func<TEntity, T> field, Func<TArgs, T> value);
    IQueryPlan<TEntity, TArgs> NotEqual<T>(Func<TEntity, T> field, Func<TArgs, T> value);
    IQueryPlan<TEntity, TArgs> Contains(Func<TEntity, string?> field, Func<TArgs, string?> value);
    IQueryPlan<TEntity, TArgs> EqualIfSpecified<T>(Func<TEntity, T> field, Func<TArgs, T?> value) where T : struct;
    IQueryPlan<TEntity, TArgs> NotEqualIfSpecified<T>(Func<TEntity, T> field, Func<TArgs, T?> value) where T : struct;
    IQueryPlan<TEntity, TArgs> ContainsIfSpecified(Func<TEntity, string?> field, Func<TArgs, string?> value);
}
