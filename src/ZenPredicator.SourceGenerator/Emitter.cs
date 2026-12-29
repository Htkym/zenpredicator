using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace ZenPredicator.SourceGenerator;

internal static partial class Emitter
{
    private const string Z = "global::ZenPredicator.";

    public static Output Emit(Input input) => input switch
    {
        { Entity: { } model } => Fields(model),
        { Predicate: { Definition: true } model } when model.Slots.Items.Any(s => s.Optional) => OptionalPredicate(model),
        { Predicate: { } model } => Predicate(model),
        _ => new("", "", "", input.Error)
    };

    private static Output Fields(EntityModel entity)
    {
        var fields = entity.Properties.Items;
        bool Used(string name)
        {
            foreach (var field in fields)
                if (field.Name == name) return true;
            return false;
        }
        string Available(string name)
        {
            while (Used(name)) name += "_";
            return name;
        }
        string Field(string name) => name == entity.Class || entity.Sql && name == "CreateMap"
            ? Available(name)
            : Identifier(name);

        var text = Header(entity.Namespace);
        text.AppendLine($"{entity.Access} static class {entity.Class}");
        text.AppendLine("{");
        var plan = new StringBuilder($"|## {entity.Class}\n");
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var type = $"{Z}FieldRef<{entity.Type}, {field.Type}>";
            var name = Field(field.Name);
            text.AppendLine($"    public static readonly {type} {name} =");
            text.AppendLine($"        {type}.Create(static x => x.{Identifier(field.Name)}, isNullable: {(field.Nullable ? "true" : "false")}, generatedFieldId: {i}, columnName: {Literal(field.Column)});");
            plan.AppendLine($"|- {entity.Type}.{field.Name} → {Literal(field.Column)} ({field.Type}, field id {i})");
        }

