using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ZenPredicator")]
[assembly: InternalsVisibleTo("ZenPredicator.Sql")]

namespace ZenPredicator;

public readonly struct Optional<T> : IEquatable<Optional<T>>
{
    private readonly T _value;

    private Optional(T value)
    {
        _value = value;
        HasValue = true;
    }

    public bool HasValue { get; }
    public T Value => HasValue ? _value : throw new InvalidOperationException("Optional value is not specified.");
    public static Optional<T> Unspecified => default;
    public static Optional<T> Specified(T value) => new(value);
    public static implicit operator Optional<T>(T value) => new(value);

    public bool TryGetValue(out T value)
    {
        value = _value;
        return HasValue;
    }

    public bool Equals(Optional<T> other) =>
        HasValue == other.HasValue && (!HasValue || EqualityComparer<T>.Default.Equals(_value, other._value));

    public override bool Equals(object? obj) => obj is Optional<T> other && Equals(other);
    public override int GetHashCode() => HasValue ? HashCode.Combine(true, _value) : 0;
    public static bool operator ==(Optional<T> left, Optional<T> right) => left.Equals(right);
    public static bool operator !=(Optional<T> left, Optional<T> right) => !left.Equals(right);
}

public interface ISpecification<TEntity>
{
    Filter<TEntity> ToFilter();
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ZenEntityAttribute : Attribute
{
    public ZenEntityAttribute() { }
    public ZenEntityAttribute(Type entityType) => EntityType = entityType;
    public Type? EntityType { get; }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class ZenColumnAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ZenPredicateAttribute(Type entityType) : Attribute
{
    public Type EntityType { get; } = entityType;
    public SqlDialectFlags Dialects { get; set; } = SqlDialectFlags.All;
}

[Flags]
public enum SqlDialectFlags
{
    None = 0,
    SqlServer = 1,
    PostgreSql = 2,
    Sqlite = 4,
    MySql = 8,
    MariaDb = 16,
    Oracle = 32,
    All = SqlServer | PostgreSql | Sqlite | MySql | MariaDb | Oracle
}

public enum EmptyFilterBehavior { Throw, MatchAll, MatchNone }
public enum RangeBounds { Inclusive, Exclusive, LowerInclusive, UpperInclusive }
public enum InvalidRangeBehavior { AlwaysFalse, Throw }
public enum StringPresencePolicy { IgnoreNull, IgnoreEmpty, IgnoreWhiteSpace }
public enum StringMatchKind { Contains, StartsWith, EndsWith, Like }

[Flags]
public enum StringMatchOptions
{
    Default = 0,
    IgnoreCase = 1,
    TrimInput = 2,
    TrimColumn = 4
}

public sealed class ZenPredicatorTranslationException : InvalidOperationException
{
    public ZenPredicatorTranslationException() { }
    public ZenPredicatorTranslationException(string message) : base(message) { }
    public ZenPredicatorTranslationException(string message, Exception innerException) : base(message, innerException) { }
}
