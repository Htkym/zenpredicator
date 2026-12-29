using System.Linq.Expressions;
using static ZenPredicator.EntityExpressionParser;

namespace ZenPredicator;

public static partial class FilterExtensions
{

    public static Filter<T> Equal<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.Equal, false);

    public static Filter<T> EqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, field, value!, PredicateKind.Equal, false) : filter;

    public static Filter<T> EqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.Equal, false) : filter;

    public static Filter<T> EqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.Equal, false) : filter;

    public static Filter<T> NotEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.NotEqual, false);

    public static Filter<T> NotEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, field, value!, PredicateKind.NotEqual, false) : filter;

    public static Filter<T> NotEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.NotEqual, false) : filter;

    public static Filter<T> NotEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.NotEqual, false) : filter;

    public static Filter<T> GreaterThan<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.Greater, false);

    public static Filter<T> GreaterThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.Greater, false) : filter;

    public static Filter<T> GreaterThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.Greater, false) : filter;

    public static Filter<T> GreaterThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.Greater, false) : filter;

    public static Filter<T> GreaterThanOrEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.GreaterOrEqual, false);

    public static Filter<T> GreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.GreaterOrEqual, false) : filter;

    public static Filter<T> GreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.GreaterOrEqual, false) : filter;

    public static Filter<T> GreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.GreaterOrEqual, false) : filter;

    public static Filter<T> LessThan<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.Less, false);

    public static Filter<T> LessThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.Less, false) : filter;

    public static Filter<T> LessThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.Less, false) : filter;

    public static Filter<T> LessThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.Less, false) : filter;

    public static Filter<T> LessThanOrEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.LessOrEqual, false);

    public static Filter<T> LessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.LessOrEqual, false) : filter;

    public static Filter<T> LessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.LessOrEqual, false) : filter;

    public static Filter<T> LessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.LessOrEqual, false) : filter;

    public static Filter<T> IsNull<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field) =>
        filter.Append(field.Leaf(PredicateKind.IsNull), default, false);

    public static Filter<T> IsNotNull<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field) =>
        filter.Append(field.Leaf(PredicateKind.IsNotNull), default, false);

    public static Filter<T> Between<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue min, TValue max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        Range(filter, field, min, max, bounds, invalid, false);

    public static Filter<T> BetweenIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        min is not null && max is not null ? Range(filter, field, min, max, bounds, invalid, false) : filter;

    public static Filter<T> BetweenIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) where TValue : struct =>
        min.HasValue && max.HasValue ? Range(filter, field, min.Value, max.Value, bounds, invalid, false) : filter;

    public static Filter<T> Contains<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.Contains, options, false);

    public static Filter<T> ContainsIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.Contains, options, false) : filter;

    public static Filter<T> StartsWith<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.StartsWith, options, false);

    public static Filter<T> StartsWithIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.StartsWith, options, false) : filter;

    public static Filter<T> EndsWith<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.EndsWith, options, false);

    public static Filter<T> EndsWithIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.EndsWith, options, false) : filter;

    public static Filter<T> Like<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.Like, options, false);

    public static Filter<T> LikeIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.Like, options, false) : filter;

    public static Filter<T> In<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, false, false);

    public static Filter<T> In<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[] values) =>
        Set(filter, field, Required(values), false, false);

    public static Filter<T> In<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue> values) =>
        SetEnumerable(filter, field, values, false, false);

    public static Filter<T> InIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, false, false);

    public static Filter<T> InIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[]? values) =>
        values is null ? filter : Set(filter, field, values, false, false);

    public static Filter<T> InIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, field, values, false, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, true, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[] values) =>
        Set(filter, field, Required(values), true, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue> values) =>
        SetEnumerable(filter, field, values, true, false);

    public static Filter<T> NotInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, true, false);

    public static Filter<T> NotInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[]? values) =>
        values is null ? filter : Set(filter, field, values, true, false);

    public static Filter<T> NotInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, field, values, true, false);

    public static Filter<T> Equal<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.Equal, false);

    public static Filter<T> EqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, Parse(selector), value!, PredicateKind.Equal, false) : filter;

    public static Filter<T> EqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.Equal, false) : filter;

    public static Filter<T> EqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.Equal, false) : filter;

    public static Filter<T> NotEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.NotEqual, false);

    public static Filter<T> NotEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, Parse(selector), value!, PredicateKind.NotEqual, false) : filter;

    public static Filter<T> NotEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.NotEqual, false) : filter;

    public static Filter<T> NotEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.NotEqual, false) : filter;

    public static Filter<T> GreaterThan<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.Greater, false);

    public static Filter<T> GreaterThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.Greater, false) : filter;

    public static Filter<T> GreaterThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.Greater, false) : filter;

    public static Filter<T> GreaterThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.Greater, false) : filter;

    public static Filter<T> GreaterThanOrEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.GreaterOrEqual, false);

    public static Filter<T> GreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.GreaterOrEqual, false) : filter;

    public static Filter<T> GreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.GreaterOrEqual, false) : filter;

    public static Filter<T> GreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.GreaterOrEqual, false) : filter;

    public static Filter<T> LessThan<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.Less, false);

    public static Filter<T> LessThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.Less, false) : filter;

    public static Filter<T> LessThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.Less, false) : filter;

    public static Filter<T> LessThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.Less, false) : filter;

    public static Filter<T> LessThanOrEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.LessOrEqual, false);

    public static Filter<T> LessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.LessOrEqual, false) : filter;

    public static Filter<T> LessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.LessOrEqual, false) : filter;

    public static Filter<T> LessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.LessOrEqual, false) : filter;

    public static Filter<T> IsNull<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector) =>
        filter.Append(Parse(selector).Leaf(PredicateKind.IsNull), default, false);

    public static Filter<T> IsNotNull<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector) =>
        filter.Append(Parse(selector).Leaf(PredicateKind.IsNotNull), default, false);

    public static Filter<T> Between<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue min, TValue max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        Range(filter, Parse(selector), min, max, bounds, invalid, false);

    public static Filter<T> BetweenIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        min is not null && max is not null ? Range(filter, Parse(selector), min, max, bounds, invalid, false) : filter;

    public static Filter<T> BetweenIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) where TValue : struct =>
        min.HasValue && max.HasValue ? Range(filter, Parse(selector), min.Value, max.Value, bounds, invalid, false) : filter;

    public static Filter<T> Contains<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.Contains, options, false);

    public static Filter<T> ContainsIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.Contains, options, false) : filter;

    public static Filter<T> StartsWith<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.StartsWith, options, false);

    public static Filter<T> StartsWithIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.StartsWith, options, false) : filter;

    public static Filter<T> EndsWith<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.EndsWith, options, false);

    public static Filter<T> EndsWithIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.EndsWith, options, false) : filter;

    public static Filter<T> Like<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.Like, options, false);

    public static Filter<T> LikeIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.Like, options, false) : filter;

    public static Filter<T> In<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, false, false);

    public static Filter<T> In<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[] values) =>
        Set(filter, Parse(selector), Required(values), false, false);

    public static Filter<T> In<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue> values) =>
        SetEnumerable(filter, Parse(selector), values, false, false);

    public static Filter<T> InIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, false, false);

    public static Filter<T> InIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[]? values) =>
        values is null ? filter : Set(filter, Parse(selector), values, false, false);

    public static Filter<T> InIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, Parse(selector), values, false, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, true, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[] values) =>
        Set(filter, Parse(selector), Required(values), true, false);

    public static Filter<T> NotIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue> values) =>
        SetEnumerable(filter, Parse(selector), values, true, false);

    public static Filter<T> NotInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, true, false);

    public static Filter<T> NotInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[]? values) =>
        values is null ? filter : Set(filter, Parse(selector), values, true, false);

    public static Filter<T> NotInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, Parse(selector), values, true, false);

    public static Filter<T> OrEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.Equal, true);

    public static Filter<T> OrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, field, value!, PredicateKind.Equal, true) : filter;

    public static Filter<T> OrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.Equal, true) : filter;

    public static Filter<T> OrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.Equal, true) : filter;

    public static Filter<T> OrNotEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.NotEqual, true);

    public static Filter<T> OrNotEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, field, value!, PredicateKind.NotEqual, true) : filter;

    public static Filter<T> OrNotEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.NotEqual, true) : filter;

    public static Filter<T> OrNotEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.NotEqual, true) : filter;

    public static Filter<T> OrGreaterThan<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.Greater, true);

    public static Filter<T> OrGreaterThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.Greater, true) : filter;

    public static Filter<T> OrGreaterThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.Greater, true) : filter;

    public static Filter<T> OrGreaterThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.Greater, true) : filter;

    public static Filter<T> OrGreaterThanOrEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.GreaterOrEqual, true);

    public static Filter<T> OrGreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.GreaterOrEqual, true) : filter;

    public static Filter<T> OrGreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.GreaterOrEqual, true) : filter;

    public static Filter<T> OrGreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.GreaterOrEqual, true) : filter;

    public static Filter<T> OrLessThan<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.Less, true);

    public static Filter<T> OrLessThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.Less, true) : filter;

    public static Filter<T> OrLessThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.Less, true) : filter;

    public static Filter<T> OrLessThanIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.Less, true) : filter;

    public static Filter<T> OrLessThanOrEqual<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue value) =>
        Compare(filter, field, value, PredicateKind.LessOrEqual, true);

    public static Filter<T> OrLessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) =>
        value is not null ? Compare(filter, field, value!, PredicateKind.LessOrEqual, true) : filter;

    public static Filter<T> OrLessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, field, value.Value, PredicateKind.LessOrEqual, true) : filter;

    public static Filter<T> OrLessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, field, specified, PredicateKind.LessOrEqual, true) : filter;

    public static Filter<T> OrIsNull<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field) =>
        filter.Append(field.Leaf(PredicateKind.IsNull), default, true);

    public static Filter<T> OrIsNotNull<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field) =>
        filter.Append(field.Leaf(PredicateKind.IsNotNull), default, true);

    public static Filter<T> OrBetween<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue min, TValue max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        Range(filter, field, min, max, bounds, invalid, true);

    public static Filter<T> OrBetweenIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        min is not null && max is not null ? Range(filter, field, min, max, bounds, invalid, true) : filter;

    public static Filter<T> OrBetweenIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) where TValue : struct =>
        min.HasValue && max.HasValue ? Range(filter, field, min.Value, max.Value, bounds, invalid, true) : filter;

    public static Filter<T> OrContains<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.Contains, options, true);

    public static Filter<T> OrContainsIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.Contains, options, true) : filter;

    public static Filter<T> OrStartsWith<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.StartsWith, options, true);

    public static Filter<T> OrStartsWithIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.StartsWith, options, true) : filter;

    public static Filter<T> OrEndsWith<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.EndsWith, options, true);

    public static Filter<T> OrEndsWithIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.EndsWith, options, true) : filter;

    public static Filter<T> OrLike<T>(this Filter<T> filter, IFieldRef<T, string?> field, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, field.Descriptor, value, StringMatchKind.Like, options, true);

    public static Filter<T> OrLikeIfSpecified<T>(this Filter<T> filter, IFieldRef<T, string?> field, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, field.Descriptor, value!, StringMatchKind.Like, options, true) : filter;

    public static Filter<T> OrIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, false, true);

    public static Filter<T> OrIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[] values) =>
        Set(filter, field, Required(values), false, true);

    public static Filter<T> OrIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue> values) =>
        SetEnumerable(filter, field, values, false, true);

    public static Filter<T> OrInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, false, true);

    public static Filter<T> OrInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[]? values) =>
        values is null ? filter : Set(filter, field, values, false, true);

    public static Filter<T> OrInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, field, values, false, true);

    public static Filter<T> OrNotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, true, true);

    public static Filter<T> OrNotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[] values) =>
        Set(filter, field, Required(values), true, true);

    public static Filter<T> OrNotIn<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue> values) =>
        SetEnumerable(filter, field, values, true, true);

    public static Filter<T> OrNotInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, params ReadOnlySpan<TValue> values) =>
        Set(filter, field, values, true, true);

    public static Filter<T> OrNotInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, TValue[]? values) =>
        values is null ? filter : Set(filter, field, values, true, true);

    public static Filter<T> OrNotInIfSpecified<T, TValue>(this Filter<T> filter, FieldRef<T, TValue> field, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, field, values, true, true);

    public static Filter<T> OrEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.Equal, true);

    public static Filter<T> OrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, Parse(selector), value!, PredicateKind.Equal, true) : filter;

    public static Filter<T> OrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.Equal, true) : filter;

    public static Filter<T> OrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.Equal, true) : filter;

    public static Filter<T> OrNotEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.NotEqual, true);

    public static Filter<T> OrNotEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Compare(filter, Parse(selector), value!, PredicateKind.NotEqual, true) : filter;

    public static Filter<T> OrNotEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.NotEqual, true) : filter;

    public static Filter<T> OrNotEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.NotEqual, true) : filter;

    public static Filter<T> OrGreaterThan<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.Greater, true);

    public static Filter<T> OrGreaterThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.Greater, true) : filter;

    public static Filter<T> OrGreaterThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.Greater, true) : filter;

    public static Filter<T> OrGreaterThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.Greater, true) : filter;

    public static Filter<T> OrGreaterThanOrEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.GreaterOrEqual, true);

    public static Filter<T> OrGreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.GreaterOrEqual, true) : filter;

    public static Filter<T> OrGreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.GreaterOrEqual, true) : filter;

    public static Filter<T> OrGreaterThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.GreaterOrEqual, true) : filter;

    public static Filter<T> OrLessThan<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.Less, true);

    public static Filter<T> OrLessThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.Less, true) : filter;

    public static Filter<T> OrLessThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.Less, true) : filter;

    public static Filter<T> OrLessThanIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.Less, true) : filter;

    public static Filter<T> OrLessThanOrEqual<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue value) =>
        Compare(filter, Parse(selector), value, PredicateKind.LessOrEqual, true);

    public static Filter<T> OrLessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) =>
        value is not null ? Compare(filter, Parse(selector), value!, PredicateKind.LessOrEqual, true) : filter;

    public static Filter<T> OrLessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? value) where TValue : struct =>
        value.HasValue ? Compare(filter, Parse(selector), value.Value, PredicateKind.LessOrEqual, true) : filter;

    public static Filter<T> OrLessThanOrEqualIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, Optional<TValue> value) =>
        value.TryGetValue(out var specified) ? Compare(filter, Parse(selector), specified, PredicateKind.LessOrEqual, true) : filter;

    public static Filter<T> OrIsNull<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector) =>
        filter.Append(Parse(selector).Leaf(PredicateKind.IsNull), default, true);

    public static Filter<T> OrIsNotNull<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector) =>
        filter.Append(Parse(selector).Leaf(PredicateKind.IsNotNull), default, true);

    public static Filter<T> OrBetween<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue min, TValue max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        Range(filter, Parse(selector), min, max, bounds, invalid, true);

    public static Filter<T> OrBetweenIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) =>
        min is not null && max is not null ? Range(filter, Parse(selector), min, max, bounds, invalid, true) : filter;

    public static Filter<T> OrBetweenIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue? min, TValue? max, RangeBounds bounds = RangeBounds.Inclusive, InvalidRangeBehavior invalid = InvalidRangeBehavior.AlwaysFalse) where TValue : struct =>
        min.HasValue && max.HasValue ? Range(filter, Parse(selector), min.Value, max.Value, bounds, invalid, true) : filter;

    public static Filter<T> OrContains<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.Contains, options, true);

    public static Filter<T> OrContainsIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.Contains, options, true) : filter;

    public static Filter<T> OrStartsWith<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.StartsWith, options, true);

    public static Filter<T> OrStartsWithIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.StartsWith, options, true) : filter;

    public static Filter<T> OrEndsWith<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.EndsWith, options, true);

    public static Filter<T> OrEndsWithIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.EndsWith, options, true) : filter;

    public static Filter<T> OrLike<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string value, StringMatchOptions options = StringMatchOptions.Default) =>
        Match(filter, Parse(selector), value, StringMatchKind.Like, options, true);

    public static Filter<T> OrLikeIfSpecified<T>(this Filter<T> filter, Expression<Func<T, string?>> selector, string? value, StringMatchOptions options = StringMatchOptions.Default, StringPresencePolicy policy = StringPresencePolicy.IgnoreNull) =>
        Present(value, policy) ? Match(filter, Parse(selector), value!, StringMatchKind.Like, options, true) : filter;

    public static Filter<T> OrIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, false, true);

    public static Filter<T> OrIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[] values) =>
        Set(filter, Parse(selector), Required(values), false, true);

    public static Filter<T> OrIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue> values) =>
        SetEnumerable(filter, Parse(selector), values, false, true);

    public static Filter<T> OrInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, false, true);

    public static Filter<T> OrInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[]? values) =>
        values is null ? filter : Set(filter, Parse(selector), values, false, true);

    public static Filter<T> OrInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, Parse(selector), values, false, true);

    public static Filter<T> OrNotIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, true, true);

    public static Filter<T> OrNotIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[] values) =>
        Set(filter, Parse(selector), Required(values), true, true);

    public static Filter<T> OrNotIn<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue> values) =>
        SetEnumerable(filter, Parse(selector), values, true, true);

    public static Filter<T> OrNotInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, params ReadOnlySpan<TValue> values) =>
        Set(filter, Parse(selector), values, true, true);

    public static Filter<T> OrNotInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, TValue[]? values) =>
        values is null ? filter : Set(filter, Parse(selector), values, true, true);

    public static Filter<T> OrNotInIfSpecified<T, TValue>(this Filter<T> filter, Expression<Func<T, TValue>> selector, IEnumerable<TValue>? values) =>
        values is null ? filter : SetEnumerable(filter, Parse(selector), values, true, true);
}
