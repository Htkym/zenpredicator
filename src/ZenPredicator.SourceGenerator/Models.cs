using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace ZenPredicator.SourceGenerator;

internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>
{
    public ImmutableArray<T> Items { get; } = items;

    public bool Equals(EquatableArray<T> other) => Items.SequenceEqual(other.Items);
    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);
    public override int GetHashCode() => Items.Length;
}

internal readonly record struct PropertyModel(string Name, string Type, string Column, bool Nullable);

internal sealed record EntityModel(string Type, string Namespace, string Class, string Access,
    EquatableArray<PropertyModel> Properties, bool Sql);

internal readonly record struct ConditionModel(PropertyModel Field, string Type, string Operation,
    bool Nullable, string Storage, int Slot)
{
    public string? Argument { get; init; }
    public bool Optional { get; init; }
    public int Width => Operation == "Between" || (Operation is "In" or "NotIn" && Field.Nullable) ? 2 : 1;
}

internal readonly record struct SortModel(PropertyModel Field, string Direction, string Nulls, bool Decimal);

internal sealed record QueryModel(string Table, string? Schema, EquatableArray<PropertyModel> Select,
    EquatableArray<SortModel> Order, string? Skip, string? Take);

internal enum NpgsqlBindingKind : byte { None, Generic, Integer }

internal sealed record PredicateModel(string Type, string Namespace, string Class, string Access, string Name,
    string Args, EquatableArray<ConditionModel> Slots, int Dialects, bool Dapper, QueryModel? Query, NpgsqlBindingKind NpgsqlBinding, bool CheckAfterRead, bool Int32Pair,
    EquatableArray<(string Name, string Type)> InheritedArguments)
{
    public bool Definition { get; init; }
}

internal sealed record Issue(int Id, string Argument, string Path, TextSpan Span, LinePositionSpan Lines)
{
    public static Issue At(int id, string argument, Location location) =>
        new(id, argument, location.GetLineSpan().Path, location.SourceSpan, location.GetLineSpan().Span);

    public Diagnostic Diagnostic() => Microsoft.CodeAnalysis.Diagnostic.Create(
        Rules.All[Id - 1], Location.Create(Path, Span, Lines), Argument);
}

internal sealed record Input(EntityModel? Entity = null, PredicateModel? Predicate = null, Issue? Error = null);

internal sealed record Output(string Name, string Source, string Plan, Issue? Error = null)
{
    public override int GetHashCode() => Error?.GetHashCode() ?? StringComparer.Ordinal.GetHashCode(Name);
}
