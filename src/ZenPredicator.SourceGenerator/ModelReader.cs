using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ZenPredicator.SourceGenerator;

internal static partial class ModelReader
{
    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static ImmutableArray<Input> Entities(GeneratorAttributeSyntaxContext context, CancellationToken token)
    {
        var compilation = context.SemanticModel.Compilation;
        var sql = compilation.GetTypeByMetadataName("ZenPredicator.EntityMapBuilder`1") != null;
        var results = ImmutableArray.CreateBuilder<Input>();
        foreach (var attribute in context.Attributes)
        {
            token.ThrowIfCancellationRequested();
            var entity = context.TargetSymbol as INamedTypeSymbol ??
                attribute.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol;
            var location = attribute.ApplicationSyntaxReference?.GetSyntax(token).GetLocation() ?? context.TargetNode.GetLocation();
            if (entity is null || entity.ContainingType is not null || !Accessible(entity, compilation))
            {
                results.Add(new(Error: Issue.At(9, entity?.Name ?? "entity", location)));
                continue;
            }

            var properties = ImmutableArray.CreateBuilder<PropertyModel>();
            foreach (var property in Properties(entity, compilation).Where(p => Scalar(p.Type)))
            {
                var model = Property(property);
                if (!ValidIdentifier(model.Column, 63))
                    results.Add(new(Error: Issue.At(8, model.Column, SourceLocation(property, location))));
                else
                    properties.Add(model);
            }

            results.Add(new(Entity: new(entity.ToDisplayString(TypeFormat), Namespace(entity), entity.Name + "Fields",
                Public(entity) ? "public" : "internal", new(properties.ToImmutable()), sql)));
        }
        return results.ToImmutable();
    }

    public static ImmutableArray<Input> Predicates(GeneratorAttributeSyntaxContext context, CancellationToken token)
    {
        var attribute = context.Attributes[0];
        var location = context.TargetNode.GetLocation();
        if (attribute.ConstructorArguments.FirstOrDefault().Value is not INamedTypeSymbol entity)
            return [Invalid("specify the entity type", location)];
        var dialects = Dialects(attribute);
        if (dialects is <= 0 or > 63)
            return [Invalid("select at least one supported dialect", location)];

        var compilation = context.SemanticModel.Compilation;
        if (!Accessible(entity, compilation))
            return [new(Error: Issue.At(9, entity.Name, location))];
        var dapper = compilation.GetTypeByMetadataName("Dapper.SqlMapper+IDynamicParameters") != null;
        if (context.TargetSymbol is IMethodSymbol method)
            return [Predicate(method, entity, compilation, dialects, dapper, location)];

        var owner = (INamedTypeSymbol)context.TargetSymbol;
        var results = ImmutableArray.CreateBuilder<Input>();
        var hasMethod = false;
        foreach (var member in owner.GetMembers().OfType<IMethodSymbol>())
        {
            token.ThrowIfCancellationRequested();
            if (!member.IsPartialDefinition)
                continue;
            hasMethod = true;
            if (member.GetAttributes().Any(a => Is(a, "ZenPredicate") || Is(a, "ZenQuery")))
                continue;
            results.Add(Predicate(member, entity, compilation, dialects, dapper, SourceLocation(member, location)));
        }
        if (!hasMethod)
            results.Add(Invalid("declare a static partial predicate method in the class", location));
        return results.ToImmutable();
    }

