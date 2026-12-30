using System.Collections.Immutable;
using System.Text;

namespace ZenPredicator.SourceGenerator;

internal static partial class Emitter
{
    private static readonly (int Flag, string Kind)[] DialectKinds =
    [
        (1, "SqlServer"), (2, "PostgreSql"), (4, "Sqlite"), (8, "MySql"), (16, "MariaDb"), (32, "Oracle")
    ];

    private static Output OptionalPredicate(PredicateModel method)
    {
        var slots = method.Slots.Items;
        var count = slots.Count(s => s.Optional);
        var text = Header(method.Namespace);
        var plan = new StringBuilder($"|## {method.Class}.{method.Name}\n");
        text.AppendLine($"static partial class {Identifier(method.Class)}");
        text.AppendLine("{");
        if (count > 3 || slots.Any(s => s.Operation != "Contains" && s.Field.Type != "int"))
        {
            plan.AppendLine("|- Dynamic filter with optional conditions");
            Document(text, 4, "Binds the mandatory and specified optional conditions.");
            text.AppendLine($"    {method.Access} static {Z}SqlPredicateResult {Identifier(method.Name)}({method.Args} values, {Z}SqlDialect dialect)");
            text.AppendLine("    {");
            text.AppendLine($"        var filter = {Z}Filter.For<{method.Type}>();");
            foreach (var slot in slots)
            {
                var op = slot.Operation + (slot.Optional ? "IfSpecified" : "");
                var value = Member(method, "values", slot.Argument!);
                if (slot.Operation == "Contains" && !slot.Optional)
                    value += " ?? throw new global::System.ArgumentNullException(\"value\")";
                text.AppendLine($"        filter = {Z}FilterExtensions.{op}(filter, {method.Type}Fields.{Identifier(slot.Field.Name)}, {value});");
            }
            if (method.Dialects != 63)
            {
                var allowed = string.Join(" or ", DialectKinds.Where(d => (method.Dialects & d.Flag) != 0)
                    .Select(d => Z + "SqlDialectKind." + d.Kind));
                text.AppendLine($"        if (dialect?.Kind is not ({allowed})) throw new {Z}ZenPredicatorTranslationException(\"This SQL dialect was not generated.\");");
            }
            text.AppendLine($"        return {Z}SqlCompiler.ToSql(filter, dialect);");
        }
        else
        {
            var name = method.Name + "Predicate";
            Document(text, 4, "Binds the mandatory and specified optional conditions.");
            text.AppendLine($"    {method.Access} static {name} {Identifier(method.Name)}({method.Args} values, {Z}SqlDialect dialect) => new(values, dialect);");
            text.AppendLine();
            Document(text, 4, "Holds the SQL predicate and its parameter values.");
            text.AppendLine($"    {method.Access} readonly struct {name}");
            text.AppendLine("    {");
            text.AppendLine($"        private readonly {Z}SqlDialectKind _dialect;");
            foreach (var slot in slots)
                text.AppendLine($"        private readonly {(slot.Operation == "Contains" ? "string?" : slot.Type)} _v{slot.Slot};");
            text.AppendLine("        private readonly string? _text;");
            Document(text, 8, "Gets the parameterized SQL predicate.");
            text.AppendLine("        public string Text => _text ?? throw new global::System.InvalidOperationException(\"Uninitialized predicate.\");");
            text.AppendLine();
            text.AppendLine($"        internal {name}({method.Args} values, {Z}SqlDialect dialect)");
            text.AppendLine("        {");
            foreach (var slot in slots)
            {
                var value = Member(method, "values", slot.Argument!);
                if (slot.Operation == "Contains" && !slot.Optional)
                    value += " ?? throw new global::System.ArgumentNullException(\"value\")";
                text.AppendLine($"            _v{slot.Slot} = {value};");
            }
            text.AppendLine($"            _dialect = dialect?.Kind ?? throw new {Z}ZenPredicatorTranslationException(\"Unsupported SQL dialect.\");");
            var bits = slots.Where(s => s.Optional).Select((s, i) => $"(_v{s.Slot} is null ? 0 : {1 << i})");
            text.AppendLine($"            var mask = {string.Join(" | ", bits)};");
            var shapes = new PredicateModel[1 << count];
            for (var mask = 0; mask < shapes.Length; mask++)
            {
                var bit = 0;
                var active = slots.Where(s => !s.Optional || (mask & (1 << bit++)) != 0)
                    .Select((s, i) => s with { Slot = i, Nullable = false }).ToImmutableArray();
                shapes[mask] = method with { Slots = new(active) };
            }
            var groups = DialectKinds.Where(d => (method.Dialects & d.Flag) != 0)
                .GroupBy(d => new EquatableArray<string>(shapes.Select(s => TemplateSql(s, d.Flag)).ToImmutableArray())).ToArray();
            text.AppendLine("            var offset = _dialect switch");
            text.AppendLine("            {");
            for (var i = 0; i < groups.Length; i++)
            {
                var kinds = string.Join(" or ", groups[i].Select(d => Z + "SqlDialectKind." + d.Kind));
                text.AppendLine($"                {kinds} => {i * shapes.Length},");
            }
            text.AppendLine($"                _ => throw new {Z}ZenPredicatorTranslationException(\"This SQL dialect was not generated.\")");
            text.AppendLine("            };");
            text.AppendLine("            _text = (offset + mask) switch");
            text.AppendLine("            {");
            for (var i = 0; i < groups.Length; i++)
            {
                var kinds = string.Join(", ", groups[i].Select(d => d.Kind));
                for (var mask = 0; mask < shapes.Length; mask++)
                {
                    var sql = groups[i].Key.Items[mask];
                    text.AppendLine($"                {i * shapes.Length + mask} => {Literal(sql)},");
                    plan.AppendLine($"|- {mask} {kinds} {SqlForPlan(sql)}");
                }
            }
            text.AppendLine("                _ => throw new global::System.InvalidOperationException()");
            text.AppendLine("            };");
            foreach (var slot in slots.Where(s => s.Operation == "Contains"))
            {
                var field = "_v" + slot.Slot;
                text.AppendLine($"            if ({field} is not null) {field} = {Z}SqlPattern.Escape({field}, {Z}StringMatchKind.Contains, _dialect);");
            }
            text.AppendLine("        }");
            text.AppendLine();
            Document(text, 8, "Adds the predicate parameters to the command.");
            text.AppendLine("        public void ApplyTo(global::System.Data.IDbCommand command)");
            text.AppendLine("        {");
            text.AppendLine("            _ = Text;");
            text.AppendLine($"            {Z}GeneratedParameter.CheckNames(command, {slots.Length});");
            text.AppendLine("            var index = 0;");
            foreach (var slot in slots)
            {
                var field = "_v" + slot.Slot;
                var guard = slot.Optional ? $"if ({field} is {{ }} v{slot.Slot}) " : "";
                var value = slot.Optional ? "v" + slot.Slot : field;
                if (slot.Operation == "Contains")
                    text.AppendLine($"            {guard}{Z}GeneratedParameter.Add(command, _dialect, Name(index++), {value});");
                else
                    text.AppendLine($"            {guard}AddInteger(command, Name(index++), {value});");
            }
            text.AppendLine("        }");
            if (slots.Any(s => s.Operation != "Contains"))
            {
                text.AppendLine();
                text.AppendLine("        private static void AddInteger(global::System.Data.IDbCommand command, string name, int value)");
                text.AppendLine("        {");
                text.AppendLine("            var parameter = command.CreateParameter();");
                text.AppendLine("            parameter.ParameterName = name;");
                text.AppendLine("            parameter.Value = value;");
                text.AppendLine("            command.Parameters.Add(parameter);");
                text.AppendLine("        }");
            }
            text.AppendLine();
            text.AppendLine("        private string Name(int index) => index switch");
            text.AppendLine("        {");
            for (var i = 0; i < slots.Length; i++)
            {
                var oracle = (method.Dialects & 32) == 0 ? "" : $"_dialect == {Z}SqlDialectKind.Oracle ? \":zp{i}\" : ";
                text.AppendLine($"            {i} => {oracle}\"@zp{i}\",");
            }
            text.AppendLine("            _ => throw new global::System.ArgumentOutOfRangeException(nameof(index))");
            text.AppendLine("        };");
        }
        text.AppendLine("    }");
        text.AppendLine("}");
        return new(Qualified(method.Namespace, method.Class) + "." + method.Name, Finish(text), plan.ToString());
    }
}
