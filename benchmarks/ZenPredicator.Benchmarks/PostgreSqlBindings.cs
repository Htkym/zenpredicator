using System.Data;
using Npgsql;
using NpgsqlTypes;
using static ZenPredicator.Benchmarks.Workload;

namespace ZenPredicator.Benchmarks;

internal sealed partial class SqlCases
{
    private IEnumerable<Workload> PostgreSqlBindings()
    {
        var query = OrderQueries.SelectIds();
        const SqlDialectKind dialect = SqlDialectKind.PostgreSql;
        var sql = query.GetSql(dialect);
        var normal = new NpgsqlCommand();
        var typed = new NpgsqlCommand();
        var setup = new NpgsqlCommand();
        _commands.Add(normal);
        _commands.Add(typed);
        _commands.Add(setup);
        var general = query.Prepare(normal, dialect);
        var generated = OrderQueries.SelectIdsParameters.Prepare(typed);
        var a = normal.Parameters[0];
        var b = normal.Parameters[1];
        var x = (NpgsqlParameter<int>)typed.Parameters[0];
        var y = (NpgsqlParameter<int>)typed.Parameters[1];
        int sequence = 0;
        int Next() => sequence = (sequence + 1) & 65535;
        void Check(int _, NpgsqlCommand command)
        {
            var p = command.Parameters;
            Data.Ensure(command.CommandText == sql && p.Count == 2 && p[0].ParameterName == "@zp0" && p[1].ParameterName == "@zp1"
                && Equals(p[0].Value, sequence) && Equals(p[1].Value, -sequence));
        }

        yield return Create("P08-pg-object", "Hand", _ =>
        {
            int value = Next();
            a.Value = value;
            b.Value = -value;
            return normal;
        }, Check);
        yield return Create("P08-pg-object", "ZenPredicator", _ =>
        {
            int value = Next();
            general.Bind((value, -value));
            return normal;
        }, Check);
        yield return Create("P08-pg-typed", "Hand", _ =>
        {
            int value = Next();
            x.TypedValue = value;
            y.TypedValue = -value;
            return typed;
        }, Check);
        yield return Create("P08-pg-typed", "ZenPredicator", _ =>
        {
            int value = Next();
            generated.Bind((value, -value));
            return typed;
        }, Check);

        foreach (bool useTyped in new[] { false, true })
        {
            var id = useTyped ? "P08-pg-typed-setup" : "P08-pg-object-setup";
            yield return Create(id, "Hand", _ =>
            {
                int value = Next();
                setup.Parameters.Clear();
                setup.CommandText = sql;
                if (useTyped)
                {
                    setup.Parameters.Add(Integer("@zp0", value));
                    setup.Parameters.Add(Integer("@zp1", -value));
                }
                else
                {
                    setup.Parameters.AddWithValue("@zp0", value);
                    setup.Parameters.AddWithValue("@zp1", -value);
                }
                return setup;
            }, Check);
            yield return Create(id, "ZenPredicator", _ =>
            {
                int value = Next();
                setup.Parameters.Clear();
                if (useTyped)
                    OrderQueries.SelectIdsParameters.Prepare(setup).Bind((value, -value));
                else
                    query.Prepare(setup, dialect).Bind((value, -value));
                return setup;
            }, Check);
        }

        static NpgsqlParameter<int> Integer(string name, int value) => new()
        {
            ParameterName = name,
            NpgsqlDbType = NpgsqlDbType.Integer,
            DbType = DbType.Int32,
            DataTypeName = "pg_catalog.int4",
            TypedValue = value
        };
    }
}
