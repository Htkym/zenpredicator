using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using static Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace ZenPredicator.SourceGenerator;

internal static class Rules
{
    public static readonly DiagnosticDescriptor Selector =
        new("ZPRD0001", "Unsupported selector expression", "Select a field or property rooted at the entity parameter", "ZenPredicator", Error, true);
    public static readonly DiagnosticDescriptor RawExpression =
        new("ZPRD0002", "Raw SQL cannot be translated to EF Core", "Use ToSql for raw SQL predicates", "ZenPredicator", Error, true);
    public static readonly DiagnosticDescriptor Interpolation =
        new("ZPRD0003", "Interpolated string passed to RawSql", "Pass a fixed SQL template and bind values separately", "ZenPredicator", Error, true);
    public static readonly DiagnosticDescriptor OptionalFilter =
        new("ZPRD0004", "Unscoped filter may be empty", "Use ScopedFilter to enforce a mandatory condition", "ZenPredicator", Warning, false);
    public static readonly DiagnosticDescriptor MixedLogic =
        new("ZPRD0005", "Mixed AND and OR without explicit grouping", "Group the '{0}' condition to make left association explicit", "ZenPredicator", Warning, true);
    public static readonly DiagnosticDescriptor Transformation =
        new("ZPRD0006", "Column transformation may prevent index usage", "Check the query plan for this string transformation", "ZenPredicator", Warning, true);
    public static readonly DiagnosticDescriptor EmptyCollection =
        new("ZPRD0007", "Empty collection literal", "An empty collection makes '{0}' a constant predicate", "ZenPredicator", Warning, true);
    public static readonly DiagnosticDescriptor Identifier =
        new("ZPRD0008", "Invalid SQL identifier", "Identifier '{0}' must be nonempty, contain no NUL, and fit the selected dialects", "ZenPredicator", Error, true);
    public static readonly DiagnosticDescriptor Accessibility =
        new("ZPRD0009", "Unsupported generator model type", "Use an accessible top-level type for '{0}' when generating fields", "ZenPredicator", Error, true);
    public static readonly DiagnosticDescriptor GeneratedField =
        new("ZPRD0010", "Use generated field", "Replace the selector with '{0}'", "ZenPredicator", Info, true);
    public static readonly DiagnosticDescriptor Declaration =
        new("ZPRD0011", "Invalid static predicate declaration", "Cannot generate this predicate: {0}", "ZenPredicator", Error, true);
    public static readonly DiagnosticDescriptor CompilePredicate =
        new("ZPRD0012", "Extract a compiled predicate", "Use a generated predicate for this fixed SQL filter", "ZenPredicator", Hidden, false);

    public static readonly ImmutableArray<DiagnosticDescriptor> All =
    [
        Selector, RawExpression, Interpolation, OptionalFilter, MixedLogic, Transformation,
        EmptyCollection, Identifier, Accessibility, GeneratedField, Declaration
    ];
}
