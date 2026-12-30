using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace ZenPredicator.SourceGenerator;

internal static partial class Emitter
{
    private const string Z = "global::ZenPredicator.";
    private static readonly string GeneratedCode =
        $"[global::System.CodeDom.Compiler.GeneratedCode(\"ZenPredicator.SourceGenerator\", \"{typeof(Emitter).Assembly.GetName().Version}\")]";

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
        Document(text, 0, "Provides typed fields for filtering, sorting and projection.");
        text.AppendLine($"{entity.Access} static class {entity.Class}");
        text.AppendLine("{");
        var plan = new StringBuilder($"|## {entity.Class}\n");
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var type = $"{Z}FieldRef<{entity.Type}, {field.Type}>";
            var name = Field(field.Name);
            Document(text, 4, $"Selects the {field.Name} member.");
            text.AppendLine($"    public static readonly {type} {name} =");
            text.AppendLine($"        {type}.Create(static x => x.{Identifier(field.Name)}, isNullable: {(field.Nullable ? "true" : "false")}, generatedFieldId: {i}, columnName: {Literal(field.Column)});");
            plan.AppendLine($"|- {entity.Type}.{field.Name} → {Literal(field.Column)} ({field.Type}, field id {i})");
        }

        if (entity.Sql)
        {
            var holder = Available("__Mapping");
            var instance = Available("Instance");
            text.AppendLine();
            Document(text, 4, "Returns the shared SQL column map.");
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
        return new(Qualified(entity.Namespace, entity.Class), Finish(text), plan.ToString());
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
        Document(text, 4, $"Returns the reusable {name} plan.");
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
            : $"        static args => __{name}Spec.Bind(args).Filter.ToExpression(),");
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
        text.AppendLine(method.Query == null ? ";" : $", __{name}Spec.Bind);");
        text.AppendLine();
        if (method.Query is { } query)
            Specification(text, method, query);
        else
            Expressions(text, method);
        Parameters(text, method, plan);
        text.AppendLine("}");
        return new(Qualified(method.Namespace, method.Class) + "." + name, Finish(text), plan.ToString());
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

    private static void Expressions(StringBuilder text, PredicateModel method)
    {
        const string e = "global::System.Linq.Expressions.Expression";
        const string m = "global::System.Linq.Expressions.MemberExpression";
        const string fieldInfo = "global::System.Reflection.FieldInfo";
        var slots = method.Slots.Items;
        text.AppendLine($"    private static class __{method.Name}Expressions");
        text.AppendLine("    {");
        text.AppendLine($"        private sealed class __Frame({method.Args} args)");
        text.AppendLine("        {");
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            var arg = Argument(method, slot, "args");
            if (slot.Operation is "In" or "NotIn")
                arg = $"({slot.Type.TrimEnd('?')}){arg}.Clone()";
            text.AppendLine($"            public readonly {slot.Type} V{i} = {arg};");
        }
        text.AppendLine("        }");
        text.AppendLine($"        private static {m} Member<T, TValue>({e}<global::System.Func<T, TValue>> selector) => ({m})selector.Body;");
        text.AppendLine($"        private static readonly global::System.Linq.Expressions.ParameterExpression X = {e}.Parameter(typeof({method.Type}), \"x\");");
        text.AppendLine($"        private static readonly global::System.Collections.ObjectModel.ReadOnlyCollection<global::System.Linq.Expressions.ParameterExpression> Parameters = {e}.RuntimeVariables(X).Variables;");
        var body = new StringBuilder();
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            var field = slot.Field.Type;
            var x = $"X{i}";
            var v = $"{e}.Field(frame, V{i})";
            text.AppendLine($"        private static readonly {m} {x} = Member(static ({method.Type} x) => x.{Identifier(slot.Field.Name)}).Update(X);");
            text.AppendLine($"        private static readonly {fieldInfo} V{i} = ({fieldInfo})Member(static (__Frame f) => f.V{i}).Member;");
            string condition;
            switch (slot.Operation)
            {
                case "Between":
                    string Bound(int n)
                    {
                        text.AppendLine($"        private static readonly {m} B{i}_{n} = Member(static (__Frame f) => f.V{i}.Item{n});");
                        var bound = $"B{i}_{n}.Update({v})";
                        return slot.Field.Nullable ? $"{e}.Convert({bound}, typeof({field}))" : bound;
                    }
                    condition = $"{e}.AndAlso({e}.GreaterThanOrEqual({x}, {Bound(1)}), {e}.LessThanOrEqual({x}, {Bound(2)}))";
                    break;
                case "In" or "NotIn":
                    text.AppendLine($"        private static readonly global::System.Reflection.MethodInfo M{i} = ((global::System.Func<global::System.Collections.Generic.IEnumerable<{field}>, {field}, bool>)global::System.Linq.Enumerable.Contains<{field}>).Method;");
                    condition = $"{e}.Call(M{i}, {v}, {x})";
                    if (slot.Operation == "NotIn") condition = $"{e}.Not({condition})";
                    break;
                case "Contains" or "StartsWith" or "EndsWith":
                    text.AppendLine($"        private static readonly global::System.Reflection.MethodInfo M{i} = ((global::System.Func<string, bool>)string.Empty.{slot.Operation}).Method;");
                    text.AppendLine($"        private static readonly {e} Present{i} = {e}.NotEqual({x}, {e}.Constant(null, typeof(string)));");
                    condition = $"{e}.AndAlso(Present{i}, {e}.Call({x}, M{i}, {v}))";
                    break;
                default:
                    if (slot.Field.Nullable && !slot.Nullable && field != "string?" && field != "string")
                        v = $"{e}.Convert({v}, typeof({field}))";
                    condition = $"{e}.{slot.Operation}({x}, {v})";
                    break;
            }
            body.AppendLine(i == 0 ? $"            {e} body = {condition};"
                : $"            body = {e}.AndAlso(body, {condition});");
        }
        text.AppendLine($"        internal static {e}<global::System.Func<{method.Type}, bool>> Bind({method.Args} args)");
        text.AppendLine("        {");
        text.AppendLine($"            var frame = {e}.Constant(new __Frame(args));");
        text.Append(body);
        text.AppendLine($"            return {e}.Lambda<global::System.Func<{method.Type}, bool>>(body, Parameters);");
        text.AppendLine("        }");
        text.AppendLine("    }");
    }

    private static void Specification(StringBuilder text, PredicateModel method, QueryModel query)
    {
        text.AppendLine($"    private static class __{method.Name}Spec");
        text.AppendLine("    {");
        var fields = method.Slots.Items.Select(s => s.Field).Concat(query.Order.Items.Select(o => o.Field))
            .Concat(query.Select.Items).Distinct().Select((field, i) => (field, i))
            .ToDictionary(item => item.field, item => $"F{item.i}");
        string Field(PropertyModel field) => fields[field];
        foreach (var field in fields.Keys)
            text.AppendLine($"        private static readonly {Z}FieldRef<{method.Type}, {field.Type}> {Field(field)} = {Z}EntityExpressionParser.Parse<{method.Type}, {field.Type}>(static x => x.{Identifier(field.Name)});");
        text.AppendLine($"        internal static {Z}QuerySpec<{method.Type}> Bind({method.Args} args)");
        text.AppendLine("        {");
        text.AppendLine($"            var filter = {Z}Filter.For<{method.Type}>();");
        foreach (var slot in method.Slots.Items)
        {
            var member = Field(slot.Field);
            var value = Argument(method, slot, "args");
            if (slot.Operation == "Between")
            {
                text.AppendLine($"            var range{slot.Slot} = {value};");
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
            text.AppendLine($"            filter = filter.{slot.Operation}({member}, {values});");
        }
        text.AppendLine($"            return new {Z}QuerySpec<{method.Type}>(filter)");
        foreach (var order in query.Order.Items)
            text.AppendLine($"                .OrderByField({Field(order.Field)}, {Z}SortDirection.{order.Direction}, {Z}NullSortOrder.{order.Nulls})");
        if (query.Skip != null || query.Take != null)
        {
            string Page(string? name) => name is null ? "null" : Member(method, "args", name);
            text.AppendLine($"                .Page({Page(query.Skip)}, {Page(query.Take)})");
        }
        text.AppendLine($"                .SelectFields({string.Join(", ", query.Select.Items.Select(Field))});");
        text.AppendLine("        }");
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
        Document(text, 4, $"Snapshots the parameters for {method.Name}.");
        text.AppendLine($"    {(method.Dapper || method.NpgsqlBinding != NpgsqlBindingKind.None || SingleText(method) ? method.Access : "private")} readonly struct {name}");
        if (method.Dapper) text.AppendLine("        : global::Dapper.SqlMapper.IDynamicParameters");
        text.AppendLine("    {");
        text.AppendLine($"        private readonly {Z}SqlDialectKind _dialect;");
        for (var i = 0; i < fields.Count; i++)
            text.AppendLine($"        private readonly {fields[i].Type} _v{i};");
        text.AppendLine();
        Document(text, 8, "Captures values for the selected SQL dialect.");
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
            Document(text, 8, "Adds the captured values to a Dapper command.");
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
        var text = SourceBuffer().Append("#if false\n|# ZenPredicator plan\n");
        foreach (var output in outputs)
        {
            if (output.Plan.Length > 0)
                text.Append(output.Plan);
        }
        return Finish(text.AppendLine("#endif"));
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
    private static void Document(StringBuilder text, int indent, string summary)
    {
        text.Append(' ', indent).Append("/// <summary>").Append(summary).AppendLine("</summary>");
        text.Append(' ', indent).AppendLine(GeneratedCode);
    }

    private static StringBuilder? _sourceBuffer;

    private static StringBuilder SourceBuffer() => Interlocked.Exchange(ref _sourceBuffer, null) ?? new StringBuilder();

    private static string Finish(StringBuilder text)
    {
        var source = text.ToString();
        if (text.Capacity <= 16384)
            Interlocked.Exchange(ref _sourceBuffer, text.Clear());
        return source;
    }

    private static StringBuilder Header(string ns)
    {
        var text = SourceBuffer();
        text.Append("// <auto-generated/>\n#nullable enable\n");
        if (ns.Length > 0)
            text.AppendLine($"namespace {ns};").AppendLine();
        return text;
    }
}
