using System.Data;
using System.Runtime.CompilerServices;
using CsCheck;
using Microsoft.Data.Sqlite;

namespace ZenPredicator.Sql.Tests;

public sealed class SqlTests
{
    private sealed record Row(int Id, int? Score, string? Name);
    private sealed record Unsigned(uint Id);
    private sealed record Payload(byte[] Data, byte Kind, TimeOnly Time, DateTimeOffset Stamp);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplateKeepsAFollowingTenantConditionOutsideTheDisjunction(bool compiled)
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var cmd = db.CreateCommand();
        var filter = Filter.For<Row>().Equal(Id, 1).OrEqual(Id, 2).ToSql(SqlDialect.Sqlite);
        const string template = "SELECT COUNT(*) FROM (SELECT 1 AS id, 7 AS tenant) /*where*/ AND tenant=@tenant";
        cmd.CommandText = compiled ? SqlTemplate.Compile(template).Apply(filter) : SqlTemplate.Apply(template, filter);
        cmd.Parameters.AddWithValue("@tenant", 8);
        filter.ApplyTo(cmd);
        Assert.Equal(0L, cmd.ExecuteScalar());
    }

    [Fact]
    public void RebindingALongerValueCannotInheritATruncatingSize()
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var cmd = db.CreateCommand();
        var map = new EntityMapBuilder<Row>().Column(x => x.Name, "name", size: 3).Build();
        SqlPredicateResult Match(string value) => Filter.For<Row>().Equal(x => x.Name, value).ToSql(SqlDialect.Sqlite, map);
        Match("hi").ApplyTo(cmd);
        cmd.CommandText = "SELECT @zp0";
        Match("abcd").Rebind(cmd);
        Assert.Equal("abcd", cmd.ExecuteScalar());
    }

    [Fact]
    public void MutableBinaryParametersAreIsolatedAtBothBoundaries()
    {
        var map = new EntityMapBuilder<Payload>().Column(x => x.Data, "content").Build();
        byte[] data = [1, 2, 3];
        var predicate = Filter.For<Payload>().Equal(x => x.Data, data).ToSql(SqlDialect.Sqlite, map);
        var raw = Filter.For<Payload>().RawSql("content = {0}", data).ToSql(SqlDialect.Sqlite);
        data[1] = 55;
        foreach (var result in new[] { predicate, raw })
        {
            var bytes = Assert.IsType<byte[]>(result.Parameters[0].Value);
            Assert.Equal(2, bytes[1]);
            bytes[2] = 33;
            using var command = new SqliteCommand();
            result.ApplyTo(command);
            Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<byte[]>(command.Parameters[0].Value));
        }
    }

    [Fact]
    public void PostgresArrayConversionVisitsEachValueOnceInOrder()
    {
        int calls = 0;
        var map = new EntityMapBuilder<Row>().Column(Id, "id", DbType.Int32,
            valueConverter: value => (int)value! + ++calls).Build();
        var sql = Filter.For<Row>().In(Id, 3, 7, 3).ToSql(SqlDialect.PostgreSql, map);

        Assert.Equal(new[] { 4, 9, 6 }, Assert.IsType<int[]>(sql.Parameters[0].Value));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void PostgresByteSetsBindAsSmallintArrays()
    {
        var map = new EntityMapBuilder<Payload>().Column(x => x.Kind, "kind").Build();
        var sql = Filter.For<Payload>().In(x => x.Kind, new byte[] { 0, 128, 255 }).ToSql(SqlDialect.PostgreSql, map);
        Assert.Equal(new short[] { 0, 128, 255 }, Assert.IsType<short[]>(sql.Parameters[0].Value));
    }

    [Fact]
    public void SqliteJsonTemporalValuesMatchProviderStorage()
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        var map = new EntityMapBuilder<Payload>().Column(x => x.Time, "clock").Column(x => x.Stamp, "stamp").Build();
        foreach (var time in new[] { new TimeOnly(10, 30, 35), new TimeOnly(10, 30, 35, 250) })
        {
            var stamp = new DateTimeOffset(new DateOnly(2025, 1, 15), time, TimeSpan.FromHours(9));
            using var cmd = db.CreateCommand();
            cmd.Parameters.AddWithValue("@clock", time);
            cmd.Parameters.AddWithValue("@stamp", stamp);
            var values = Filter.For<Payload>().In(x => x.Time, time).In(x => x.Stamp, stamp)
                .ToSql(SqlDialect.Sqlite, map, new() { InStrategy = InExpansionStrategy.JsonEach });
            cmd.CommandText = $"SELECT COUNT(*) FROM (SELECT @clock AS clock, @stamp AS stamp) {values.WhereClause}";
            values.ApplyTo(cmd);
            Assert.Equal(1L, cmd.ExecuteScalar());
        }
    }
    private static readonly FieldRef<Row, int> Id = FieldRef<Row, int>.Create(r => r.Id, false, 0, "id");
    private static readonly EntityMap<Row> Map = new EntityMapBuilder<Row>()
        .Table("orders").Column(Id, "id").Column(r => r.Score, "rating").Column(r => r.Name, "display_name").Build();

    [Fact]
    public void MappingIsRequiredAndIdentifiersAreQuotedAsSingleParts()
    {
        var filter = Filter.For<Row>().Equal(x => x.Id, 1);
        Assert.Throws<ZenPredicatorTranslationException>(() => filter.ToSql(SqlDialect.Sqlite));
        Assert.Equal("[a]]b]", SqlDialect.SqlServer.QuoteIdentifier("a]b"));
        Assert.Equal("\"a\"\"b\"", SqlDialect.PostgreSql.QuoteIdentifier("a\"b"));
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlDialect.PostgreSql.QuoteIdentifier(new string('あ', 22)));
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlDialect.SqlServer.QuoteIdentifier(new string('a', 129)));
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlDialect.Sqlite.QuoteIdentifier("a\0b"));
        Assert.Throws<ZenPredicatorTranslationException>(() => filter.ToSql(SqlDialect.SqlServer, Map,
            new() { ParameterPrefix = "@id;DROP" }));
        Assert.Equal("\"id\" = @zp0", Filter.For<Row>().Equal(Id, 5).ToSql(SqlDialect.Sqlite).Text);
        Assert.Equal("[o].[id] = @arg4", filter.ToSql(SqlDialect.SqlServer, Map, new()
        {
            TableAlias = "o",
            ParameterPrefix = "@arg",
            StartIndex = 4
        }).Text);
        var different = new EntityMapBuilder<Row>().Column(Id, "other").Build();
        Assert.Equal("\"other\" = @zp0", filter.ToSql(SqlDialect.Sqlite, different).Text);
    }

    [Fact]
    public void QueryUsesSeparateProjectionsSortAndPagingValues()
    {
        var predicate = Filter.For<Row>().Equal(Id, 9);
        var spec = new QuerySpec<Row>(predicate).OrderByField(r => r.Score, SortDirection.Descending, NullSortOrder.NullsFirst)
            .OrderByField(Id).SelectFields(Id);
        var first = spec.Page(1, 5).ToSql(SqlDialect.Sqlite, Map);
        var second = spec.Page(40, 10).ToSql(SqlDialect.Sqlite, Map);
        Assert.Same(first.Text, second.Text);
        Assert.Equal("SELECT \"id\" FROM \"orders\" WHERE \"id\" = @zp0 ORDER BY \"rating\" DESC NULLS FIRST, \"id\" ASC LIMIT @zp1 OFFSET @zp2", first.Text);
        Assert.Equal(new object[] { 9, 5, 1 }, first.Parameters.Select(p => p.Value));
        Assert.Equal(new object[] { 9, 10, 40 }, second.Parameters.Select(p => p.Value));
        Assert.Same(predicate, spec.Page(15, 5).ForCount());
        Assert.EndsWith("LIMIT -1 OFFSET @zp1", spec.Page(skip: 1).ToSql(SqlDialect.Sqlite, Map).Text, StringComparison.Ordinal);
        Assert.Contains("CASE WHEN [rating] IS NULL THEN 0 ELSE 1 END", spec.Page(take: 5).ToSql(SqlDialect.SqlServer, Map).Text, StringComparison.Ordinal);
        Assert.Throws<ZenPredicatorTranslationException>(() => new QuerySpec<Row>(predicate).Page(0, 1).ToSql(SqlDialect.SqlServer, Map));
        Assert.Throws<ZenPredicatorTranslationException>(() => spec.Page(1, 5).ToSql(SqlDialect.Sqlite, Map, new() { ParameterLimit = 2 }));
    }

    [Fact]
    public void NegationUsesProviderSpecificNullSemanticsAndPreservesLeftAssociation()
    {
        var filter = !Filter.For<Row>().Equal(r => r.Score, 2);
        Assert.Equal("[rating] IS DISTINCT FROM @zp0", filter.ToSql(SqlDialect.SqlServer, Map).Text);
        Assert.Equal("([rating] <> @zp0 OR [rating] IS NULL)", filter.ToSql(new SqlServerDialect(150), Map).Text);
        Assert.Equal("\"rating\" IS NOT @zp0", filter.ToSql(SqlDialect.Sqlite, Map).Text);
        Assert.Equal("\"rating\" IS DISTINCT FROM @zp0", filter.ToSql(SqlDialect.PostgreSql, Map).Text);
        Assert.Equal("\"rating\" <> @zp0", filter.ToSql(SqlDialect.PostgreSql, Map,
            new() { NullSemantics = NullSemanticsMode.Relational }).Text);
        var left = Filter.For<Row>().Equal(Id, 1).OrEqual(Id, 2).IsNull(r => r.Name);
        Assert.Equal("([id] = @zp0 OR [id] = @zp1) AND [display_name] IS NULL", left.ToSql(SqlDialect.SqlServer, Map).Text);
        Assert.Equal("[id] <> @zp0 AND [id] <> @zp1 OR [display_name] IS NOT NULL", (!left).ToSql(SqlDialect.SqlServer, Map).Text);
    }

    [Fact]
    public void WildcardsAndQuotesStayInParameters()
    {
        const string input = @"\%_[a-z]'-- ; DROP TABLE orders";
        var filter = Filter.For<Row>().Contains(r => r.Name, input);
        var sql = filter.ToSql(SqlDialect.SqlServer, Map);
        Assert.Equal(@"[display_name] LIKE @zp0 ESCAPE '\'", sql.Text);
        Assert.Equal(@"%\\\%\_\[a-z]'-- ; DROP TABLE orders%", sql.Parameters[0].Value);
        var pg = Filter.For<Row>().StartsWith(r => r.Name, input, StringMatchOptions.IgnoreCase)
            .ToSql(SqlDialect.PostgreSql, Map);
        Assert.Contains(" ILIKE ", pg.Text, StringComparison.Ordinal);
        Assert.Equal(@"\\\%\_[a-z]'-- ; DROP TABLE orders%", pg.Parameters[0].Value);
        var raw = Filter.For<Row>().RawSql("name = {0} OR tag = {0}", input).ToSql(SqlDialect.Sqlite);
        Assert.Equal("(name = @zp0 OR tag = @zp0)", raw.Text);
        Assert.Equal(input, Assert.Single(raw.Parameters).Value);
    }

    [Fact]
    public void LiteralPatternsUseTheDialectEscapeAcrossShortAndLongInputs()
    {
        Gen.Int[0, 160].Select(Gen.Int[0, 5], Gen.Int[0, 3]).Sample((length, provider, operation) =>
        {
            var dialect = (SqlDialectKind)provider;
            var kind = (StringMatchKind)operation;
            const string alphabet = @"%\!_['字a";
            var input = string.Concat(Enumerable.Repeat(alphabet, 20))[..length];
            var marker = dialect is SqlDialectKind.MySql or SqlDialectKind.MariaDb ? "!" : @"\";
            var literal = input.Replace(marker, marker + marker, StringComparison.Ordinal)
                .Replace("%", marker + "%", StringComparison.Ordinal).Replace("_", marker + "_", StringComparison.Ordinal);
            if (dialect == SqlDialectKind.SqlServer) literal = literal.Replace("[", @"\[", StringComparison.Ordinal);
            return SqlPattern.Escape(input, kind, dialect) == (kind switch
            {
                StringMatchKind.StartsWith => literal + "%",
                StringMatchKind.EndsWith => "%" + literal,
                StringMatchKind.Contains => "%" + literal + "%",
                _ => input
            });
        }, iter: 256);
        Assert.Equal("%" + string.Concat(Enumerable.Repeat(@"\%", 64)) + "%",
            SqlPattern.Escape(new string('%', 64), StringMatchKind.Contains, SqlDialectKind.Sqlite));
    }

    [Fact]
    public void RawOracleFragmentsUseTheEffectiveParameterPrefix()
    {
        var options = new SqlCompileOptions { ParameterPrefix = "@arg", StartIndex = 3 };
        var filter = Filter.For<Row>().Equal(Id, 9);
        var safe = filter.RawSql("score = {0} OR score = {0}", 4).ToSql(SqlDialect.Oracle, options);
        Assert.Equal("\"id\" = :arg3 AND (score = :arg4 OR score = :arg4)", safe.Text);
        Assert.Throws<ZenPredicatorTranslationException>(() =>
            filter.RawSql("score = :ARG3").ToSql(SqlDialect.Oracle, options));
    }

    [Fact]
    public void SqliteRequiresASortableMappingForOffsets()
    {
        var stamp = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(9));
        var filter = Filter.For<Payload>().GreaterThan(x => x.Stamp, stamp);
        Assert.Throws<ZenPredicatorTranslationException>(() => filter.ToSql(SqlDialect.Sqlite));
        var map = new EntityMapBuilder<Payload>().Table("logs").Build();
        var query = new QuerySpec<Payload>(Filter.True<Payload>()).OrderByField(x => x.Stamp);
        Assert.Throws<ZenPredicatorTranslationException>(() => query.ToSql(SqlDialect.Sqlite, map));
    }

    [Fact]
    public void GeneratedSetsIsolateArrayPayloadsAndRejectTruncatingText()
    {
        int?[] items = [1, null, 3];
        var values = GeneratedSet.Create(items, SqlDialectKind.PostgreSql);
        items[0] = 7;
        var first = Assert.IsType<int?[]>(values.Payload);
        first[0] = -1;
        Assert.Equal(new int?[] { 1, 3 }, Assert.IsType<int?[]>(values.Payload));
        Assert.Equal(1, values.ContainsNull);
        uint[] unsigned = [uint.MaxValue];
        Assert.Equal(unsigned, Assert.IsType<uint[]>(GeneratedSet.Create(unsigned, SqlDialectKind.PostgreSql).Payload));
        Assert.Equal("[4294967295]", GeneratedSet.Create(unsigned, SqlDialectKind.Sqlite).Payload);
        Assert.Equal(Array.Empty<short>(), Assert.IsType<short[]>(GeneratedSet.Create(Array.Empty<byte>(), SqlDialectKind.PostgreSql).Payload));
        Assert.Throws<ZenPredicatorTranslationException>(() => GeneratedSet.Create([""], SqlDialectKind.Oracle));
        Assert.Throws<ZenPredicatorTranslationException>(() => GeneratedSet.Create([new string('字', 1400)], SqlDialectKind.Oracle));
        Assert.Throws<ZenPredicatorTranslationException>(() => GeneratedSet.Create([new string('x', 4001)], SqlDialectKind.MySql));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnsignedJsonValuesMatchTheCorrectSqliteRow(bool prepare)
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        var map = new EntityMapBuilder<Unsigned>().Column(row => row.Id, "id").Build();
        var result = Filter.For<Unsigned>().In(row => row.Id, uint.MaxValue)
            .ToSql(SqlDialect.Sqlite, map, new SqlCompileOptions { InStrategy = InExpansionStrategy.JsonEach });
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id FROM (SELECT -1 AS id UNION ALL SELECT 4294967295) " + result.WhereClause;
        (prepare ? result.PrepareSets() : result).ApplyTo(command);
        Assert.Equal(4294967295L, command.ExecuteScalar());
    }

    [Fact]
    public void ArrayPlansPreserveNullsMappingsAndExplicitExpansion()
    {
        var score = FieldRef<Row, int?>.Create(x => x.Score, true);
        var alternate = new EntityMapBuilder<Row>().Column(score, "other").Build();
        var expand = new SqlCompileOptions { InStrategy = InExpansionStrategy.Expand, ParameterPrefix = "@item", StartIndex = 2 };
        Parallel.For(0, 512, i =>
        {
            var root = Filter.For<Row>();
            var filter = i % 2 == 0 ? root.In(score, i, i + 1) : root.NotIn(score, i, null, i + 1);
            var name = i % 4 < 2 ? "\"rating\"" : "\"other\"";
            var map = i % 4 < 2 ? Map : alternate;
            var sql = filter.ToSql(SqlDialect.PostgreSql, map);
            Assert.Equal(i % 2 == 0 ? name + " = ANY(@zp0)" : $"({name} <> ALL(@zp0) AND {name} IS NOT NULL)", sql.Text);
            Assert.Equal(new int?[] { i, i + 1 }, Assert.IsType<int?[]>(sql.Parameters[0].Value));
            var expanded = filter.ToSql(SqlDialect.PostgreSql, map, expand);
            Assert.Contains("IN (@item2, @item3)", expanded.Text, StringComparison.Ordinal);
            Assert.Equal(new object[] { i, i + 1 }, expanded.Parameters.Select(x => x.Value));
            Assert.Equal(2, filter.ToSql(SqlDialect.Sqlite, map).Parameters.Count);
        });
    }

    [Fact]
    public void AlternatingListLengthsKeepExpandedAndJsonMembershipSeparate()
    {
        var dialect = new SqliteDialect(legacyParameterLimit: true);
        var score = FieldRef<Row, int?>.Create(x => x.Score, true);
        int?[] rows = [null, 1, 2, 3];
        const string source = "WITH inputs(flag,rating) AS (VALUES(1,NULL),(2,1),(4,2),(8,3)) SELECT IFNULL(SUM(flag),0) FROM inputs";
        Gen.Int[1, 3].Select(Gen.Int[2, 10], Gen.Int[0, 3]).Sample((first, size, mode) =>
        {
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            foreach (int count in new[] { 1, size, dialect.ParameterLimit + 1, size, 1 })
            {
                var values = Enumerable.Range(first, count).Select(i => (int?)i).ToList();
                if ((mode & 1) != 0) values.Add(null);
                bool negate = (mode & 2) != 0;
                var filter = negate ? Filter.For<Row>().NotIn(score, values) : Filter.For<Row>().In(score, values);
                var sql = filter.ToSql(dialect, Map);
                using var command = db.CreateCommand();
                command.CommandText = source + " " + sql.WhereClause;
                sql.ApplyTo(command);
                Assert.Equal(count > dialect.ParameterLimit ? 1 : count, command.Parameters.Count);
                var expected = rows.Select((value, i) => values.Contains(value) != negate ? 1L << i : 0).Sum();
                Assert.Equal(expected, command.ExecuteScalar());
                first = first % 3 + 1;
            }
        }, iter: 64);
    }

    [Fact]
    public void MissingArraysCannotSilentlyTurnAnExclusionIntoMatchAll()
    {
        var tenant = Filter.For<Row>().Equal(Id, 7);
        int[] missing = null!;
        Assert.Throws<ArgumentNullException>(() => tenant.OrNotIn(Id, missing));
        Assert.Throws<ArgumentNullException>(() => tenant.In(x => x.Id, missing));
        Assert.Throws<ArgumentNullException>(() => Id.NotIn(missing));
        Assert.Throws<ArgumentNullException>(() => FrozenValues.Create(missing));
        Assert.Same(tenant, tenant.OrNotInIfSpecified(Id, missing));
        int[] empty = [];
        Assert.Equal("1 = 1", Id.NotIn(empty).ToSql(SqlDialect.Sqlite, Map).Text);
    }

    [Fact]
    public void FixedMembershipAndTenantMatchTheSameRowsAfterRebinding()
    {
        var score = FieldRef<Row, int?>.Create(r => r.Score, true);
        int?[] ratings = [null, 1, 2, 3];
        const string from = """
            WITH entries(id,rating,bit) AS (
                VALUES(7,NULL,1),(7,1,2),(7,2,4),(7,3,8),(8,NULL,16),(8,1,32),(8,2,64),(8,3,128))
            SELECT IFNULL(SUM(bit),0) FROM entries WHERE
            """;
        Gen.Int[0, 9].Select(Gen.Int[0, 3], Gen.Int[0, 3]).Sample((length, start, mode) =>
        {
            using var db = new SqliteConnection("Data Source=:memory:");
            db.Open();
            var items = Enumerable.Range(start, length).Select(i => ratings[i % ratings.Length]).ToArray();
            var saved = FrozenValues.Create(items);
            var negate = (mode & 1) != 0;
            var predicate = mode switch
            {
                0 => score.In(items),
                1 => score.NotIn(items),
                2 => score.In(saved),
                _ => score.NotIn(saved)
            };
            var plan = predicate.PrepareWith(Id, SqlDialect.Sqlite, Map, new() { ParameterLimit = 2 });
            var matched = ratings.Select((value, i) => items.Contains(value) != negate ? 1L << i : 0).Sum();
            Array.Fill(items, 9);
            using var command = db.CreateCommand();
            command.CommandText = from + " " + plan.Text;
            var first = plan.Bind(7);
            first.ApplyTo(command);
            Assert.Equal(matched, command.ExecuteScalar());
            plan.Bind(8).Rebind(command);
            Assert.Equal(matched << 4, command.ExecuteScalar());
            first.Rebind(command);
            Assert.Equal(matched, command.ExecuteScalar());
        }, iter: 64);
    }

    [Fact]
    public void FrozenValuesEnumerateOnceAndNeverLendMutableItemsToACommand()
    {
        int reads = 0;
        byte[][] input = [[1], [2], [1]];
        IEnumerable<byte[]> Items()
        {
            reads++;
            foreach (var item in input) yield return item;
        }
        var blobs = FrozenValues.Create(Items());
        input[0][0] = 42;
        var field = FieldRef<Payload, byte[]>.Create(x => x.Data, false);
        var map = new EntityMapBuilder<Payload>().Column(field, "item").Build();
        using var command = new SqliteCommand();
        var db = SqlDialect.PostgreSql;
        field.In(blobs).ToSql(db, map).PrepareSets().ApplyTo(command);
        Assert.IsType<byte[][]>(command.Parameters[0].Value)[0][0] = 11;
        var filter = Filter.For<Payload>().NotIn(field, blobs);
        Assert.Equal(1, Assert.IsType<byte[][]>(filter.ToSql(db, map).Parameters[0].Value)[0][0]);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void FixedMembershipUsesTheCurrentConverterAndIsolatesEachScalar()
    {
        var score = FieldRef<Row, int?>.Create(r => r.Score, true);
        int offset = 1;
        var map = new EntityMapBuilder<Row>().Column(Id, "id")
            .Column(score, "rating", valueConverter: value => (int)value! + offset).Build();
        var ids = FrozenValues.Create<int?>([null, 5, 5]);
        Assert.Equal((3, 1), (ids.Count, ids.NullCount));
        var clause = score.In(ids);
        var plan = clause.PrepareWith(Id, SqlDialect.PostgreSql, map, new() { ParameterPrefix = "@ids" });
        var result = plan.Bind(7);
        Assert.Equal(new[] { 6, 6 }, Assert.IsType<int[]>(result.Parameters[0].Value));
        offset++;
        Parallel.For(0, 256, tenant =>
        {
            var bound = plan.Bind(tenant);
            Assert.Equal(new[] { 7, 7 }, Assert.IsType<int[]>(bound.Parameters[0].Value));
            Assert.Equal(new ZenSqlParameter("@ids1", tenant), bound.Parameters[1]);
        });
        Assert.Equal(7, result.Parameters[1].Value);
        Assert.Equal(2, clause.ToFilter().Equal(Id, 1).ToSql(SqlDialect.PostgreSql, map).Parameters.Count);
        Assert.Throws<ZenPredicatorTranslationException>(() => clause.PrepareWith(Id, SqlDialect.PostgreSql, map, new() { ParameterLimit = 1 }));
        Assert.Throws<InvalidOperationException>(() => Id.In(default(FrozenValues<int>)));
        Assert.Throws<InvalidOperationException>(() => default(InPredicate<Row, int>).ToFilter());
        Assert.Throws<InvalidOperationException>(() => default(PreparedMembership<int>).Bind(1));
    }

    private sealed class InputList : List<int>, ICollection<int>
    {
        private int[]? _destination;

        void ICollection<int>.CopyTo(int[] array, int index)
        {
            _destination = array;
            CopyTo(array, index);
        }

        public void OverwriteDestination()
        {
            if (_destination is not null) Array.Fill(_destination, 99);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACollectionCannotOverwriteStoredValuesThroughItsCopyDestination(bool concatenate)
    {
        var input = new InputList { 1, 3, 3 };
        static IEnumerable<int> More()
        {
            yield return 7;
        }

        IEnumerable<int> source = concatenate ? input.Concat(More()) : input;
        int[] expected = concatenate ? [1, 3, 3, 7] : [1, 3, 3];
        var ordinary = Filter.For<Row>().In(Id, source);
        input.OverwriteDestination();
        var direct = Id.NotIn(source);
        input.OverwriteDestination();
        var frozen = FrozenValues.Create(source);
        input.OverwriteDestination();
        input.Clear();
        var db = SqlDialect.PostgreSql;
        foreach (var sql in new[] { ordinary.ToSql(db, Map), direct.ToSql(db, Map), Id.In(frozen).ToSql(db, Map) })
            Assert.Equal(expected, Assert.IsType<int[]>(sql.Parameters[0].Value));
    }

    [Fact]
    public void ContiguousInputsKeepTheSelectedRangeAndProtectNestedBytes()
    {
        byte[][] values = [[1], [2], [3], [4]];
        var slice = new ArraySegment<byte[]>(values, 1, 2);
        var immutable = System.Collections.Immutable.ImmutableArray.CreateRange<byte[]>(slice);
        var field = FieldRef<Payload, byte[]>.Create(x => x.Data, false);
        var map = new EntityMapBuilder<Payload>().Column(field, "item").Build();
        var ordinary = Filter.For<Payload>().In(field, (IEnumerable<byte[]>)slice);
        var saved = FrozenValues.Create((IEnumerable<byte[]>)immutable);
        values[1][0] = 99;
        values[2] = [42];
        System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsArray(immutable)![1] = [55];
        byte[][] expected = [[2], [3]];
        foreach (var filter in new[] { ordinary, field.In(saved).ToFilter() })
        {
            var result = filter.ToSql(SqlDialect.PostgreSql, map);
            Assert.Equal(expected, Assert.IsType<byte[][]>(result.Parameters[0].Value));
        }

        IEnumerable<int> missing = default(System.Collections.Immutable.ImmutableArray<int>);
        Assert.Throws<InvalidOperationException>(() => Filter.For<Row>().NotIn(Id, missing));
    }

    [Fact]
    public void PreparedArraysCannotExposeTheSnapshotAcrossCommands()
    {
        int[] input = [5, 4, 5];
        var filter = Filter.For<Row>().In(Id, input);
        input[0] = 90;
        var ordinary = filter.ToSql(SqlDialect.PostgreSql, Map);
        var prepared = ordinary.PrepareSets();
        var view = Assert.IsAssignableFrom<IList<int>>(prepared.Parameters[0].Value);
        Assert.Throws<NotSupportedException>(() => view[0] = 8);
        Assert.IsNotType<int[]>(((System.Collections.ICollection)view).SyncRoot);
        var copy = Assert.IsType<int[]>(ordinary.Parameters[0].Value);
        copy[0] = 20;
        using var command = new SqliteCommand();
        ordinary.ToDapperParameters().AddParameters(command, null);
        Assert.IsType<int[]>(command.Parameters[0].Value)[0] = 30;
        prepared.Rebind(command);
        Assert.Same(view, command.Parameters[0].Value);
        Assert.Equal(new[] { 5, 4, 5 }, view);
        Assert.Equal(new[] { 5, 4, 5 }, Assert.IsType<int[]>(ordinary.Parameters[0].Value));
    }

    [Fact]
    public void ReadingASinglePreparedSetKeepsRequestValuesAndParameterBounds()
    {
        var options = new SqlCompileOptions { InStrategy = InExpansionStrategy.JsonEach, ParameterPrefix = "@ids" };
        SqlPredicateResult Prepare(int start) => Id.In(start, start + 1).ToSql(SqlDialect.Sqlite, Map, options).PrepareSets();
        var first = Prepare(5);
        var second = Prepare(8);
        var original = first.Parameters[0];
        Assert.Equal("@ids0", original.Name);
        Assert.Equal("[5,6]", original.Value);
        Assert.Same(original.Value, Assert.Single(first.PrepareSets().Parameters).Value);
        using var command = new SqliteCommand();
        first.ApplyTo(command);
        command.Parameters[0].Value = "[]";
        second.Rebind(command);
        Assert.Equal("[8,9]", command.Parameters[0].Value);
        Assert.Same(original.Value, first.Parameters[0].Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => first.Parameters[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => first.Parameters[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => default(SqlPredicateResult).PrepareSets().Parameters[0]);
    }

    [Fact]
    public void PreparedJsonRetainsScalarSlotsAndReevaluatesMappedValues()
    {
        int delta = 1;
        var mapped = new EntityMapBuilder<Row>().Column(Id, "id")
            .Column(x => x.Score, "rating", DbType.Int32, valueConverter: value => (int)value! + delta).Build();
        var filter = Filter.For<Row>().Equal(Id, 7).In(Id, 1, 2).NotIn(x => x.Score, 4, null, 4, 6);
        var prepared = filter.ToSql(SqlDialect.Sqlite, mapped, new() { InStrategy = InExpansionStrategy.JsonEach }).PrepareSets();
        var json = Assert.IsType<string>(prepared.Parameters[1].Value);
        Assert.Equal("[1,2]", json);
        Assert.Equal("[5,5,7]", prepared.Parameters[2].Value);
        delta = 3;
        using var command = new SqliteCommand();
        prepared.ApplyTo(command);
        Assert.Equal(7, command.Parameters[0].Value);
        Assert.Same(json, command.Parameters[1].Value);
        Assert.Equal("[7,7,9]", command.Parameters[2].Value);
    }

    [Fact]
    public void BinarySetsIsolateInnerArraysFromConvertersAndGeneratedParameters()
    {
        byte[][] input = [[1, 2], [3, 4]];
        var generated = GeneratedSet.Create(input, SqlDialectKind.PostgreSql);
        var filter = Filter.For<Payload>().In(x => x.Data, input);
        input[0][0] = 20;
        Assert.IsType<byte[][]>(generated.Payload)[0][0] = 30;
        Assert.Equal(1, Assert.IsType<byte[][]>(generated.Payload)[0][0]);
        var map = new EntityMapBuilder<Payload>().Column(x => x.Data, "data", DbType.Int32, valueConverter: value =>
        {
            var bytes = (byte[])value!;
            return (int)bytes[0]++;
        }).Build();
        var prepared = filter.ToSql(SqlDialect.PostgreSql, map).PrepareSets();
        Assert.Equal(new[] { 1, 3 }, Assert.IsType<int[]>(prepared.Parameters[0].Value));
        Assert.Equal(new[] { 1, 3 }, Assert.IsType<int[]>(prepared.Parameters[0].Value));
    }

    [Fact]
    public void ArrayAndJsonShapesHandleNullSetsAndWholeStatementLimits()
    {
        var filter = Filter.For<Row>().NotIn(r => r.Score, 2, null, 3);
        var pg = filter.ToSql(SqlDialect.PostgreSql, Map);
        Assert.Equal("(\"rating\" <> ALL(@zp0) AND \"rating\" IS NOT NULL)", pg.Text);
        Assert.Equal(new int?[] { 2, 3 }, Assert.IsType<int?[]>(pg.Parameters[0].Value));
        var other = Filter.For<Row>().NotIn(r => r.Score, 4, null, 5, 6).ToSql(SqlDialect.PostgreSql, Map);
        Assert.Same(pg.Text, other.Text);
        var large = Filter.For<Row>().In(Id, Enumerable.Range(0, 3000));
        var server = large.ToSql(SqlDialect.SqlServer);
        Assert.Contains("OPENJSON(@zp0)", server.Text, StringComparison.Ordinal);
        Assert.EndsWith(",2999]", Assert.IsType<string>(Assert.Single(server.Parameters).Value), StringComparison.Ordinal);
        Assert.Throws<ZenPredicatorTranslationException>(() => large.ToSql(new SqlServerDialect(120)));
        Assert.Throws<ZenPredicatorTranslationException>(() =>
            large.ToSql(SqlDialect.SqlServer, new SqlCompileOptions { InStrategy = InExpansionStrategy.Expand }));
        var combined = Filter.For<Row>().In(Id, 1, 2, 3).Equal(Id, 4);
        var sqlite = combined.ToSql(SqlDialect.Sqlite, new SqlCompileOptions { ParameterLimit = 3 });
        Assert.Contains("json_each(@zp0)", sqlite.Text, StringComparison.Ordinal);
        Assert.Equal(2, sqlite.Parameters.Count);
        Assert.Equal(4, sqlite.Parameters[1].Value);
        Assert.Throws<ZenPredicatorTranslationException>(() =>
            combined.ToSql(SqlDialect.Sqlite, new SqlCompileOptions { ParameterLimit = 1 }));
    }

    [Fact]
    public void CompiledTemplatesCheckEachDistinctParameterLayoutAndReuseCompletedText()
    {
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlTemplate.Compile("SELECT 1"));
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlTemplate.Compile("/*where*/ /*where*/"));
        var plan = SqlTemplate.Compile("SELECT @ZP1 /*where*/ ORDER BY id");
        Assert.Equal("SELECT @ZP1  ORDER BY id", plan.Apply(default));
        var first = Filter.For<Row>().Equal(Id, 7).ToSql(SqlDialect.Sqlite);
        var next = Filter.For<Row>().Equal(Id, 9).ToSql(SqlDialect.Sqlite);
        var sql = plan.Apply(first);
        Assert.Same(sql, plan.Apply(next));
        Assert.Equal(9, next.Parameters[0].Value);
        Assert.Throws<ZenPredicatorTranslationException>(() => plan.Apply(
            Filter.For<Row>().Equal(Id, 9).ToSql(SqlDialect.Sqlite, new SqlCompileOptions { StartIndex = 1 })));
        Assert.Throws<ZenPredicatorTranslationException>(() => plan.Apply(
            Filter.For<Row>().In(Id, 1, 2).ToSql(SqlDialect.Sqlite)));
        Assert.Equal(sql, plan.Apply(first));
        var oracle = Filter.For<Row>().Equal(Id, 7).ToSql(SqlDialect.Oracle);
        const string conflict = "SELECT :ZP0 /*where*/";
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlTemplate.Apply(conflict, oracle));
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlTemplate.Compile(conflict).Apply(oracle));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplatesRejectProviderAliasesOfTenantParameters(bool compiled)
    {
        (SqlDialect Dialect, string Alias)[] cases =
        [
            (SqlDialect.MySql, "?zp0"),
            (SqlDialect.MariaDb, "@'zp0'"),
            (SqlDialect.PostgreSql, ":ZP0"),
            (SqlDialect.Sqlite, "$zp0")
        ];
        foreach (var (dialect, alias) in cases)
        {
            var predicate = Filter.For<Row>().Equal(Id, 7).ToSql(dialect);
            var template = "SELECT id FROM items /*where*/ AND tenant=" + alias;
            Assert.Throws<ZenPredicatorTranslationException>(() => compiled
                ? SqlTemplate.Compile(template).Apply(predicate)
                : SqlTemplate.Apply(template, predicate));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplatesDistinguishPostgresCastsAndCompleteParameterNames(bool compiled)
    {
        string Apply(string template, SqlPredicateResult sql) => compiled
            ? SqlTemplate.Compile(template).Apply(sql)
            : SqlTemplate.Apply(template, sql);

        var filter = Filter.For<Row>().Equal(Id, 7);
        var postgres = filter.ToSql(SqlDialect.PostgreSql, new SqlCompileOptions { ParameterPrefix = "@int", StartIndex = 4 });
        const string cast = "SELECT id::int4 FROM items /*where*/";
        Assert.Contains("@int4", Apply(cast, postgres), StringComparison.Ordinal);
        Assert.Throws<ZenPredicatorTranslationException>(() => Apply(cast + " AND tenant=:int4", postgres));

        var mysql = filter.ToSql(SqlDialect.MySql, new SqlCompileOptions { StartIndex = 1 });
        const string different = "SELECT id FROM items /*where*/ AND tenant=?zp10";
        Assert.EndsWith("AND tenant=?zp10", Apply(different, mysql), StringComparison.Ordinal);
        Assert.Throws<ZenPredicatorTranslationException>(() => Apply(different + " AND owner=?ZP1", mysql));
    }

    [Fact]
    public void ConcurrentTemplateEvictionsKeepEachAliasProviderAndListWithItsOwnValues()
    {
        var plan = SqlTemplate.Compile("SELECT id FROM items /*where*/");
        var maps = new[] { Map, new EntityMapBuilder<Row>().Column(Id, "other").Build() };
        SqlDialect[] dialects = [SqlDialect.PostgreSql, SqlDialect.SqlServer, SqlDialect.Sqlite];
        Parallel.For(0, 2048, i =>
        {
            var ids = Enumerable.Range(i, 1 + i % 9).ToArray();
            var options = new SqlCompileOptions { TableAlias = "a" + (i % 16), ParameterPrefix = i % 5 == 0 ? "@q" : "@zp" };
            var result = Filter.For<Row>().In(Id, ids).ToSql(dialects[i % 3], maps[i % 2], options);
            Assert.Equal($"SELECT id FROM items WHERE ({result.Text})", plan.Apply(result));
            if (i % 3 == 0) Assert.Equal(ids, Assert.IsType<int[]>(result.Parameters[0].Value));
            else Assert.Equal(ids, result.Parameters.Select(p => (int)p.Value!));
        });
    }

    [Fact]
    public void KeepingTheTemplateAliveDoesNotRetainCommandsInputsOrConverters()
    {
        var template = SqlTemplate.Compile("SELECT 1 /*where*/");
        var references = Exercise(template);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(references, reference => Assert.False(reference.IsAlive));
        GC.KeepAlive(template);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference[] Exercise(CompiledSqlTemplate plan)
        {
            var request = new Row(1, null, new string('x', 17));
            var map = new EntityMapBuilder<Row>().Column(x => x.Name, "label", valueConverter: v => request.Id + (string)v!).Build();
            var filter = Filter.For<Row>().Equal(x => x.Name, request.Name);
            var result = filter.ToSql(SqlDialect.Sqlite, map);
            using var command = new SqliteCommand(plan.Apply(result));
            result.ApplyTo(command);
            Assert.Equal("1" + request.Name, command.Parameters[0].Value);
            return [new(request), new(request.Name), new(map), new(filter), new(command)];
        }
    }

    [Fact]
    public void BindingAndRebindingDoNotOverwriteExistingParameters()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.Parameters.AddWithValue("@p0", 10);
        var predicate = Filter.For<Row>().Equal(Id, 2).ToSql(SqlDialect.Sqlite);
        cmd.CommandText = SqlTemplate.Apply("SELECT @p0 FROM (SELECT 2 AS id) /*where*/", predicate);
        predicate.ApplyTo(cmd);
        Assert.Equal(10L, cmd.ExecuteScalar());
        Assert.Throws<ZenPredicatorTranslationException>(() => predicate.ApplyTo(cmd));
        Assert.Throws<ZenPredicatorTranslationException>(() => SqlTemplate.Apply("SELECT @zp0 /*where*/", predicate));
        var original = cmd.Parameters["@zp0"];
        Filter.For<Row>().Equal(Id, 3).ToSql(SqlDialect.Sqlite).Rebind(cmd);
        Assert.Same(original, cmd.Parameters["@zp0"]);
        Assert.Null(cmd.ExecuteScalar());
        Assert.Equal(2, cmd.Parameters.Count);
        Assert.Equal(10, cmd.Parameters["@p0"].Value);
        Assert.Equal("AND (\"id\" = @zp0)", predicate.AndClause);
    }

    [Fact]
    public void ExpandedAndConvertedIntegerValuesKeepTheirSlotAndType()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT @zp0 || '|' || @zp1 || '|' || @zp2 || '|' || @zp3";
        var filter = Filter.For<Row>().In(Id, 3, 4).Equal(Id, 5).RawSql("rating > {0}", 6);
        filter.ToSql(SqlDialect.Sqlite, Map).ApplyTo(command);
        Assert.Equal("3|4|5|6", command.ExecuteScalar());

        var converted = new EntityMapBuilder<Row>()
            .Column(Id, "id", DbType.AnsiString, valueConverter: static id => $"id{id}").Build();
        filter.ToSql(SqlDialect.Sqlite, converted).Rebind(command);
        Assert.Equal("id3|id4|id5|6", command.ExecuteScalar());
        Assert.Equal(DbType.AnsiString, command.Parameters[2].DbType);
    }

    private enum Stage : byte { Open, Closed }
    private sealed record Item(int Id, Stage Stage, int? Rating);

    [Fact]
    public void IntegerRangesUseTheCorrectValuesBesideSetsEnumsNullsAndPaging()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE items (id INTEGER, stage INTEGER, rating INTEGER);
            INSERT INTO items VALUES (3, 1, NULL), (4, 1, NULL), (5, 1, NULL), (3, 0, NULL), (3, 1, 2);
            """;
        command.ExecuteNonQuery();
        var map = new EntityMapBuilder<Item>().Table("items")
            .Column(x => x.Id, "id").Column(x => x.Stage, "stage").Column(x => x.Rating, "rating").Build();
        var filter = Filter.For<Item>().In(x => x.Id, 3, 4, 5).Between(x => x.Id, 2, 4)
            .Equal(x => x.Stage, Stage.Closed).Equal(x => x.Rating, null).RawSql("{0} IS NULL", (object?)null);
        var spec = new QuerySpec<Item>(filter).OrderByField(x => x.Id);
        var page = spec.Page(1, 2).ToSql(SqlDialect.Sqlite, map);
        command.CommandText = page.Text;
        page.ApplyTo(command);
        Assert.Equal(4L, command.ExecuteScalar());
        Assert.Equal((byte)Stage.Closed, command.Parameters[5].Value);
        Assert.Equal(DBNull.Value, command.Parameters[6].Value);
        spec.Page(0, 1).ToSql(SqlDialect.Sqlite, map).Rebind(command);
        Assert.Equal(3L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(16, true)]
    [InlineData(130, false)]
    [InlineData(300, true)]
    public void MissingLastParameterRejectsRebindingBeforeChangingAnyValue(int count, bool reverse)
    {
        using var command = new SqliteCommand();
        var filter = Filter.For<Row>();
        for (int i = 0; i < count; i++)
        {
            filter = filter.Equal(Id, i + 1);
            int index = reverse ? count - i - 1 : i;
            command.Parameters.AddWithValue(index == count - 1 ? "@other" : $"@zp{index}", 100 + index);
        }
        var result = filter.ToSql(SqlDialect.Sqlite);
        Assert.Throws<IndexOutOfRangeException>(() => result.Rebind(command));
        for (int i = 0; i < count - 1; i++) Assert.Equal(100 + i, command.Parameters[$"@zp{i}"].Value);
    }

    [Theory]
    [InlineData(4, "@custom", 2)]
    [InlineData(16, "@custom9", 7)]
    [InlineData(65, "@custom", 97)]
    public void RebindPreservesNamesAndReferencesAcrossAParameterRotation(int count, string prefix, int offset)
    {
        using var command = new SqliteCommand();
        var filter = Filter.For<Row>();
        var original = new SqliteParameter[count];
        for (int i = 0; i < count; i++)
        {
            filter = filter.Equal(Id, i + 1);
            int slot = (i + 1) % count;
            original[slot] = command.Parameters.AddWithValue($"{prefix}{slot + offset}", 100 + i);
        }
        filter.ToSql(SqlDialect.Sqlite, new SqlCompileOptions { ParameterPrefix = prefix, StartIndex = offset }).Rebind(command);
        for (int i = 0; i < count; i++)
        {
            Assert.Same(original[i], command.Parameters[(i + count - 1) % count]);
            Assert.Equal(i + 1, original[i].Value);
        }
    }

    [Theory]
    [InlineData(17, false, false)]
    [InlineData(100, true, false)]
    [InlineData(129, false, true)]
    [InlineData(300, true, true)]
    public void RebindHandlesLargeSetsAndPreservesUnrelatedParameters(int count, bool reverse, bool prefix)
    {
        using var command = new SqliteCommand();
        if (prefix) command.Parameters.AddWithValue("@custom", "existing");
        for (int i = 0; i < count; i++)
        {
            int index = reverse ? count - i - 1 : i;
            command.Parameters.AddWithValue($"@zp{index}", 0);
        }
        var result = Filter.For<Row>().In(Id, Enumerable.Range(1, count)).ToSql(SqlDialect.Sqlite,
            new SqlCompileOptions { InStrategy = InExpansionStrategy.Expand });
        result.Rebind(command);
        for (int i = 0; i < count; i++) Assert.Equal(i + 1, command.Parameters[$"@zp{i}"].Value);
        if (prefix) Assert.Equal("existing", command.Parameters[0].Value);
    }

    [Theory]
    [InlineData(1, ":ZP0", 0)]
    [InlineData(2, "?zp1", 0)]
    [InlineData(4, "@'zp3'", 0)]
    [InlineData(1, ":ZP0", 1)]
    [InlineData(2, "@zp1", 1)]
    [InlineData(4, "@'zp3'", 2)]
    public void RebindRejectsAliasesInAnyPositionBeforeChangingValues(int count, string alias, int position)
    {
        var result = Filter.For<Row>().In(Id, Enumerable.Range(1, count)).ToSql(SqlDialect.Sqlite);
        using var command = new SqliteCommand();
        command.Parameters.AddWithValue(alias, -1);
        Assert.Throws<ZenPredicatorTranslationException>(() => result.ApplyTo(command));
        Assert.Single(command.Parameters);
        command.Parameters.Clear();
        for (int i = 0; i < count; i++) command.Parameters.AddWithValue($"@zp{i}", -2);
        command.Parameters.Insert(position, new SqliteParameter(alias, -1));

        Assert.Throws<ZenPredicatorTranslationException>(() => result.Rebind(command));
        for (int i = 0; i <= count; i++) Assert.Equal(i == position ? -1 : -2, command.Parameters[i].Value);
    }

    [Fact]
    public void SingleRebindChecksTheNameBeforeWritingAnyKindOfValue()
    {
        SqlPredicateResult[] cases =
        [
            Filter.For<Row>().Equal(Id, 7).ToSql(SqlDialect.Sqlite, Map),
            Filter.For<Row>().Equal(x => x.Name, "updated").ToSql(SqlDialect.Sqlite, Map),
            Filter.For<Row>().RawSql("{0} IS NULL", (object?)null).ToSql(SqlDialect.Sqlite),
            Filter.For<Row>().In(Id, 3, 4).ToSql(SqlDialect.PostgreSql, Map)
        ];
        foreach (var item in cases)
        {
            using var command = new SqliteCommand();
            var target = command.Parameters.AddWithValue("@zp0", "original");
            target.ParameterName = "@renamed";
            Assert.Throws<IndexOutOfRangeException>(() => item.Rebind(command));
            Assert.Equal("original", target.Value);
            target.ParameterName = "@zp0";
            item.Rebind(command);
            Assert.Equal(item.Parameters[0].Value ?? DBNull.Value, target.Value);

            var existing = new SqliteParameter("@other", "untouched");
            command.Parameters.Insert(0, existing);
            target.Value = "external";
            item.Rebind(command);
            Assert.Equal("untouched", existing.Value);
            Assert.Equal(item.Parameters[0].Value ?? DBNull.Value, target.Value);
        }
    }

    [Fact]
    public void AConflictWithTheLastIntegerCannotAppendEarlierParameters()
    {
        using var command = new SqliteCommand();
        var existing = command.Parameters.AddWithValue(":ZP1", 10);
        var filter = Filter.For<Row>().Equal(Id, 3).OrEqual(Id, 4).ToSql(SqlDialect.Sqlite);
        Assert.Throws<ZenPredicatorTranslationException>(() => filter.ApplyTo(command));
        Assert.Same(existing, Assert.Single(command.Parameters));
        Assert.Equal(10, existing.Value);
    }

    [Fact]
    public void GeneratedIntegersRespectTypeOverridesAndExistingParameterNames()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT @tenant * 100 + @id + COALESCE(@optional, 0)";
        GeneratedParameter.Add(command, SqlDialectKind.Sqlite, "@tenant", 7);
        GeneratedParameter.Add(command, SqlDialectKind.Sqlite, "@id", 42, DbType.Int64);
        GeneratedParameter.Add<int?>(command, SqlDialectKind.Sqlite, "@optional", null);

        Assert.Throws<ZenPredicatorTranslationException>(() =>
            GeneratedParameter.Add(command, SqlDialectKind.Sqlite, ":ID", 99));
        Assert.Equal(3, command.Parameters.Count);
        Assert.Equal(DbType.Int64, command.Parameters[1].DbType);
        Assert.Equal(DbType.Int32, command.Parameters[2].DbType);
        Assert.Equal(742L, command.ExecuteScalar());
    }

    [Fact]
    public void MapsAndProviderSpecificSettingsAreNotMixed()
    {
        using var command = new SqliteCommand();
        var filter = Filter.For<Row>().Equal(r => r.Name, "hi");
        var map = new EntityMapBuilder<Row>().Column(x => x.Name, "label", isAnsi: true).Build();
        filter.ToSql(SqlDialect.SqlServer, map).ApplyTo(command);
        Assert.Equal(DbType.AnsiString, command.Parameters[0].DbType);
        Assert.Equal(8000, command.Parameters[0].Size);
        filter.ToSql(SqlDialect.SqlServer, Map).Rebind(command);
        Assert.Equal(4000, command.Parameters[0].Size);
        Assert.Equal(DbType.String, command.Parameters[0].DbType);
        Filter.For<Row>().Equal(x => x.Name, new string('x', 4001)).ToSql(SqlDialect.SqlServer, Map).Rebind(command);
        Assert.Equal(-1, command.Parameters[0].Size);
    }

    [Fact]
    public void DefaultCacheSeparatesMappingsOptionsAndDialectLimits()
    {
        var one = new EntityMapBuilder<Row>().Column(Id, "one").Build();
        var two = new EntityMapBuilder<Row>().Column(Id, "two").Build();
        var options = new SqlCompileOptions { ParameterPrefix = "@other", TableAlias = "a", StartIndex = 4 };
        Parallel.For(0, 1024, i =>
        {
            var filter = Filter.For<Row>().Equal(Id, i);
            var sql = filter.ToSql(SqlDialect.SqlServer, i % 2 == 0 ? one : two);
            Assert.Equal(i % 2 == 0 ? "[one] = @zp0" : "[two] = @zp0", sql.Text);
            Assert.Equal(i, sql.Parameters[0].Value);
            Assert.Equal("[a].[one] = @other4", filter.ToSql(SqlDialect.SqlServer, one, options).Text);
        });
        var many = Filter.For<Row>().In(Id, Enumerable.Range(0, 1000));
        Assert.Equal(1000, many.ToSql(SqlDialect.Sqlite, one).Parameters.Count);
        var legacy = many.ToSql(new SqliteDialect(legacyParameterLimit: true), one);
        Assert.Contains("json_each", legacy.Text, StringComparison.Ordinal);
        Assert.Single(legacy.Parameters);
        Assert.Equal(1000, many.ToSql(SqlDialect.Sqlite, one).Parameters.Count);
    }

    [Fact]
    public void CacheHasABoundAndNoCrossRequestValues()
    {
        var options = new SqlCompileOptions { CacheCapacity = 16 };
        Parallel.For(0, 4096, i =>
        {
            var filter = Filter.For<Row>().Equal(Id, i);
            for (int j = 0; j < i % 25; j++) filter = filter.OrEqual(Id, i + j);
            var sql = filter.ToSql(SqlDialect.Sqlite, options);
            Assert.Equal(i, sql.Parameters[0].Value);
            Assert.Equal(i % 25 + 1, sql.Parameters.Count);
            for (int j = 1; j < sql.Parameters.Count; j++) Assert.Equal(i + j - 1, sql.Parameters[j].Value);
            var ids = Enumerable.Range(i, i % 5 + 1).ToArray();
            var set = i % 2 == 0 ? Filter.For<Row>().In(Id, ids) : Filter.For<Row>().NotIn(Id, ids);
            var list = set.ToSql(SqlDialect.Sqlite, options);
            Assert.Equal(i % 2 != 0, list.Text.Contains(" NOT IN ", StringComparison.Ordinal));
            Assert.Equal(ids, list.Parameters.Select(parameter => (int)parameter.Value!));
            Assert.InRange(SqlCompiler.CachedShapeCount(options), 1, 16);
        });
        var first = Filter.For<Row>().Equal(Id, 7).ToSql(SqlDialect.SqlServer);
        var second = Filter.For<Row>().Equal(Id, -39).ToSql(SqlDialect.SqlServer);
        Assert.Same(first.Text, second.Text);
        Assert.Equal(7, first.Parameters[0].Value);
        Assert.Equal(-39, second.Parameters[0].Value);
    }
}