    private static Input Predicate(IMethodSymbol method, INamedTypeSymbol entity, Compilation compilation,
        int dialects, bool dapper, Location location)
    {
        var owner = method.ContainingType;
        var attributes = method.GetAttributes();
        var queryAttribute = attributes.FirstOrDefault(a => Is(a, "ZenQuery"));
        var resultType = queryAttribute is null ? "CompiledPredicate" : "CompiledQuery";
        if (!owner.IsStatic || owner.IsGenericType || owner.ContainingType != null || owner.IsFileLocal ||
            !method.IsStatic || !method.IsPartialDefinition || method.IsGenericMethod || method.Parameters.Length != 0 ||
            method.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 2 } result ||
            !SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, compilation.GetTypeByMetadataName($"ZenPredicator.{resultType}`2")) ||
            !SymbolEqualityComparer.Default.Equals(entity, result.TypeArguments[0]) ||
            result.TypeArguments[1] is not INamedTypeSymbol args || args.NullableAnnotation == NullableAnnotation.Annotated)
            return Invalid($"use a parameterless static partial method returning {resultType}<TEntity, TArgs> in a top-level static partial class", location);

        if (owner.GetMembers(method.Name).Length > 1)
            return Invalid("choose a unique predicate or query method name", location);

        if (!HelpersAvailable(owner, method.Name, queryAttribute is not null))
            return Invalid("choose a name that leaves the generated members available", location);

        var properties = Properties(entity, compilation).Where(p => Scalar(p.Type)).ToDictionary(p => p.Name, StringComparer.Ordinal);
        var arguments = args.IsTupleType ? [] : ArgumentProperties(args, compilation, owner).ToArray();
        var members = (args.IsTupleType
            ? args.TupleElements.Select(f => (f.Name, f.Type))
            : arguments.Select(p => (p.Name, p.Type))).ToArray();
        if (args.TypeKind == TypeKind.Interface)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in members)
                if (!names.Add(member.Name))
                    return Invalid($"argument '{member.Name}' is declared on multiple interfaces", location);
        }
        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var attribute in attributes.Where(a => Is(a, "ZenWhere")))
        {
            if (attribute.ConstructorArguments is not { Length: 2 } condition || condition[0].Value is not string member ||
                EnumName(condition[1]) is not { } name || operations.ContainsKey(member))
                return Invalid("specify one valid operation per member", location);
            operations.Add(member, name);
        }

        QueryModel? query = null;
        if (queryAttribute != null)
        {
            if (attributes.Any(a => Is(a, "ZenPredicate")))
                return Invalid("use either ZenQuery or ZenPredicate on the method", location);
            if (queryAttribute.ConstructorArguments is not { Length: 3 } queryArgs || queryArgs[1].Value is not string table ||
                queryArgs[2] is not { Kind: TypedConstantKind.Array, IsNull: false } columns)
                return Invalid("specify a table and selected properties", location);
            var schema = NamedString(queryAttribute, "Schema");
            if (!ValidIdentifier(table, dialects) || schema != null && !ValidIdentifier(schema, dialects))
                return new(Error: Issue.At(8, ValidIdentifier(table, dialects) ? schema! : table, location));
            var select = ImmutableArray.CreateBuilder<PropertyModel>();
            foreach (var column in columns.Values)
            {
                if (column.Value is not string name || !properties.TryGetValue(name, out var property) ||
                    select.Any(f => f.Name == name))
                    return Invalid("select distinct, readable scalar entity properties", location);
                select.Add(Property(property));
            }
            if (select.Count == 0) return Invalid("select at least one entity property", location);
            var order = ImmutableArray.CreateBuilder<SortModel>();
            foreach (var clause in attributes.Where(a => Is(a, "ZenOrderBy")))
            {
                if (clause.ConstructorArguments is not { Length: 3 } sort || sort[0].Value is not string name ||
                    !properties.TryGetValue(name, out var property) || order.Any(x => x.Field.Name == name) ||
                    EnumName(sort[1]) is not { } dir || EnumName(sort[2]) is not { } place)
                    return Invalid("order by distinct entity properties with valid sort directions and null placements", location);
                var type = Underlying(property.Type);
                if ((dialects & 4) != 0 && !SqliteComparable(type))
                    return Invalid($"SQLite cannot order {property.Name} by its stored representation. Use a sortable column or exclude SQLite", location);
                order.Add(new(Property(property), dir, place, type.SpecialType == SpecialType.System_Decimal));
            }
            foreach (var field in select.Concat(order.Select(s => s.Field)))
                if (!ValidIdentifier(field.Column, dialects)) return new(Error: Issue.At(8, field.Column, location));
            var skip = NamedString(queryAttribute, "Skip");
            var take = NamedString(queryAttribute, "Take");
            if (skip != null || take != null)
            {
                if (order.Count == 0 || skip == take || !IsPage(skip) || !IsPage(take))
                    return Invalid("paging needs ZenOrderBy and distinct int argument members for Skip and Take", location);
                bool IsPage(string? name) => name == null || members.Any(m => m.Name == name && m.Type.SpecialType == SpecialType.System_Int32);
            }
            query = new(table, schema, new(select.ToImmutable()), new(order.ToImmutable()), skip, take);
        }
        else if (attributes.Any(a => Is(a, "ZenOrderBy")))
            return Invalid("ZenOrderBy requires ZenQuery", location);

        var slots = ImmutableArray.CreateBuilder<ConditionModel>();
        var next = 0;
        foreach (var (name, type) in members)
        {
            if (name == query?.Skip || name == query?.Take) continue;
            if (!properties.TryGetValue(name, out var property) || property.Type is IArrayTypeSymbol)
                return Invalid($"argument '{name}' must match a scalar property on {entity.Name} by name and type", location);

            if (!operations.TryGetValue(name, out var operation)) operation = "Equal";
            operations.Remove(name);
            var model = Property(property);
            if (!ValidIdentifier(model.Column, dialects))
                return new(Error: Issue.At(8, model.Column, SourceLocation(property, location)));
            var target = Underlying(property.Type);
            var storage = Storage(target);
            bool Same(ITypeSymbol t) => SymbolEqualityComparer.Default.Equals(target, Underlying(t));
            bool accepts = operation switch
            {
                "Equal" or "NotEqual" => Same(type) && (model.Nullable || !Nullable(type) || type.IsReferenceType),
                "Contains" or "StartsWith" or "EndsWith" => target.SpecialType == SpecialType.System_String && Same(type),
                "Between" => type is INamedTypeSymbol { IsTupleType: true, TupleElements: { Length: 2 } bounds } &&
                    Same(bounds[0].Type) && Same(bounds[1].Type) && !Nullable(bounds[0].Type) && !Nullable(bounds[1].Type)
                    && ((dialects & 4) == 0 || SqliteComparable(target))
                    && target.TypeKind != TypeKind.Enum && (storage is "int" or "bigint" or "smallint" or "tinyint" or "decimal" or "date"),
                "In" or "NotIn" => type is IArrayTypeSymbol { Rank: 1 } array &&
                    SymbolEqualityComparer.Default.Equals(array.ElementType, property.Type) &&
                    storage is "int" or "bigint" or "smallint" or "tinyint" or "text",
                _ => false
            };
            if (!accepts)
                return Invalid($"argument '{name}' has an unsupported type for {operation} on {model.Type}", location);
            var slot = new ConditionModel(model, type.ToDisplayString(TypeFormat), operation, Nullable(type), storage, next);
            slots.Add(slot);
            next += slot.Width;
        }
        if (operations.Count != 0) return Invalid($"unknown condition '{operations.Keys.First()}'", location);
        if (slots.Count == 0)
            return Invalid("use a named tuple or a type with readable scalar properties", location);
        bool int32Slots = slots.All(s => s.Type == "int" && s.Operation is "Equal" or "NotEqual");
        return new(Predicate: new(entity.ToDisplayString(TypeFormat), Namespace(owner), owner.Name,
            SyntaxFacts.GetText(method.DeclaredAccessibility), method.Name, args.ToDisplayString(TypeFormat),
            new(slots.ToImmutable()), dialects, dapper, query,
            NpgsqlBinding(attributes, dialects, int32Slots, compilation), arguments.Any(CanRunUserCode),
            args.IsTupleType && slots.Count == 2 && int32Slots && query?.Skip is null && query?.Take is null,
            new(arguments.Length == 0 ? [] : arguments
                .Where(p => !SymbolEqualityComparer.Default.Equals(p.ContainingType, args))
                .Select(p => (p.Name, p.ContainingType.ToDisplayString(TypeFormat))).ToImmutableArray())));
    }

    private static bool CanRunUserCode(IPropertySymbol property)
    {
        if (property.IsVirtual || property.IsOverride || property.IsAbstract) return true;
        return property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
        {
            ParameterSyntax => false,
            PropertyDeclarationSyntax declaration when declaration.Modifiers.Any(SyntaxKind.PartialKeyword) ||
                declaration.Modifiers.Any(SyntaxKind.ExternKeyword) => true,
            PropertyDeclarationSyntax { AccessorList: { } accessors } =>
                accessors.Accessors.Any(a => a.IsKind(SyntaxKind.GetAccessorDeclaration) &&
                    (a.Body is not null || a.ExpressionBody is not null)),
            _ => true
        };
    }

    private static NpgsqlBindingKind NpgsqlBinding(ImmutableArray<AttributeData> attributes, int dialects,
        bool int32Slots, Compilation compilation)
    {
        if (!attributes.Any(a => a.AttributeClass?.Name == "ZenNpgsqlBindingAttribute" && Is(a, "ZenNpgsqlBinding")))
            return NpgsqlBindingKind.None;
        if ((dialects & 2) == 0 || !int32Slots)
            return NpgsqlBindingKind.Generic;
        var parameter = compilation.GetTypeByMetadataName("Npgsql.NpgsqlParameter`1");
        return parameter is { DeclaredAccessibility: Accessibility.Public, ContainingAssembly.Name: "Npgsql" } &&
               parameter.GetMembers("TypedValue").OfType<IPropertySymbol>().Any(p => p.SetMethod?.DeclaredAccessibility == Accessibility.Public) &&
               compilation.GetTypeByMetadataName("Npgsql.NpgsqlCommand") is { ContainingAssembly.Name: "Npgsql" }
            ? NpgsqlBindingKind.Integer : NpgsqlBindingKind.Generic;
    }

    private static bool Is(AttributeData attribute, string name) =>
        attribute.AttributeClass?.ToDisplayString() == "ZenPredicator." + name + "Attribute";

    private static bool Defines(INamedTypeSymbol owner, string name) =>
        owner.GetMembers("Define" + name).Any(static m => m.GetAttributes().Any(static a => Is(a, "ZenPlan")));

    private static bool Available(INamedTypeSymbol owner, string name) =>
        owner.Name != name && owner.GetMembers(name).IsEmpty && !Defines(owner, name);

    private static bool HelpersAvailable(INamedTypeSymbol owner, string name, bool query)
    {
        var helper = name + (query ? "Spec" : "Expressions");
        return Available(owner, "__" + name) && Available(owner, name + "Parameters") &&
            Available(owner, "__" + helper) && !Defines(owner, helper) &&
            !owner.GetMembers(helper).Any(static m => m is IMethodSymbol
            {
                IsPartialDefinition: true, Parameters.Length: 0,
                ReturnType: INamedTypeSymbol { Name: "CompiledPredicate" or "CompiledQuery" }
            });
    }

    private static int Dialects(AttributeData attribute)
    {
        var flags = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Dialects").Value.Value;
        return flags == null ? 63 : Convert.ToInt32(flags, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? EnumName(TypedConstant value) =>
        value.Type?.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, value.Value))?.Name;

    private static string? NamedString(AttributeData attribute, string name) =>
        attribute.NamedArguments.FirstOrDefault(arg => arg.Key == name).Value.Value as string;

    private static ITypeSymbol Underlying(ITypeSymbol symbol) =>
        symbol is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : symbol;

    private static bool SqliteComparable(ITypeSymbol type) =>
        type.SpecialType != SpecialType.System_UInt64 && type.ToDisplayString() is not ("System.DateTimeOffset" or "System.TimeSpan");

    private static string Storage(ITypeSymbol symbol) => (symbol is INamedTypeSymbol { EnumUnderlyingType: { } storage }
        ? storage.SpecialType : symbol.SpecialType) switch
    {
        SpecialType.System_Int32 => "int",
        SpecialType.System_Int64 => "bigint",
        SpecialType.System_Int16 => "smallint",
        SpecialType.System_Byte => "tinyint",
        SpecialType.System_String => "text",
        SpecialType.System_Decimal => "decimal",
        SpecialType.System_DateTime => "date",
        _ when symbol.ToDisplayString() is "System.DateOnly" or "System.TimeOnly" or "System.DateTimeOffset" => "date",
        _ => ""
    };

    private static Input Invalid(string problem, Location location) => new(Error: Issue.At(11, problem, location));

    private static PropertyModel Property(IPropertySymbol property)
    {
        var attributes = property.GetAttributes();
        var mapping = attributes.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "ZenPredicator.ZenColumnAttribute")
            ?? attributes.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DataAnnotations.Schema.ColumnAttribute");
        var column = mapping is { ConstructorArguments.Length: > 0 }
            ? mapping.ConstructorArguments[0].Value as string ?? string.Empty
            : property.Name;
        return new(property.Name, property.Type.ToDisplayString(TypeFormat), column, Nullable(property.Type));
    }

    private static IEnumerable<IPropertySymbol> ArgumentProperties(INamedTypeSymbol type, Compilation compilation, INamedTypeSymbol owner)
    {
        var properties = Properties(type, compilation, owner);
        return type.TypeKind == TypeKind.Interface
            ? properties.Concat(type.AllInterfaces.SelectMany(parent => Properties(parent, compilation, owner)))
            : properties;
    }

    private static IEnumerable<IPropertySymbol> Properties(INamedTypeSymbol type, Compilation compilation, INamedTypeSymbol? argumentOwner = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = type; current != null; current = current.BaseType)
        {
            var canHideBaseMember = argumentOwner is null && current.BaseType is { SpecialType: SpecialType.None };
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, GetMethod: { } getter } property &&
                    property.CanBeReferencedByName && compilation.IsSymbolAccessibleWithin(getter, (ISymbol?)argumentOwner ?? compilation.Assembly))
                {
                    if (seen.Add(property.Name) && (argumentOwner is not null || property.RefKind == RefKind.None))
                        yield return property;
                }
                else if (canHideBaseMember && member.CanBeReferencedByName &&
                    compilation.IsSymbolAccessibleWithin(member, compilation.Assembly))
                    seen.Add(member.Name);
            }
        }
    }

    private static bool Nullable(ITypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
        type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated;

    private static bool Scalar(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n => Scalar(n.TypeArguments[0]),
        IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte } => true,
        { TypeKind: TypeKind.Enum } => true,
        { SpecialType: >= SpecialType.System_Boolean and <= SpecialType.System_String or SpecialType.System_DateTime } => true,
        _ => type.ToDisplayString() is "System.DateOnly" or "System.TimeOnly" or "System.TimeSpan" or "System.Guid" or "System.DateTimeOffset"
    };

    public static bool ValidIdentifier(string name, int dialects) =>
        !string.IsNullOrWhiteSpace(name) && !name.Contains('\0') &&
        ((dialects & 1) == 0 || name.Length <= 128) && ((dialects & 2) == 0 || Encoding.UTF8.GetByteCount(name) <= 63) &&
        ((dialects & 24) == 0 || name.Length <= 64) && ((dialects & 32) == 0 || Encoding.UTF8.GetByteCount(name) <= 128);

    private static bool Accessible(INamedTypeSymbol type, Compilation compilation) =>
        !type.IsFileLocal && !type.IsGenericType && !type.IsRefLikeType && !type.IsStatic &&
        compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) &&
        (type.ContainingType is null || !type.ContainingType.IsFileLocal);

    private static bool Public(INamedTypeSymbol type) => type.DeclaredAccessibility == Accessibility.Public &&
        (type.ContainingType == null || Public(type.ContainingType));

    private static string Namespace(INamedTypeSymbol type) =>
        type.ContainingNamespace.IsGlobalNamespace ? "" : type.ContainingNamespace.ToDisplayString();

    private static Location SourceLocation(ISymbol symbol, Location fallback) => symbol.Locations.FirstOrDefault(l => l.IsInSource) ?? fallback;
}
