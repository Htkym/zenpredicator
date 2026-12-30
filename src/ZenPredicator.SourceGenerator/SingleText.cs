using System.Text;

namespace ZenPredicator.SourceGenerator;

internal static partial class Emitter
{
    private static bool SingleText(PredicateModel method) =>
        method.Query?.Skip is null && method.Query?.Take is null &&
        method.Slots.Items.Length == 1 &&
        method.Slots.Items[0] is { Type: "string" or "string?", Operation: "Equal" or "NotEqual" };

    private static void TextBinding(StringBuilder text, PredicateModel method)
    {
        var plan = "__" + method.Name;
        const string args = "(global::System.Data.IDbCommand command, " + Z + "SqlDialectKind dialect)";
        Document(text, 8, "Prepares the text parameter for one command.");
        text.AppendLine($"        public static TextBinding PrepareText{args} => new(command, dialect);");
        Document(text, 8, "Binds text values to one prepared command.");
        text.AppendLine("        public readonly struct TextBinding");
        text.AppendLine("        {");
        text.AppendLine($"            private readonly {Z}GeneratedTextSlot _slot;");
        text.AppendLine($"            private readonly {Z}PreparedBinding<{method.Args}>? _fallback;");
        text.AppendLine($"            internal TextBinding{args}");
        text.AppendLine("            {");
        text.AppendLine("                global::System.ArgumentNullException.ThrowIfNull(command);");
        text.AppendLine("                if (command.Parameters.Count != 0)");
        text.AppendLine("                {");
        text.AppendLine($"                    _fallback = {plan}.Prepare(command, dialect);");
        text.AppendLine("                    return;");
        text.AppendLine("                }");
        text.AppendLine($"                var sql = {plan}.GetSql(dialect);");
        text.AppendLine("                _slot = new(command, dialect);");
        if (method.Query is not null)
            text.AppendLine("                command.CommandText = sql;");
        text.AppendLine("            }");
        Document(text, 12, "Updates the prepared text parameter.");
        text.AppendLine($"            public void Bind({method.Args} args)");
        text.AppendLine("            {");
        text.AppendLine("                if (_fallback is not null)");
        text.AppendLine("                {");
        text.AppendLine("                    _fallback.Bind(args);");
        text.AppendLine("                    return;");
        text.AppendLine("                }");
        if (method.CheckAfterRead)
            text.AppendLine("                _slot.CheckLayout();");
        text.AppendLine($"                _slot.Set({Argument(method, method.Slots.Items[0], "args")});");
        text.AppendLine("            }");
        text.AppendLine("        }");
    }
}
