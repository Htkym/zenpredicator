using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Npgsql;
using NpgsqlTypes;

namespace ZenPredicator.IntegrationTests;

public sealed class ParityTests
{
    public static bool ContainersEnabled => Environment.GetEnvironmentVariable("ZENPREDICATOR_CONTAINERS") == "1";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void RangeBoundsComeFromOneReadOfTheInput()
    {
        var spec = OrderQueries.Range().ToQuerySpec(new RangeCriteria());
        var matches = spec.Filter.ToExpression().Compile(preferInterpretation: true);
        Assert.Equal(1, Assert.Single(OrdersContext.Seed(), row => matches(row)).Id);
    }

    [Fact]
    public void InheritedRefTenantFiltersExpressionsAndSql()
    {
        CheckInheritedTenant(OrderQueries.ByScopedId(), static (tenant, id) => new ScopedLookup(tenant, id));
        CheckInheritedTenant(OrderQueries.ByStaticLookup(), static (tenant, id) => new StaticLookup(tenant, id));
    }

    private static void CheckInheritedTenant<T>(CompiledPredicate<Order, T> query, Func<int, int, T> create)
    {
        var row = OrdersContext.Seed().First();
        var allowed = create(row.TenantId, row.Id);
        var denied = create(row.TenantId + 1, row.Id);
        Assert.True(query.ToExpression(allowed).Compile(preferInterpretation: true)(row));
        Assert.False(query.ToExpression(denied).Compile(preferInterpretation: true)(row));

        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM (SELECT @id AS Id, @tenant AS TenantId) WHERE " + query.GetSql(SqlDialectKind.Sqlite);
        command.Parameters.AddWithValue("@id", row.Id);
        command.Parameters.AddWithValue("@tenant", row.TenantId);
        var binding = query.Prepare(command, SqlDialectKind.Sqlite);
        binding.Bind(allowed);
        Assert.Equal(1L, command.ExecuteScalar());
        binding.Bind(denied);
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public void AGeneratedIntegerPairIsIsolatedAcrossDriversAndValidatesBothSlots()
    {
        var query = OrderQueries.ExceptId();
        using var pg = new NpgsqlCommand();
        using var sql = new SqlCommand();
        using var local = new SqliteCommand();
        var other = local.Parameters.AddWithValue("@existing", 17);
        var a = query.Prepare(pg, SqlDialectKind.PostgreSql);
        var b = query.Prepare(sql, SqlDialectKind.SqlServer);
        var c = query.Prepare(local, SqlDialectKind.Sqlite);
        a.Bind((1, 2));
        b.Bind((3, 4));
        c.Bind((5, 6));
        pg.Parameters[0].Value = "external";
        a.Bind((1, 7));
        Assert.Equal(1, pg.Parameters[0].Value);
        Assert.Equal(7, pg.Parameters[1].Value);
        Assert.Equal(3, sql.Parameters[0].Value);
        Assert.Equal(4, sql.Parameters[1].Value);
        Assert.Equal(17, other.Value);
        Assert.Equal(5, local.Parameters[1].Value);
        Assert.Equal(6, local.Parameters[2].Value);
        local.Parameters[2].ParameterName = "@renamed";
        Assert.Throws<ZenPredicatorTranslationException>(() => c.Bind((8, 9)));
        Assert.Equal(5, local.Parameters[1].Value);
        Assert.Equal(6, local.Parameters[2].Value);
    }

    [Fact]
    public void PairCopiesUseTheLiveCommandAndRejectReplacedParametersBeforeWriting()
    {
        using var command = new SqliteCommand();
        var binding = OrderQueries.ExceptId().PreparePair(command, SqlDialectKind.Sqlite);
        var copy = binding;
        binding.Bind(1, 7);
        copy.Bind((2, 8));
        command.Parameters[0].Value = DBNull.Value;
        binding.Bind(2, 8);
        Assert.Equal(2, command.Parameters[0].Value);
        Assert.Equal(8, command.Parameters[1].Value);
        command.Parameters[1] = new SqliteParameter("@zp1", 11);
        Assert.Throws<ZenPredicatorTranslationException>(() => copy.Bind(3, 9));
        Assert.Equal(2, command.Parameters[0].Value);
        Assert.Equal(11, command.Parameters[1].Value);
        Assert.Throws<InvalidOperationException>(() => default(PreparedPair).Bind(1, 7));
    }

    [Fact]
    public void IntegerPagingStillValidatesTheLimitBeforeChangingTheTenant()
    {
        using var command = new SqliteCommand();
        var binding = OrderQueries.Cheapest().Prepare(command, SqlDialectKind.Sqlite);
        binding.Bind((1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => binding.Bind((2, -1)));
        Assert.Equal(1, command.Parameters[0].Value);
        Assert.Equal(10, command.Parameters[1].Value);

        command.Parameters.Clear();
        var pair = OrderQueries.Cheapest().PreparePair(command, SqlDialectKind.Sqlite);
        pair.Bind(3, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => pair.Bind(5, -1));
        Assert.Equal(3, command.Parameters[0].Value);
        Assert.Equal(4, command.Parameters[1].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextBindingChecksTheSlotAfterTheGetterAndUpdatesItsSize(bool existing)
    {
        using var command = new SqlCommand();
        if (existing) command.Parameters.AddWithValue("@existing", 7);
        var binding = OrderQueries.WithNoteParameters.PrepareText(command, SqlDialectKind.SqlServer);
        var parameter = command.Parameters[existing ? 1 : 0];
        binding.Bind(new NoteCriteria(new string('a', 4501), static () => { }));
        Assert.Equal(-1, parameter.Size);
        binding.Bind(new NoteCriteria(null, static () => { }));
        Assert.Equal(4000, parameter.Size);
        Assert.Equal(DBNull.Value, parameter.Value);
        int reads = 0;
        Assert.Throws<ZenPredicatorTranslationException>(() => binding.Bind(new NoteCriteria("changed", () =>
        {
            reads++;
            parameter.ParameterName = "@renamed";
        })));
        Assert.Equal(1, reads);
        Assert.Equal(DBNull.Value, parameter.Value);
    }

    [Fact]
    public void LateParameterConflictsLeaveTheOriginalCommandIntact()
    {
        using var command = new SqliteCommand("SELECT :ZP5");
        var existing = command.Parameters.AddWithValue(":ZP5", 73);
        var page = OrderQueries.Page();
        Assert.Throws<ZenPredicatorTranslationException>(() => page.Prepare(command, SqlDialectKind.Sqlite));
        Assert.Throws<ZenPredicatorTranslationException>(() =>
            page.ApplyTo(command, SqlDialectKind.Sqlite, (1, "SO", [null], 1, 2)));
        Assert.Equal("SELECT :ZP5", command.CommandText);
        Assert.Same(existing, Assert.Single(command.Parameters));
        Assert.Equal(73, existing.Value);
    }

    [Theory]
    [InlineData("?zp1")]
    [InlineData("@'zp1'")]
    public void MySqlParameterAliasesConflictBeforeAnyWrite(string alias)
    {
        using var command = new MySqlCommand("SELECT 1");
        var existing = command.Parameters.AddWithValue(alias, 73);
        var query = OrderQueries.MatchingIds();
        var args = new OrderCriteria(1, OrderStatus.New);
        var filter = Filter.For<Order>().Equal(OrderFields.TenantId, 1).Equal(OrderFields.Status, OrderStatus.New);
        Assert.Throws<ZenPredicatorTranslationException>(() => query.Prepare(command, SqlDialectKind.MySql));
        Assert.Throws<ZenPredicatorTranslationException>(() => query.ApplyTo(command, SqlDialectKind.MySql, args));
        Assert.Throws<ZenPredicatorTranslationException>(() => filter.ToSql(SqlDialect.MySql).ApplyTo(command));
        Assert.Equal("SELECT 1", command.CommandText);
        Assert.Same(existing, Assert.Single(command.Parameters));
        Assert.Equal(73, existing.Value);
    }

    [Fact]
    public void TypedValueCopiesValidateTheCommandBeforeChangingTheTenant()
    {
        using var command = new NpgsqlCommand();
        var value = OrderQueries.CheapestParameters.PrepareValue(command);
        var copy = value;
        value.Bind((1, 7));
        var tenant = Assert.IsType<NpgsqlParameter<int>>(command.Parameters[0]);
        tenant.TypedValue = -1;
        copy.Bind((2, 9));
        Assert.Equal(2, tenant.TypedValue);
        command.Parameters[1].DataTypeName = "text";
        Assert.Throws<ZenPredicatorTranslationException>(() => value.Bind((3, 4)));
        Assert.Equal(2, tenant.TypedValue);
        Assert.Equal(9, command.Parameters[1].Value);
        Assert.Throws<InvalidOperationException>(() => default(OrderQueries.CheapestParameters.ValueBinding).Bind((1, 2)));
    }

    [Fact]
    public void PreparedPostgresRejectsMetadataChangesBeforeWritingAnyValue()
    {
        using var command = new NpgsqlCommand();
        var binding = OrderQueries.CheapestParameters.Prepare(command);
        binding.Bind((2, 1));
        var tenant = Assert.IsType<NpgsqlParameter<int>>(command.Parameters[0]);
        var limit = Assert.IsType<NpgsqlParameter<int>>(command.Parameters[1]);
        Assert.Equal(DbType.Int32, tenant.DbType);
        limit.ParameterName = "@other";
        Reject();
        limit.ParameterName = "@zp1";
        limit.DataTypeName = "text";
        Reject();
        limit.DataTypeName = "pg_catalog.int4";
        limit.DbType = DbType.String;
        Reject();
        limit.DbType = DbType.Int32;
        limit.NpgsqlDbType = NpgsqlDbType.Text;
        Reject();
        limit.NpgsqlDbType = NpgsqlDbType.Integer;
        tenant.Value = 100;
        binding.Bind((2, 1));
        Assert.Equal(2, tenant.TypedValue);
        command.Parameters.RemoveAt(1);
        command.Parameters.AddWithValue("@zp1", 1);
        Reject();

        void Reject()
        {
            Assert.Throws<ZenPredicatorTranslationException>(() => binding.Bind((5, 9)));
            Assert.Equal(2, tenant.TypedValue);
            Assert.Equal(1, limit.TypedValue);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BindChecksTheCommandAfterReadingEachArgumentOnce(bool typed)
    {
        using var command = new NpgsqlCommand();
        Action<LookupCriteria> bind = typed
            ? OrderQueries.LookupParameters.Prepare(command).Bind
            : OrderQueries.Lookup().Prepare(command, SqlDialectKind.PostgreSql).Bind;
        bind(new LookupCriteria(7, static () => { }));
        var first = command.Parameters[0];
        var original = first.Value;
        int reads = 0;
        Assert.Throws<ZenPredicatorTranslationException>(() => bind(new LookupCriteria(9, () =>
        {
            reads++;
            command.Parameters.RemoveAt(1);
            command.Parameters.AddWithValue("@zp1", 42);
        })));
        Assert.Equal(1, reads);
        Assert.Equal(original, first.Value);
        Assert.Equal(42, command.Parameters[1].Value);
    }

    [Fact]
    public async Task Sqlite()
    {
        const string connectionString = "Data Source=ParityDb;Mode=Memory;Cache=Shared;Pooling=False";
        await using var anchor = new SqliteConnection(connectionString);
        await anchor.OpenAsync(Cancellation);
        var options = new DbContextOptionsBuilder<OrdersContext>()
            .UseSqlite(connectionString, provider => provider.UseParameterizedCollectionMode(ParameterTranslationMode.Parameter));
        await using var db = new OrdersContext(options.Options);
        await db.Database.EnsureCreatedAsync(Cancellation);
        await Verify(db, SqlDialect.Sqlite);
        var plan = OrderQueries.Cheapest();
        var spec = plan.ToQuerySpec((1, 1));
        var rows = await db.Orders.ApplyProjection(spec).ToArrayAsync(Cancellation);
        Assert.Equal(4, Assert.Single(Assert.Single(rows)));
        var parameters = new OrderQueries.CheapestParameters((1, 1), SqlDialectKind.Sqlite);
        Assert.Equal(4, Assert.Single(await Ids(db, plan.GetSql(SqlDialectKind.Sqlite), parameters)));
        var sql = spec.ToSql(SqlDialect.Sqlite, db.Model.CreateEntityMap<Order>());
        Assert.Equal(4, Assert.Single(await Ids(db, sql.Text, sql.ToDapperParameters())));
    }

    [Fact(Skip = "Set ZENPREDICATOR_CONTAINERS=1 to start PostgreSQL.", SkipUnless = nameof(ContainersEnabled))]
    public async Task PostgreSql()
    {
        await using var server = DatabaseServers.PostgreSql();
        await server.StartAsync(Cancellation);
        var options = new DbContextOptionsBuilder<OrdersContext>().UseNpgsql(server.GetConnectionString());
        await using var db = new OrdersContext(options.Options);
        await db.Database.EnsureCreatedAsync(Cancellation);
        await Verify(db, SqlDialect.PostgreSql);
        var predicate = Filter.For<Order>().Equal(OrderFields.Id, 7).ToSql(SqlDialect.PostgreSql,
            new SqlCompileOptions { ParameterPrefix = "@int", StartIndex = 4 });
        var cast = SqlTemplate.Compile("""SELECT "Id"::int4 FROM "Orders" /*where*/""");
        Assert.Equal(7, Assert.Single(await Ids(db, cast.Apply(predicate), predicate.ToDapperParameters())));
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync(Cancellation);
        await using var command = connection.CreateCommand();
        var binding = OrderQueries.CheapestParameters.Prepare(command);
        binding.Bind((1, 1));
        await command.PrepareAsync(Cancellation);
        Assert.Equal(4, await command.ExecuteScalarAsync(Cancellation));
        binding.Bind((2, 1));
        Assert.Equal(2, await command.ExecuteScalarAsync(Cancellation));

        await using var typed = connection.CreateCommand();
        var value = OrderQueries.CheapestParameters.PrepareValue(typed);
        value.Bind((2, 1));
        await typed.PrepareAsync(Cancellation);
        Assert.Equal(2, await typed.ExecuteScalarAsync(Cancellation));
        value.Bind((1, 1));
        Assert.Equal(4, await typed.ExecuteScalarAsync(Cancellation));

        await using var fallback = connection.CreateCommand();
        OrderQueries.MatchingIdsParameters.Prepare(fallback).Bind(new OrderCriteria(2, OrderStatus.Shipped));
        Assert.All(fallback.Parameters, p => Assert.IsType<NpgsqlParameter>(p));
        Assert.Equal(5, await fallback.ExecuteScalarAsync(Cancellation));
    }

    [Fact(Skip = "Set ZENPREDICATOR_CONTAINERS=1 to start SQL Server.", SkipUnless = nameof(ContainersEnabled))]
    public async Task SqlServer()
    {
        await using var server = DatabaseServers.SqlServer();
        await server.StartAsync(Cancellation);
        foreach (var level in new[] { 160, 150 })
        {
            var connection = new SqlConnectionStringBuilder(server.GetConnectionString()) { InitialCatalog = $"Parity{level}" };
            var options = new DbContextOptionsBuilder<OrdersContext>().UseSqlServer(connection.ConnectionString,
                provider => provider.UseCompatibilityLevel(level).UseParameterizedCollectionMode(ParameterTranslationMode.Parameter));
            await using var db = new OrdersContext(options.Options);
            await db.Database.EnsureCreatedAsync(Cancellation);
            await db.Database.ExecuteSqlRawAsync(level == 160
                ? "ALTER DATABASE [Parity160] SET COMPATIBILITY_LEVEL = 160"
                : "ALTER DATABASE [Parity150] SET COMPATIBILITY_LEVEL = 150", Cancellation);
            var command = new CommandDefinition("SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()", cancellationToken: Cancellation);
            Assert.Equal(level, await db.Database.GetDbConnection().QuerySingleAsync<int>(command));
            await Verify(db, new SqlServerDialect(compatibilityLevel: level));
        }
    }

    private static async Task Verify(OrdersContext db, ISqlDialect dialect)
    {
        var seed = OrdersContext.Seed().ToArray();
        foreach (var order in seed)
        {
            if (order.Id % 4 != 0) order.Lines.Add(new() { Id = 2 * order.Id, Units = order.Id % 4 });
            if (order.Id % 4 == 3) order.Lines.Add(new() { Id = 2 * order.Id + 1, Units = null });
        }
        db.Orders.AddRange(seed);
        await db.SaveChangesAsync(Cancellation);
        db.ChangeTracker.Clear();
        var lines = db.Model.CreateEntityMap<OrderLine>();
        var map = db.Model.CreateEntityMap<Order>(b => b.Collection(o => o.Lines, o => o.Id, l => l.OrderId, lines));
        Assert.Equal(96, await db.Orders.CountAsync(Cancellation));

        string SelectFor(int id)
        {
            var text = db.Orders.Apply(Filter.For<Order>().Equal(OrderFields.Id, id)).ToQueryString();
            return text[text.IndexOf("SELECT", StringComparison.Ordinal)..];
        }

        Assert.Contains('@', SelectFor(19));
        Assert.Equal(SelectFor(19), SelectFor(57));

        var options = new SqlCompileOptions { ParameterLimit = dialect.Kind == SqlDialectKind.Sqlite ? 999 : null };
        foreach (var (name, filter) in Cases(StringMatchOptions.TrimColumn | StringMatchOptions.TrimInput | StringMatchOptions.IgnoreCase))
        {
            TestContext.Current.TestOutputHelper?.WriteLine(name);
            var query = db.Orders.Apply(filter).OrderBy(x => x.Id).Select(x => x.Id);
            var predicate = filter.ToSql(dialect, map, options);
            if (name is "Large IN" or "Large NOT IN")
            {
                string expansion = dialect.Kind switch
                {
                    SqlDialectKind.Sqlite => "json_each",
                    SqlDialectKind.PostgreSql => name == "Large IN" ? "ANY" : "ALL",
                    _ => "OPENJSON"
                };
                Assert.Contains(expansion, predicate.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Single(predicate.Parameters);
            }

            var expected = await query.ToArrayAsync(Cancellation);
            var sql = $"""SELECT "Id" FROM "Orders" {predicate.WhereClause} ORDER BY "Id" """;
            if (name.StartsWith("Binary ", StringComparison.Ordinal))
                Assert.Equal(expected, seed.Where(filter.ToExpression().Compile(true)).Select(x => x.Id));
            Assert.Equal(expected, await Ids(db, sql, predicate.ToDapperParameters()));
        }

        await CheckPreparedSets(db, dialect, map, options, seed);
        await CheckJoin(db, dialect, map);
        await CheckGenerated(db, dialect, map);
        await CheckStaticQueries(db, dialect.Kind, seed);
        await CheckPages(db, dialect, map);
        await CheckCursor(db, dialect, map);
        await CheckCollections(db, dialect, map, seed);
        if (dialect.Kind == SqlDialectKind.SqlServer) await CheckTableParameter(db, dialect, map);
    }

    private static IEnumerable<(string Name, Filter<Order> Filter)> Cases(StringMatchOptions transform)
    {
        var root = Filter.For<Order>();
        yield return ("Id =", root.Equal(x => x.Id, 42));
        yield return ("Id !=", root.NotEqual(x => x.Id, 42));
        yield return ("Id >", root.GreaterThan(x => x.Id, 42));
        yield return ("Id >=", root.GreaterThanOrEqual(x => x.Id, 42));
        yield return ("Id <", root.LessThan(x => x.Id, 42));
        yield return ("Id <=", root.LessThanOrEqual(x => x.Id, 42));
        yield return ("Binary =", root.Equal(OrderFields.BinaryKey, new byte[] { 1, 2 }));
        yield return ("Binary !=", root.NotEqual(OrderFields.BinaryKey, Array.Empty<byte>()));
        byte[]?[] keys = [[1, 2], [], [1, 2]];
        yield return ("Binary IN", OrderFields.BinaryKey.In(FrozenValues.Create(keys)).ToFilter());
        yield return ("Binary NOT IN", root.NotIn(OrderFields.BinaryKey, keys));
        yield return ("Binary with null", root.In(OrderFields.BinaryKey, new byte[]?[] { null, [1, 3] }));
        yield return ("Amount =", root.Equal(x => x.Amount, 0));
        yield return ("Amount !=", root.NotEqual(x => x.Amount, -1));
        yield return ("Amount >", root.GreaterThan(x => x.Amount, 0));
        yield return ("Amount >=", root.GreaterThanOrEqual(x => x.Amount, -1));
        yield return ("Amount <", root.LessThan(x => x.Amount, 0));
        yield return ("Amount <=", root.LessThanOrEqual(x => x.Amount, -1));
        yield return ("NOT nullable", !root.GreaterThan(x => x.Amount, 0));
        yield return ("NOT nested", !root.GreaterThan(x => x.Amount, 0).OrGroup(x => x.IsNull(OrderFields.Note)));
        yield return ("NOT range", !root.Between(x => x.Amount, -2, 2, RangeBounds.Exclusive));
        yield return ("Null", root.Equal(x => x.Note, null));
        yield return ("Not null", root.NotEqual(x => x.Note, null));
        yield return ("Specified null", root.EqualIfSpecified(x => x.Note, Optional<string?>.Specified(null)));
        yield return ("Unspecified", root.Equal(x => x.TenantId, 2).EqualIfSpecified(x => x.Note, Optional<string?>.Unspecified));
        yield return ("Empty string", root.Equal(x => x.Note, ""));
        yield return ("False", root.EqualIfSpecified(x => x.Active, false));
        yield return ("Zero", root.EqualIfSpecified(x => x.Amount, 0));
        yield return ("Decimal", root.GreaterThan(x => x.Price, 99m));
        yield return ("Decimal bounds", root.Between(x => x.Price, 9.75m, 128m));
        yield return ("Owned", root.Equal(x => x.Shipping.Zone, 2));
        yield return ("Complex", root.Equal(x => x.Audit.Source, "retail"));
        yield return ("Guid", root.Equal(x => x.Token, new Guid(18, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10)));
        yield return ("Date", root.Between(x => x.InvoiceDate, new DateOnly(2024, 2, 29), new DateOnly(2024, 3, 1)));
        yield return ("Time", root.Equal(x => x.CreatedAt, new TimeOnly(10, 30, 35, 250)));
        yield return ("Whole seconds", root.Equal(x => x.CreatedAt, new TimeOnly(10, 30, 35)));
        yield return ("Enum", root.Equal(x => x.Status, OrderStatus.Shipped));
        yield return ("Converter", root.Equal(x => x.Stage, OrderStatus.Shipped));
        yield return ("Converter IN", root.In(OrderFields.Stage, OrderStatus.New, OrderStatus.Shipped));
        yield return ("Mapped column", root.Equal(x => x.OrderNumber, "SO-039"));

        var optional = root.AndGroup(x => x.Equal(OrderFields.Active, false).GreaterThan(OrderFields.Id, 8))
            .OrGroup(x => !x.GreaterThan(OrderFields.Amount, 0)).Not().Not();
        yield return ("Scoped", ScopedFilter<Order>.Create(root.Equal(OrderFields.TenantId, 2), optional).Build());

        int[] empty = [];
        int[] large = Enumerable.Range(1, 3000).Select(i => i * 2).ToArray();
        yield return ("Empty IN", root.In(OrderFields.Id, empty));
        yield return ("Empty NOT IN", root.NotIn(OrderFields.Id, empty));
        yield return ("Single IN", root.In(OrderFields.Id, 19));
        yield return ("Single NOT IN", root.NotIn(OrderFields.Id, 19));
        yield return ("IN", root.In(OrderFields.Id, 9, 12, 16));
        yield return ("NOT IN", root.NotIn(OrderFields.Id, 9, 12, 16));
        yield return ("IN nullable", root.In(OrderFields.Amount, 1, -1));
        yield return ("NOT IN nullable", root.NotIn(OrderFields.Amount, 1, -1));
        yield return ("IN null", root.In(OrderFields.Amount, 1, null, -1));
        yield return ("NOT IN null", root.NotIn(OrderFields.Amount, 1, null, -1));
        yield return ("Large IN", root.In(OrderFields.Id, large));
        yield return ("Large NOT IN", root.NotIn(OrderFields.Id, large));

        foreach (var literal in new[] { "%", "_", @"\", "[a-z]", "'", "abc", "Α", "'; DROP TABLE" })
        {
            yield return ($"Contains {literal}", root.Contains(OrderFields.Note, literal));
            yield return ($"StartsWith {literal}", root.StartsWith(OrderFields.Note, literal));
            yield return ($"EndsWith {literal}", root.EndsWith(OrderFields.Note, literal));
        }

        yield return ("Wildcard", root.Like(OrderFields.Note, "a%_"));
        yield return ("NOT contains", !root.Contains(OrderFields.Note, "abc"));
        yield return ("Transform", root.Contains(OrderFields.Note, " AbC ", transform));
    }

    private static async Task CheckCollections(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map, Order[] seed)
    {
        var minimum = Filter.For<OrderLine>().GreaterThan(x => x.Units, 1);
        var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, 1);
        var any = tenant.Any(x => x.Lines, minimum);
        var all = tenant.All(x => x.Lines, minimum);
        var none = !Filter.For<Order>().Any(x => x.Lines, Filter.True<OrderLine>());
        var cases = new (Filter<Order> Predicate, Func<Order, bool> Expected)[]
        {
            (any, x => x.TenantId == 1 && x.Lines.Any(l => l.Units > 1)),
            (all, x => x.TenantId == 1 && x.Lines.All(l => l.Units > 1)),
            (none, x => x.Lines.Count == 0),
            (!all, x => x.TenantId != 1 || x.Lines.Any(l => !(l.Units > 1)))
        };
        foreach (var (predicate, matches) in cases)
        {
            var expected = seed.Where(matches).Select(x => x.Id).Order().ToArray();
            var spec = new QuerySpec<Order>(predicate).OrderByField(OrderFields.Id);
            var sql = spec.SelectFields(OrderFields.Id).ToSql(dialect, map, new() { TableAlias = "o" });
            Assert.Contains("EXISTS", sql.Text, StringComparison.Ordinal);
            Assert.Equal(expected, await Ids(db, sql.Text, sql.ToDapperParameters()));
            Assert.Equal(expected, await db.Orders.Apply(spec).Select(o => o.Id).ToArrayAsync(Cancellation));
        }
    }

    private static async Task CheckCursor(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map)
    {
        var tenant = new QuerySpec<Order>(Filter.For<Order>().Equal(OrderFields.TenantId, 1));
        var seed = OrdersContext.Seed().Where(x => x.TenantId == 1);
        foreach (var nulls in new[] { NullSortOrder.NullsFirst, NullSortOrder.NullsLast })
        {
            var rows = seed.OrderBy(x => x.Amount.HasValue == (nulls == NullSortOrder.NullsFirst))
                .ThenBy(x => x.Amount).ThenBy(x => x.Id).ToArray();
            foreach (int index in new[] { 0, 9, 29, 31 })
            {
                var row = rows[index];
                var expected = rows.Skip(index + 1).Take(6).Select(x => x.Id).ToArray();
                var spec = tenant.SeekAfter(OrderFields.Amount, row.Amount, OrderFields.Id, row.Id, nulls: nulls)
                    .Page(take: 6);
                var sql = spec.SelectFields(OrderFields.Id).ToSql(dialect, map);
                Assert.Equal(expected, await Ids(db, sql.Text, sql.ToDapperParameters()));
                Assert.Equal(expected, await db.Orders.Apply(spec).Select(o => o.Id).ToArrayAsync(Cancellation));
            }
        }
        var descending = tenant.SeekAfter(OrderFields.Id, 13, SortDirection.Descending).Page(take: 3);
        var page = descending.SelectFields(OrderFields.Id).ToSql(dialect, map);
        Assert.Equal(new[] { 10, 7, 4 }, await Ids(db, page.Text, page.ToDapperParameters()));
    }

    private static async Task CheckTableParameter(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map)
    {
        await db.Database.ExecuteSqlRawAsync("CREATE TYPE dbo.OrderIds AS TABLE ([Id] int NOT NULL)", Cancellation);
        var predicate = Filter.For<Order>().In(OrderFields.Id, Enumerable.Range(80, 3000));
        var options = new SqlCompileOptions
        {
            InStrategy = InExpansionStrategy.TableValuedParameter,
            TableParameter = new("Id", static parameter =>
            {
                var sql = (SqlParameter)parameter;
                sql.SqlDbType = SqlDbType.Structured;
                sql.TypeName = "dbo.OrderIds";
            })
        };
        var spec = new QuerySpec<Order>(predicate).OrderByField(OrderFields.Id).SelectFields(OrderFields.Id);
        var result = spec.ToSql(dialect, map, options);
        Assert.Single(result.Parameters);
        Assert.Equal(Enumerable.Range(80, 17), await Ids(db, result.Text, result.ToDapperParameters()));
    }

    private static async Task CheckPreparedSets(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map,
        SqlCompileOptions options, Order[] seed)
    {
        var statement = SqlTemplate.Compile("""SELECT MIN("Id") FROM "Orders" /*where*/""");
        await db.Database.OpenConnectionAsync(Cancellation);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            foreach (var target in new[] { seed[1], seed[65] })
            {
                var ids = Enumerable.Range(target.Id - 1, 3000);
                var sql = Filter.For<Order>().In(OrderFields.Id, ids).Equal(OrderFields.TenantId, target.TenantId)
                    .ToSql(dialect, map, options).PrepareSets();
                if (command.Parameters.Count == 0)
                {
                    command.CommandText = statement.Apply(sql);
                    sql.ApplyTo(command);
                }
                else
                {
                    Assert.Equal(command.CommandText, statement.Apply(sql));
                    sql.Rebind(command);
                }
                Assert.Equal(target.Id, Convert.ToInt32(await command.ExecuteScalarAsync(Cancellation),
                    System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(target.Id, Assert.Single(await Ids(db, command.CommandText, sql.ToDapperParameters())));
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task CheckJoin(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map)
    {
        var filter = Filter.For<Order>().StartsWith(x => x.OrderNumber, "SO-0").NotEqual(x => x.Amount, 0);
        var predicate = filter.ToSql(dialect, map, new SqlCompileOptions { TableAlias = "o" });
        var sql = $"""
            SELECT o."Id" FROM "Orders" o
            JOIN "Orders" j ON j."Id" = o."Id"
            WHERE j."TenantId" = @p0 {predicate.AndClause} ORDER BY o."Id"
            """;
        var expected = await db.Orders.Where(x => x.TenantId == 2).Apply(filter, dialect.Kind)
            .OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Cancellation);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, await Ids(db, sql, new JoinedParameters(predicate.ToDapperParameters())));
    }

    private sealed class JoinedParameters(SqlMapper.IDynamicParameters predicate) : SqlMapper.IDynamicParameters
    {
        public void AddParameters(IDbCommand command, SqlMapper.Identity identity)
        {
            var tenant = command.CreateParameter();
            tenant.ParameterName = "@p0";
            tenant.Value = 2;
            command.Parameters.Add(tenant);
            predicate.AddParameters(command, identity);
        }
    }

    private static async Task CheckGenerated(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map)
    {
        var plain = Filter.For<Order>().Equal(x => x.TenantId, 1).Equal(x => x.Status, OrderStatus.New);
        var generated = Filter.For<Order>().Equal(OrderFields.TenantId, 1).Equal(OrderFields.Status, OrderStatus.New);
        var sql = plain.ToSql(dialect, map);
        var generatedSql = generated.ToSql(dialect, OrderFields.CreateMap());
        Assert.Equal(sql.Text, generatedSql.Text);
        var expected = await db.Orders.Apply(plain).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Cancellation);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, await db.Orders.Apply(generated).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Cancellation));
        var query = $"""SELECT "Id" FROM "Orders" {sql.WhereClause} ORDER BY "Id" """;
        Assert.Equal(expected, await Ids(db, query, generatedSql.ToDapperParameters()));

        var plan = OrderQueries.ByTenantAndStatus();
        var parameters = new OrderCriteria(1, OrderStatus.New);
        var planSql = $"""SELECT "Id" FROM "Orders" WHERE {plan.GetSql(dialect.Kind)} ORDER BY "Id" """;
        var queryWithArgs = db.Orders.Where(plan.ToExpression(parameters)).ToQueryString();
        var changedArgs = db.Orders.Where(plan.ToExpression(new OrderCriteria(2, OrderStatus.Shipped))).ToQueryString();
        Assert.Contains('@', queryWithArgs);
        Assert.Equal(queryWithArgs[queryWithArgs.IndexOf("SELECT", StringComparison.Ordinal)..],
            changedArgs[changedArgs.IndexOf("SELECT", StringComparison.Ordinal)..]);
        var statement = OrderQueries.MatchingIds();
        var result = await Ids(db, statement.GetSql(dialect.Kind), new OrderQueries.MatchingIdsParameters(parameters, dialect.Kind));
        var projection = await db.Orders.ApplyProjection(statement.ToQuerySpec(parameters)).ToArrayAsync(Cancellation);
        Assert.Equal(expected, result);
        Assert.Equal(expected, projection.Select(row => (int)row[0]!));
        Assert.Equal(expected, await db.Orders.Where(plan.ToExpression(parameters)).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Cancellation));
        Assert.Equal(expected, await Ids(db, planSql, new OrderQueries.ByTenantAndStatusParameters(parameters, dialect.Kind)));
    }

    private static async Task CheckStaticQueries(OrdersContext db, SqlDialectKind dialect, Order[] seed)
    {
        var search = OrderQueries.Search();
        var sql = $"""SELECT "Id" FROM "Orders" WHERE {search.GetSql(dialect)} ORDER BY "Id" """;
        foreach (var input in new (int? Amount, string Note)[] { (2, "%_"), (null, "["), (0, @"\"), (2, "'; DROP") })
        {
            var expected = seed.Where(x => x.Amount != input.Amount && x.Note?.Contains(input.Note, StringComparison.Ordinal) == true)
                .Select(x => x.Id).ToArray();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, await Ids(db, sql, new OrderQueries.SearchParameters(input, dialect)));
            Assert.Equal(expected, await db.Orders.Where(search.ToExpression(input)).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Cancellation));
        }

        var exclude = OrderQueries.Exclude();
        sql = $"""SELECT "Id" FROM "Orders" WHERE {exclude.GetSql(dialect)} ORDER BY "Id" """;
        foreach (var items in new int?[][] { [], [null], [-1, 2, 2], [null, 1, -4] })
        {
            var input = ("%", (2, 74), items.ToArray());
            var expected = seed.Where(x => x.Id is >= 2 and <= 74 && x.Note?.EndsWith('%') == true && !items.Contains(x.Amount))
                .Select(x => x.Id).ToArray();
            var bound = new OrderQueries.ExcludeParameters(input, dialect);
            var expression = exclude.ToExpression(input);
            Array.Fill<int?>(input.Item3, 0);
            Assert.Equal(expected, await Ids(db, sql, bound));
            Assert.Equal(expected, await db.Orders.Where(expression).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Cancellation));
        }

        var query = OrderQueries.Page();
        Assert.Contains("order_no", query.GetSql(dialect), StringComparison.Ordinal);
        await db.Database.OpenConnectionAsync(Cancellation);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            await using var portable = db.Database.GetDbConnection().CreateCommand();
            OrderQueries.CheapestParameters.Prepare(portable, dialect).Bind((1, 1));
            await using (var reader = await portable.ExecuteReaderAsync(Cancellation))
            {
                Assert.True(await reader.ReadAsync(Cancellation));
                Assert.Equal(4, reader.GetInt32(0));
                Assert.False(await reader.ReadAsync(Cancellation));
            }
            await using (var integers = db.Database.GetDbConnection().CreateCommand())
            {
                var except = OrderQueries.ExceptId();
                integers.CommandText = $"""SELECT MIN("Id") FROM "Orders" WHERE {except.GetSql(dialect)}""";
                var pair = except.PreparePair(integers, dialect);
                foreach (var tenant in new[] { 1, 2, 1 })
                {
                    pair.Bind(tenant, tenant);
                    var expected = seed.Where(x => x.TenantId == tenant && x.Id != tenant).Min(x => x.Id);
                    Assert.Equal(expected, Convert.ToInt32(await integers.ExecuteScalarAsync(Cancellation),
                        System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            await using (var text = db.Database.GetDbConnection().CreateCommand())
            {
                var notes = OrderQueries.WithNote();
                text.CommandText = $"""SELECT MIN("Id") FROM "Orders" WHERE {notes.GetSql(dialect)}""";
                var byNote = OrderQueries.WithNoteParameters.PrepareText(text, dialect);
                foreach (var note in new string?[] { "O'Neil", null, "100%" })
                {
                    byNote.Bind(new NoteCriteria(note, static () => { }));
                    var expected = seed.Where(x => x.Note == note).Min(x => x.Id);
                    Assert.Equal(expected, Convert.ToInt32(await text.ExecuteScalarAsync(Cancellation),
                        System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            var binding = query.Prepare(command, dialect);
            foreach (var input in new (int Tenant, string Prefix, int?[] Amount, int Offset, int Limit)[]
                { (2, "SO-", [null, -1, 1, 4, 4], 1, 8), (3, "SO-0", [], 0, 2), (1, "SO-", [4], 0, 0), (1, "SO-", [null], 0, 3) })
            {
                var expected = seed.Where(x => x.TenantId == input.Tenant && x.OrderNumber.StartsWith(input.Prefix, StringComparison.Ordinal)
                        && input.Amount.Contains(x.Amount)).OrderBy(x => x.Amount.HasValue).ThenByDescending(x => x.Amount).ThenBy(x => x.Id)
                    .Skip(input.Offset).Take(input.Limit).Select(x => x.Id).ToArray();
                binding.Bind(input);
                var actual = new List<int>();
                await using (var reader = await command.ExecuteReaderAsync(Cancellation))
                    while (await reader.ReadAsync(Cancellation)) actual.Add(reader.GetInt32(0));
                Assert.Equal(expected, actual);
                Assert.Equal(expected, await Ids(db, query.GetSql(dialect), new OrderQueries.PageParameters(input, dialect)));
                var rows = await db.Orders.ApplyProjection(query.ToQuerySpec(input)).ToArrayAsync(Cancellation);
                Assert.Equal(expected, rows.Select(row => (int)row[0]!));
                Assert.Equal(expected.Select(id => seed[id - 1].OrderNumber), rows.Select(row => (string)row[1]!));
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => binding.Bind((1, "SO", [], -1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => query.ToQuerySpec((1, "SO", [], 0, -1)));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task CheckPages(OrdersContext db, ISqlDialect dialect, EntityMap<Order> map)
    {
        var boundary = ScopedFilter<Order>.Create(Filter.For<Order>().Equal(OrderFields.TenantId, 2));
        var seed = OrdersContext.Seed().Where(x => x.TenantId == 2).ToArray();
        var total = await db.Orders.Apply(boundary).CountAsync(Cancellation);
        Assert.Equal(seed.Length, total);
        foreach (var nulls in new[] { NullSortOrder.DialectDefault, NullSortOrder.NullsFirst, NullSortOrder.NullsLast })
        {
            bool nullsFirst = nulls == NullSortOrder.NullsFirst ||
                nulls == NullSortOrder.DialectDefault && dialect.Kind == SqlDialectKind.PostgreSql;
            var ordered = seed.OrderBy(x => x.Amount.HasValue == nullsFirst)
                .ThenByDescending(x => x.Amount).ThenBy(x => x.Id).Select(x => x.Id).ToArray();
            foreach (var (skip, take) in new (int? Skip, int? Take)[] { (0, 32), (4, 12), (31, 10), (32, 1), (3, 0), (10, null), (null, 7) })
            {
                var spec = new QuerySpec<Order>(boundary).OrderByField(OrderFields.Amount, SortDirection.Descending, nulls)
                    .OrderByField(OrderFields.Id).Page(skip, take);
                var expected = ordered.Skip(skip ?? 0).Take(take ?? total).ToArray();
                Assert.Equal(expected, await db.Orders.Apply(spec).Select(x => x.Id).ToArrayAsync(Cancellation));
                var projected = spec.SelectFields(OrderFields.Id);
                var sql = projected.ToSql(dialect, map);
                Assert.Equal(expected, await Ids(db, sql.Text, sql.ToDapperParameters()));
                var rows = await db.Orders.ApplyProjection(projected).ToArrayAsync(Cancellation);
                Assert.Equal(expected, rows.Select(row => (int)Assert.Single(row)!));
            }
        }

        var page = new QuerySpec<Order>(boundary).OrderByField(x => x.Id).Page(4, 12).SelectFields(OrderFields.Note);
        Assert.Throws<ZenPredicatorTranslationException>(() => db.Orders.Apply(page));
        var count = page.ForCount().ToSql(dialect, map);
        var command = new CommandDefinition($"""SELECT COUNT(*) FROM "Orders" {count.WhereClause}""",
            count.ToDapperParameters(), cancellationToken: Cancellation);
        Assert.Equal(total, await db.Database.GetDbConnection().QuerySingleAsync<int>(command));
        Assert.Equal(total, await db.Orders.Apply(page.ForCount()).CountAsync(Cancellation));
    }

    private static async Task<int[]> Ids(OrdersContext db, string sql, object parameters)
    {
        var command = new CommandDefinition(sql, parameters, cancellationToken: Cancellation);
        return (await db.Database.GetDbConnection().QueryAsync<int>(command)).ToArray();
    }
}
