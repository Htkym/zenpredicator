using System.Text;

namespace ZenPredicator.SourceGenerator;

internal static partial class Emitter
{
    private static void PostgresBinding(StringBuilder text, PredicateModel method, List<string> values)
    {
        const string postgres = Z + "SqlDialectKind.PostgreSql";
        var plan = "__" + method.Name;
        const string args = "(global::System.Data.IDbCommand command, " + Z + "SqlDialectKind dialect = " + postgres + ")";
        if (method.NpgsqlBinding == NpgsqlBindingKind.Generic)
        {
            Document(text, 8, "Prepares reusable parameter slots for one command.");
            text.AppendLine($"        public static {Z}PreparedBinding<{method.Args}> Prepare{args} => {plan}.Prepare(command, dialect);");
            Document(text, 8, "Prepares reusable parameter slots for one command.");
            text.AppendLine($"        public static {Z}PreparedBinding<{method.Args}> PrepareValue{args} => {plan}.Prepare(command, dialect);");
            text.AppendLine();
            return;
        }
        Document(text, 8, "Prepares reusable parameter slots for one command.");
        text.AppendLine($"        public static PostgreSqlBinding Prepare{args} => new(command, dialect);");
        Document(text, 8, "Prepares reusable parameter slots for one command.");
        text.AppendLine($"        public static ValueBinding PrepareValue{args} => new(command, dialect);");
        text.AppendLine();

        PostgresBindingType(text, method, values, asValue: false);
        PostgresBindingType(text, method, values, asValue: true);
    }

    private static void PostgresBindingType(StringBuilder text, PredicateModel method, List<string> values,
        bool asValue)
    {
        const string command = "global::Npgsql.NpgsqlCommand";
        const string parameter = "global::Npgsql.NpgsqlParameter<int>";
        const string integer = "global::NpgsqlTypes.NpgsqlDbType.Integer";
        const string dbType = "global::System.Data.DbType.Int32";
        const string typeName = "\"pg_catalog.int4\"";
        const string postgres = Z + "SqlDialectKind.PostgreSql";
        var plan = "__" + method.Name;
        var type = asValue ? "ValueBinding" : "PostgreSqlBinding";
        var kind = asValue ? "readonly struct" : "sealed class";
        Document(text, 8, "Binds argument values to one prepared command.");
        text.AppendLine($"        public {kind} {type}");
        text.AppendLine("        {");
        text.AppendLine(asValue
            ? $"            private readonly {command}? _command;"
            : $"            private readonly {command} _command = null!;");
        text.AppendLine($"            private readonly {Z}PreparedBinding<{method.Args}>? _fallback;");
        for (var i = 0; i < values.Count; i++)
            text.AppendLine($"            private readonly {parameter} _p{i} = null!;");
        text.AppendLine();
        text.AppendLine($"            internal {type}(global::System.Data.IDbCommand command, {Z}SqlDialectKind dialect)");
        text.AppendLine("            {");
        text.AppendLine("                global::System.ArgumentNullException.ThrowIfNull(command);");
        text.AppendLine($"                if (dialect != {postgres} || command is not {command} pg || pg.Parameters.Count != 0)");
        text.AppendLine("                {");
        text.AppendLine($"                    _fallback = {plan}.Prepare(command, dialect);");
        text.AppendLine("                    return;");
        text.AppendLine("                }");
        text.AppendLine("                _command = pg;");
        text.AppendLine("                var parameters = pg.Parameters;");
        for (var i = 0; i < values.Count; i++)
            text.AppendLine($"                parameters.Add(_p{i} = new {parameter} {{ ParameterName = \"@zp{i}\", NpgsqlDbType = {integer}, DbType = {dbType}, DataTypeName = {typeName} }});");
        if (method.Query is not null)
            text.AppendLine($"                pg.CommandText = {plan}.GetSql({postgres});");
        text.AppendLine("            }");
        text.AppendLine();
        Document(text, 12, "Updates the prepared command with a new set of values.");
        text.AppendLine($"            public void Bind({method.Args} args)");
        text.AppendLine("            {");
        text.AppendLine(asValue ? "                if (_command is null)" : "                if (_fallback is not null)");
        text.AppendLine("                {");
        if (asValue)
            text.AppendLine("                    if (_fallback is null) throw new global::System.InvalidOperationException(\"The binding was not initialized.\");");
        text.AppendLine("                    _fallback.Bind(args);");
        text.AppendLine("                    return;");
        text.AppendLine("                }");
        text.AppendLine($"                var values = new {method.Name}Parameters(args, {postgres});");
        text.AppendLine("                var parameters = _command.Parameters;");
        text.AppendLine($"                if (parameters.Count != {values.Count} ||");
        for (var i = 0; i < values.Count; i++)
        {
            var end = i == values.Count - 1 ? ")" : " ||";
            text.AppendLine($"                    !global::System.Object.ReferenceEquals(parameters[{i}], _p{i}) || _p{i}.ParameterName != \"@zp{i}\" ||");
            text.AppendLine($"                    _p{i}.NpgsqlDbType != {integer} || _p{i}.DbType != {dbType} || _p{i}.DataTypeName != {typeName}{end}");
        }
        text.AppendLine($"                    throw new {Z}ZenPredicatorTranslationException(\"The PostgreSQL command parameters changed after preparation.\");");
        for (var i = 0; i < values.Count; i++)
            text.AppendLine($"                _p{i}.TypedValue = values.{values[i]};");
        text.AppendLine("            }");
        text.AppendLine("        }");
        text.AppendLine();
    }
}