        if (entity.Sql)
        {
            var holder = Available("__Mapping");
            var instance = Available("Instance");
            text.AppendLine();
            text.AppendLine($"    public static {Z}EntityMap<{entity.Type}> CreateMap() =>");
            text.AppendLine($"        {holder}.{instance};");
            text.AppendLine();
            text.AppendLine($"    private static class {holder}");
            text.AppendLine("    {");
            text.AppendLine($"        internal static readonly {Z}EntityMap<{entity.Type}> {instance} =");
            text.AppendLine($"            new {Z}EntityMapBuilder<{entity.Type}>()");
            foreach (var field in fields)
                text.AppendLine($"                .Column({Field(field.Name)}, {Literal(field.Column)})");
            text.AppendLine("                .Build();");
            text.AppendLine("    }");
        }
        text.AppendLine("}");
        return new(Qualified(entity.Namespace, entity.Class), text.ToString(), plan.ToString());
    }

    private static Output Predicate(PredicateModel method)
    {
        var text = Header(method.Namespace);
        var name = method.Name;
        var predicate = $"{Z}CompiledPredicate<{method.Type}, {method.Args}>";
        var type = method.Query is null ? predicate : $"{Z}CompiledQuery<{method.Type}, {method.Args}>";
        var plan = new StringBuilder($"|## {method.Class}.{name}\n");
        if (method.Query != null) text.AppendLine("using global::ZenPredicator;");
        text.AppendLine($"static partial class {Identifier(method.Class)}");
        text.AppendLine("{");
        var partial = method.Definition ? "" : "partial ";
        text.AppendLine($"    {method.Access} static {partial}{type} {Identifier(name)}() => __{name};");
        text.AppendLine();
        text.Append($"    private static readonly {type} __{name} = new(");
        text.AppendLine(method.Query == null ? "" : $"new {predicate}(");
        void Template(int dialect, string label)
        {
            var sql = "null";
            if ((method.Dialects & dialect) != 0)
            {
                var template = TemplateSql(method, dialect);
                sql = Literal(template);
                plan.AppendLine($"|- {label} {SqlForPlan(template)}");
            }
            text.Append("        ").Append(sql).AppendLine(",");
        }
        Template(1, "SQL Server");
        Template(2, "PostgreSQL");
        Template(4, "SQLite");
        text.AppendLine(method.Query == null
            ? $"        static args => __{name}Expressions.Bind(args),"
            : $"        static args => __{name}Spec(args).Filter.ToExpression(),");
        text.AppendLine($"        static (command, dialect, args) => new {name}Parameters(args, dialect).Apply(command),");
        Template(8, "MySQL");
        Template(16, "MariaDB");
        Template(32, "Oracle");
        var count = method.Slots.Items.Sum(s => s.Width) +
            (method.Query?.Skip is null ? 0 : 1) + (method.Query?.Take is null ? 0 : 1);
        text.AppendLine($"        parameterCount: {count},");
        if (method.Int32Pair)
            text.Append($"        rebind: {Z}GeneratedParameter.Int32Pair)");
        else
            text.Append($"        rebind: static (p, args) => new {name}Parameters(args, p.Dialect).Rebind(p))");
        text.AppendLine(method.Query == null ? ";" : $", __{name}Spec);");
        text.AppendLine();
        if (method.Query is { } query)
            Specification(text, method, query);
        else
            Expressions(text, method, predicate);
        Parameters(text, method, plan);
        text.AppendLine("}");
        return new(Qualified(method.Namespace, method.Class) + "." + name, text.ToString(), plan.ToString());
    }

    private static string Member(PredicateModel method, string receiver, string name)
    {
        foreach (var (member, type) in method.InheritedArguments.Items)
            if (member == name) return $"(({type}){receiver}).{Identifier(name)}";
        return $"{receiver}.{Identifier(name)}";
    }

    private static string Argument(PredicateModel method, ConditionModel slot, string args)
    {
        var arg = Member(method, args, slot.Argument ?? slot.Field.Name);
        return slot.Operation is "In" or "NotIn" or "Contains" or "StartsWith" or "EndsWith"
            ? $"({arg} ?? throw new global::System.ArgumentNullException({Literal(slot.Field.Name)}))"
            : arg;
    }

    private static void Expressions(StringBuilder text, PredicateModel method, string type)
    {
        var slots = method.Slots.Items;
        var values = string.Join(", ", slots.Select(s => s.Operation is "In" or "NotIn"
            ? $"({s.Type.TrimEnd('?')}){Argument(method, s, "args")}.Clone()" : Argument(method, s, "args")));
        var snapshot = slots.Length == 1 ? values : "(" + values + ")";
        var expression = string.Join(" && ", slots.Select((slot, i) =>
        {
            var member = "x." + Identifier(slot.Field.Name);
            var value = slots.Length == 1 ? "frame" : $"frame.Item{i + 1}";
            return slot.Operation switch
            {
                "NotEqual" => $"{member} != {value}",
                "Between" => $"({member} >= {value}.Item1 && {member} <= {value}.Item2)",
                "In" or "NotIn" => (slot.Operation == "NotIn" ? "!" : "") +
                    $"global::System.Linq.Enumerable.Contains<{slot.Field.Type}>({value}, {member})",
                "Contains" or "StartsWith" or "EndsWith" => $"({member} != null && {member}.{slot.Operation}({value}))",
                _ => $"{member} == {value}"
            };
        }));
        text.AppendLine($"    private static class __{method.Name}Expressions");
        text.AppendLine("    {");
        text.AppendLine($"        internal static readonly global::System.Func<{method.Args}, global::System.Linq.Expressions.Expression<global::System.Func<{method.Type}, bool>>> Bind =");
        text.AppendLine($"            {type}.CreateExpressionFactory(");
        text.AppendLine($"                static args => {snapshot},");
        text.AppendLine($"                static (x, frame) => {expression});");
        text.AppendLine("    }");
    }

    private static void Specification(StringBuilder text, PredicateModel method, QueryModel query)
    {
        text.AppendLine($"    private static {Z}QuerySpec<{method.Type}> __{method.Name}Spec({method.Args} args)");
        text.AppendLine("    {");
        text.AppendLine($"        var filter = {Z}Filter.For<{method.Type}>();");
        foreach (var slot in method.Slots.Items)
        {
            var member = Identifier(slot.Field.Name);
            var value = Argument(method, slot, "args");
            if (slot.Operation == "Between")
            {
                text.AppendLine($"        var range{slot.Slot} = {value};");
                value = $"range{slot.Slot}";
            }
            var cast = $"({slot.Field.Type})";
            var values = slot.Operation switch
            {
                "Between" => $"{cast}{value}.Item1, {cast}{value}.Item2",
                "Equal" or "NotEqual" when slot.Field.Nullable && !slot.Nullable => cast + value,
                "In" or "NotIn" => $"(global::System.Collections.Generic.IEnumerable<{slot.Field.Type}>){value}",
                _ => value
            };
            text.AppendLine($"        filter = filter.{slot.Operation}(static x => x.{member}, {values});");
        }
        text.AppendLine($"        return new {Z}QuerySpec<{method.Type}>(filter)");
        foreach (var order in query.Order.Items)
            text.AppendLine($"            .OrderByField(static x => x.{Identifier(order.Field.Name)}, {Z}SortDirection.{order.Direction}, {Z}NullSortOrder.{order.Nulls})");
        if (query.Skip != null || query.Take != null)
        {
            string Page(string? name) => name is null ? "null" : Member(method, "args", name);
            text.AppendLine($"            .Page({Page(query.Skip)}, {Page(query.Take)})");
        }
        var fields = string.Join(", ", query.Select.Items.Select(field =>
            $"{Z}EntityExpressionParser.Parse<{method.Type}, {field.Type}>(static x => x.{Identifier(field.Name)})"));
        text.AppendLine($"            .SelectFields({fields});");
        text.AppendLine("    }");
    }

    private static void Parameters(StringBuilder text, PredicateModel method, StringBuilder plan)
    {
        var name = method.Name + "Parameters";
        var fields = new List<(string Type, string Value)>();
        var values = new List<string>();
        foreach (var slot in method.Slots.Items)
        {
            var arg = Argument(method, slot, "values");
            var field = $"_v{fields.Count}";
            switch (slot.Operation)
            {
                case "Between":
                    fields.Add((slot.Type, arg));
                    values.Add(field + ".Item1");
                    values.Add(field + ".Item2");
                    break;
                case "In":
                case "NotIn":
                    fields.Add(($"{Z}GeneratedSet", $"{Z}GeneratedSet.Create({arg}, dialect)"));
                    values.Add(field + ".Payload");
                    if (slot.Field.Nullable) values.Add(field + ".ContainsNull");
                    break;
                case "Contains":
                case "StartsWith":
                case "EndsWith":
                    fields.Add(("string", $"{Z}SqlPattern.Escape({arg}, {Z}StringMatchKind.{slot.Operation}, dialect)"));
                    values.Add(field);
                    break;
                default:
                    fields.Add((slot.Type, arg));
                    values.Add(field);
                    break;
            }
            var kind = slot.Operation != "Equal" ? slot.Operation :
                slot.Field.Nullable || slot.Nullable ? "NULL-safe equality" : "ordinary equality";
            var label = slot.Width == 1 ? $"zp{slot.Slot}" : $"zp{slot.Slot}, zp{slot.Slot + 1}";
            plan.AppendLine($"|- {label} ← {slot.Argument ?? slot.Field.Name} ({slot.Type}, {kind})");
        }
        void Page(string? member)
        {
            if (member is null) return;
            plan.AppendLine($"|- zp{values.Count} ← {member} (int, paging)");
            values.Add($"_v{fields.Count}");
            fields.Add(("int", Member(method, "values", member)));
        }
        Page(method.Query?.Skip);
        Page(method.Query?.Take);

        text.AppendLine();
        text.AppendLine($"    {(method.Dapper || method.NpgsqlBinding != NpgsqlBindingKind.None || SingleText(method) ? method.Access : "private")} readonly struct {name}");
        if (method.Dapper) text.AppendLine("        : global::Dapper.SqlMapper.IDynamicParameters");
        text.AppendLine("    {");
        text.AppendLine($"        private readonly {Z}SqlDialectKind _dialect;");
        for (var i = 0; i < fields.Count; i++)
            text.AppendLine($"        private readonly {fields[i].Type} _v{i};");
        text.AppendLine();
        text.AppendLine($"        public {name}({method.Args} values, {Z}SqlDialectKind dialect)");
        text.AppendLine("        {");
        text.AppendLine("            _dialect = dialect;");
        for (var i = 0; i < fields.Count; i++)
        {
            text.AppendLine($"            _v{i} = {fields[i].Value};");
            if (i >= method.Slots.Items.Length)
            {
                var page = i == method.Slots.Items.Length && method.Query!.Skip is { } skip ? skip : method.Query!.Take!;
                text.AppendLine($"            global::System.ArgumentOutOfRangeException.ThrowIfNegative(_v{i}, {Literal(page)});");
            }
        }
        text.AppendLine("        }");
        text.AppendLine();
        text.AppendLine("        internal void Apply(global::System.Data.IDbCommand command)");
        text.AppendLine("        {");
        if (values.Count > 1) text.AppendLine($"            {Z}GeneratedParameter.CheckNames(command, {values.Count});");
        for (var i = 0; i < values.Count; i++)
        {
            var parameter = (method.Dialects & 32) == 0 ? $"\"@zp{i}\"" :
                $"_dialect == {Z}SqlDialectKind.Oracle ? \":zp{i}\" : \"@zp{i}\"";
            text.AppendLine($"            {Z}GeneratedParameter.Add(command, _dialect, {parameter}, {values[i]});");
        }
        text.AppendLine("        }");
        text.AppendLine();
        if (method.NpgsqlBinding != NpgsqlBindingKind.None)
            PostgresBinding(text, method, values);
        if (SingleText(method)) TextBinding(text, method);
        if (!method.Int32Pair)
        {
            text.AppendLine($"        internal void Rebind({Z}PreparedParameters p)");
            text.AppendLine("        {");
            if (method.CheckAfterRead)
                text.AppendLine("            p.CheckLayout();");
            for (var i = 0; i < values.Count; i++)
                text.AppendLine($"            p.Set({i}, {values[i]});");
            text.AppendLine("        }");
        }
        if (method.Dapper)
        {
            text.AppendLine();
            text.AppendLine("        public void AddParameters(global::System.Data.IDbCommand command, global::Dapper.SqlMapper.Identity identity)");
            text.AppendLine("        {");
            text.AppendLine($"            _ = __{method.Name}.GetSql(_dialect);");
            text.AppendLine("            Apply(command);");
            text.AppendLine("        }");
        }
        text.AppendLine("    }");
    }

    public static string Plan(IEnumerable<Output> outputs)
    {
        var text = new StringBuilder("#if false\n|# ZenPredicator plan\n");
        foreach (var output in outputs)
        {
            if (output.Plan.Length > 0)
                text.Append(output.Plan);
        }
        return text.AppendLine("#endif").ToString();
    }

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, true);
    private static string SqlForPlan(string sql)
    {
        var fence = "`";
        while (sql.Contains(fence))
            fence += "`";
        return $"{fence} {SymbolDisplay.FormatLiteral(sql, false)} {fence}";
    }
    private static string Identifier(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
    private static string Qualified(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;
    private static StringBuilder Header(string ns)
    {
        var text = new StringBuilder("#nullable enable\n");
        if (ns.Length > 0)
            text.AppendLine($"namespace {ns};").AppendLine();
        return text;
    }
}
