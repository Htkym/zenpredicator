using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ZenPredicator;

public static class ModelExtensions
{
    public static EntityMap<TEntity> CreateEntityMap<TEntity>(this IModel model, Action<EntityMapBuilder<TEntity>>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var entity = model.FindEntityType(typeof(TEntity))
            ?? throw new ZenPredicatorTranslationException($"No EF entity mapping for {typeof(TEntity)}.");
        if (entity.GetMappingStrategy() == RelationalAnnotationNames.TptMappingStrategy)
        {
            throw new ZenPredicatorTranslationException($"Table-per-type mapping is not supported for {entity.Name}.");
        }

        var table = entity.GetTableName()
            ?? throw new ZenPredicatorTranslationException($"No table mapped for {entity.Name}.");
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        var builder = new EntityMapBuilder<TEntity>().Table(table, store.Schema).RequireMappedColumns();
        AddColumns(builder, entity, store, "");
        configure?.Invoke(builder);
        return builder.Build();
    }

    private static void AddColumns<TEntity>(EntityMapBuilder<TEntity> builder, ITypeBase type, StoreObjectIdentifier store, string prefix)
    {
        foreach (var property in type.GetProperties())
        {
            var path = prefix + property.Name;
            if (property.IsShadowProperty())
            {
                if (type is IEntityType owned && owned.FindOwnership()?.Properties.Contains(property) == true)
                {
                    continue;
                }

                throw new ZenPredicatorTranslationException($"Cannot access shadow property {path}.");
            }

            var name = property.GetColumnName(store)
                ?? throw new ZenPredicatorTranslationException($"{path} has no column on {store.Name}.");
            var mapping = property.GetRelationalTypeMapping();
            var converter = property.GetValueConverter() ?? mapping.Converter;
            if (converter is not null)
            {
                new ConverterCheck(path).Visit(converter.ConvertToProviderExpression);
            }

            builder.Column(new ColumnMapping(
                path, name, mapping.DbType,
                property.GetMaxLength(), Facet(property.GetPrecision(), path), Facet(property.GetScale(), path),
                property.IsUnicode() == false, property.IsColumnNullable(store), converter?.ConvertToProvider));
        }

        foreach (var property in type.GetComplexProperties())
        {
            if (property.IsCollection || property.IsShadowProperty())
            {
                throw new ZenPredicatorTranslationException($"Cannot map complex property {prefix}{property.Name} to one row.");
            }

            AddColumns(builder, property.ComplexType, store, prefix + property.Name + ".");
        }

        if (type is IEntityType entity)
        {
            foreach (var navigation in entity.GetNavigations())
            {
                if (!navigation.ForeignKey.IsOwnership || navigation.IsOnDependent)
                {
                    continue;
                }

                if (navigation.IsCollection || navigation.IsShadowProperty())
                {
                    throw new ZenPredicatorTranslationException($"Cannot map owned property {prefix}{navigation.Name} to one row.");
                }

                AddColumns(builder, navigation.TargetEntityType, store, prefix + navigation.Name + ".");
            }
        }
    }

    private static byte? Facet(int? value, string path) => value is >= 0 and <= 255 or null
        ? (byte?)value
        : throw new ZenPredicatorTranslationException($"Precision or scale exceeds the ADO.NET limit for {path}.");

    private sealed class ConverterCheck(string path) : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node) =>
            node.Value is null or string or decimal or Guid or DateTime or DateTimeOffset or DateOnly or TimeOnly ||
            node.Type.IsPrimitive || node.Type.IsEnum
                ? node
                : throw Unsupported();

        protected override Expression VisitMember(MemberExpression node) =>
            node.Expression is null ? throw Unsupported() : base.VisitMember(node);

        protected override Expression VisitMethodCall(MethodCallExpression node) =>
            node.Method.DeclaringType?.Assembly == typeof(string).Assembly ||
            node.Method.DeclaringType?.Assembly == typeof(ValueConverter).Assembly
                ? base.VisitMethodCall(node)
                : throw Unsupported();

        protected override Expression VisitInvocation(InvocationExpression node) => throw Unsupported();

        private ZenPredicatorTranslationException Unsupported() =>
            new($"The converter for {path} must be stateless and expressible without captured values.");
    }
}
