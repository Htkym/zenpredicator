using System.Globalization;

namespace ZenPredicator.SourceGenerator;

internal static partial class Emitter
{
    private static string Quote(string identifier, int dialect) => dialect switch
    {
        1 => $"[{identifier.Replace("]", "]]")}]",
        8 or 16 => $"`{identifier.Replace("`", "``")}`",
        _ => $"\"{identifier.Replace("\"", "\"\"")}\""
    };

    private static string Parameter(int index, int dialect) =>
        (dialect == 32 ? ":zp" : "@zp") + index.ToString(CultureInfo.InvariantCulture);

    private static string TemplateSql(PredicateModel method, int dialect)
    {
        var slots = method.Slots.Items;
        var predicate = string.Join(" AND ", slots.Select(s => ConditionSql(s, dialect)));
        if (method.Query is not { } query) return predicate;

        var table = Quote(query.Table, dialect);
        if (query.Schema is { } schema) table = Quote(schema, dialect) + "." + table;
        var projection = string.Join(", ", query.Select.Items.Select(p => Quote(p.Column, dialect)));
        var order = query.Order.Items.Length == 0 ? "" : " ORDER BY " +
            string.Join(", ", query.Order.Items.Select(s => OrderSql(s, dialect)));
        var next = slots.Sum(s => s.Width);
        var offset = query.Skip is null ? null : Parameter(next++, dialect);
        var limit = query.Take is null ? null : Parameter(next, dialect);
        var page = "";
        if (dialect is 1 or 32)
        {
            if (offset != null || limit != null) page = $" OFFSET {offset ?? "0"} ROWS";
            if (limit != null)
            {
                if (dialect == 1)
                {
                    predicate += $" AND {limit} > 0";
                    limit = $"(CASE WHEN {limit} = 0 THEN 1 ELSE {limit} END)";
                }
                page += $" FETCH NEXT {limit} ROWS ONLY";
            }
        }
        else
        {
            if (limit != null) page = " LIMIT " + limit;
            else if (offset != null && dialect != 2) page = dialect == 4 ? " LIMIT -1" : " LIMIT 18446744073709551615";
            if (offset != null) page += " OFFSET " + offset;
        }
        return $"SELECT {projection} FROM {table} WHERE {predicate}{order}{page}";
    }

    private static string OrderSql(SortModel order, int dialect)
    {
        var column = Quote(order.Field.Column, dialect);
        if (dialect == 4 && order.Decimal) column += " COLLATE EF_DECIMAL";
        var clause = column + (order.Direction == "Descending" ? " DESC" : " ASC");
        if (order.Nulls == "DialectDefault") return clause;
        var first = order.Nulls == "NullsFirst";
        if (dialect is 2 or 4 or 32) return clause + (first ? " NULLS FIRST" : " NULLS LAST");
        return $"CASE WHEN {column} IS NULL THEN {(first ? "0 ELSE 1" : "1 ELSE 0")} END, {clause}";
    }

    private static string ConditionSql(ConditionModel slot, int dialect)
    {
        var col = Quote(slot.Field.Column, dialect);
        var arg = Parameter(slot.Slot, dialect);
        var upper = Parameter(slot.Slot + 1, dialect);
        switch (slot.Operation)
        {
            case "Contains":
            case "StartsWith":
            case "EndsWith":
                return $"{col} LIKE {arg} ESCAPE '{(dialect is 8 or 16 ? "!" : "\\")}'";
            case "Between":
                return slot.Storage == "decimal" && dialect == 4
                    ? $"(ef_compare({col}, {arg}) >= 0 AND ef_compare({col}, {upper}) <= 0)"
                    : $"{col} BETWEEN {arg} AND {upper}";
            case "In":
            case "NotIn":
                var negative = slot.Operation == "NotIn";
                var set = dialect == 2
                    ? $"{col} {(negative ? "<> ALL" : "= ANY")}({arg})"
                    : $"{col}{(negative ? " NOT" : "")} IN ({SetValues(slot.Storage, arg, dialect)})";
                return slot.Field.Nullable
                    ? $"(({col} IS NOT NULL AND {set}) OR ({col} IS NULL AND {upper} = {(negative ? 0 : 1)}))"
                    : set;
        }
        bool ne = slot.Operation == "NotEqual";
        if (!slot.Field.Nullable && !slot.Nullable) return $"{col} {(ne ? "<>" : "=")} {arg}";
        if (dialect == 2) return $"{col} IS {(ne ? "" : "NOT ")}DISTINCT FROM {arg}";
        if (dialect == 4) return $"{col} IS {(ne ? "NOT " : "")}{arg}";
        if (dialect is 8 or 16) return (ne ? "NOT " : "") + $"({col} <=> {arg})";
        if (!ne) return $"({col} = {arg} OR ({col} IS NULL AND {arg} IS NULL))";
        return slot.Nullable
            ? $"(({col} <> {arg} OR {col} IS NULL OR {arg} IS NULL) AND NOT ({col} IS NULL AND {arg} IS NULL))"
            : $"({col} <> {arg} OR {col} IS NULL)";
    }

    private static string SetValues(string storage, string arg, int dialect)
    {
        if (dialect == 1)
            return $"SELECT CAST([value] AS {(storage == "text" ? "nvarchar(max)" : storage)}) FROM OPENJSON({arg})";
        if (dialect == 4) return $"SELECT value FROM json_each({arg})";
        var type = dialect == 32
            ? storage == "text" ? "VARCHAR2(4000)" : "NUMBER(19)"
            : storage == "text" ? "VARCHAR(4000)" : "BIGINT";
        return $"SELECT zv FROM JSON_TABLE({arg}, '$[*]' COLUMNS (zv {type} PATH '$' ERROR ON ERROR)) zp_values";
    }
}
