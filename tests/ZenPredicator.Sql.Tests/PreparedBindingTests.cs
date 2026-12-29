using System.Data;
using Microsoft.Data.Sqlite;

namespace ZenPredicator.Sql.Tests;

public sealed class PreparedBindingTests
{
    private static CompiledPredicate<object, T> Plan<T>(int count, Action<PreparedParameters, T> rebind) =>
        new("test", "test", "test", _ => throw new NotSupportedException(),
            (_, _, _) => throw new NotSupportedException(), oracle: "test", parameterCount: count, rebind: rebind);

    private static readonly CompiledPredicate<object, (int Tenant, int Status)> Pair =
        Plan<(int Tenant, int Status)>(2, static (p, args) =>
        {
            p.Set(0, args.Tenant);
            p.Set(1, args.Status);
        });

    [Fact]
    public void ACustomBinderControlsTheOrderEvenForTwoIntegers()
    {
        using var command = new SqliteCommand();
        var plan = Plan<(int First, int Second)>(2, static (p, v) =>
        {
            p.Set(0, v.Second);
            p.Set(1, v.First);
        });
        plan.Prepare(command, SqlDialectKind.Sqlite).Bind((1, 2));
        Assert.Equal(2, command.Parameters[0].Value);
        Assert.Equal(1, command.Parameters[1].Value);
        command.Parameters.Clear();
        plan.PreparePair(command, SqlDialectKind.Sqlite).Bind(3, 4);
        Assert.Equal(4, command.Parameters[0].Value);
        Assert.Equal(3, command.Parameters[1].Value);
    }

    [Fact]
    public void ADeclaredPairRequiresTwoSlotsBeforeAddingAnyParameters()
    {
        using var command = new SqliteCommand();
        var plan = Plan(1, GeneratedParameter.Int32Pair);
        Assert.Throws<ArgumentException>(() => plan.Prepare(command, SqlDialectKind.Sqlite));
        Assert.Empty(command.Parameters);
    }

    [Fact]
    public void ASharedPlanCreatesIndependentBindingsAlongsideExistingParameters()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var a = connection.CreateCommand();
        using var b = connection.CreateCommand();
        a.CommandText = b.CommandText = "SELECT @existing + @zp0 * 100 + @zp1";
        a.Parameters.AddWithValue("@existing", 10);
        b.Parameters.AddWithValue("@existing", 20);
        var first = Pair.Prepare(a, SqlDialectKind.Sqlite);
        var second = Pair.Prepare(b, SqlDialectKind.Sqlite);
        var original = a.Parameters[1];
        first.Bind((1, 2));
        second.Bind((3, 4));
        Assert.Equal(112L, a.ExecuteScalar());
        first.Bind((2, 2));
        Assert.Equal(212L, a.ExecuteScalar());
        first.Bind((2, 5));
        Assert.Equal(215L, a.ExecuteScalar());
        Assert.Equal(324L, b.ExecuteScalar());
        Assert.Same(original, a.Parameters[1]);
    }

    [Fact]
    public void InterleavingCommandsAndExternalValueChangesCannotResurrectOldArguments()
    {
        using var a = new SqliteCommand();
        using var b = new SqliteCommand();
        var first = Pair.Prepare(a, SqlDialectKind.Sqlite);
        var second = Pair.Prepare(b, SqlDialectKind.Sqlite);
        foreach (int id in new[] { int.MinValue, -1, int.MinValue, int.MaxValue, -1, 0, 20, 0 })
        {
            first.Bind((id, ~id));
            second.Bind((~id, id));
            a.Parameters[0].Value = DBNull.Value;
            b.Parameters[1].Value = "external";
            first.Bind((id, ~id));
            second.Bind((~id, id));
            Assert.Equal(id, a.Parameters[0].Value);
            Assert.Equal(~id, a.Parameters[1].Value);
            Assert.Equal(~id, b.Parameters[0].Value);
            Assert.Equal(id, b.Parameters[1].Value);
        }
    }

    [Fact]
    public void PreparationRejectsConflictsBeforeChangingTheCommand()
    {
        using var cmd = new SqliteCommand();
        var existing = cmd.Parameters.AddWithValue(":ZP1", 123);
        Assert.Throws<ZenPredicatorTranslationException>(() => Pair.Prepare(cmd, SqlDialectKind.Sqlite));
        Assert.Same(existing, Assert.Single(cmd.Parameters));
        Assert.Throws<ZenPredicatorTranslationException>(() => Pair.Prepare(cmd, SqlDialectKind.MySql));
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("replace")]
    [InlineData("rename")]
    [InlineData("reorder")]
    [InlineData("external")]
    public void LayoutChangesCannotWriteAnyValues(string change)
    {
        using var cmd = new SqliteCommand();
        cmd.Parameters.AddWithValue("@existing", 2);
        var binding = Pair.Prepare(cmd, SqlDialectKind.Sqlite);
        binding.Bind((7, 1));
        var tenant = cmd.Parameters[1];
        var status = cmd.Parameters[2];
        switch (change)
        {
            case "remove": cmd.Parameters.RemoveAt(2); break;
            case "replace": cmd.Parameters[2] = new SqliteParameter("@zp1", 2); break;
            case "rename": status.ParameterName = "@other"; break;
            case "reorder":
                cmd.Parameters.RemoveAt(2);
                cmd.Parameters.Insert(1, status);
                break;
            case "external": cmd.Parameters[0].ParameterName = "@zp1"; break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        Assert.Throws<ZenPredicatorTranslationException>(() => binding.Bind((8, 3)));
        Assert.Equal(7, tenant.Value);
        Assert.Equal(1, status.Value);
    }

    [Fact]
    public void NullAndLongerStringsDoNotTruncateOrRetainPriorValues()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT @zp0";
        var binding = Plan<string?>(1, static (p, v) => p.Set(0, v)).Prepare(cmd, SqlDialectKind.Sqlite);
        binding.Bind("one");
        Assert.Equal("one", cmd.ExecuteScalar());
        cmd.Parameters[0].Size = 3;
        binding.Bind(null);
        Assert.Equal(DBNull.Value, cmd.ExecuteScalar());
        binding.Bind("longer");
        Assert.Equal("longer", cmd.ExecuteScalar());
    }

    [Fact]
    public void ServerStringMetadataFollowsTheCurrentValue()
    {
        using var cmd = new SqliteCommand();
        var binding = Plan<string?>(2, static (p, v) =>
        {
            p.Set(0, v);
            p.Set(1, v, DbType.AnsiString);
        }).Prepare(cmd, SqlDialectKind.SqlServer);
        binding.Bind(new string('a', 4500));
        Assert.Equal(-1, cmd.Parameters[0].Size);
        Assert.Equal(8000, cmd.Parameters[1].Size);
        binding.Bind(null);
        Assert.Equal(4000, cmd.Parameters[0].Size);
        Assert.Equal(DbType.AnsiString, cmd.Parameters[1].DbType);
        binding.Bind(new string('b', 8001));
        Assert.Equal(-1, cmd.Parameters[1].Size);
        binding.Bind("hi");
        Assert.Equal(4000, cmd.Parameters[0].Size);
        Assert.Equal(8000, cmd.Parameters[1].Size);
    }
}
