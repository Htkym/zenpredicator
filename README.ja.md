# ZenPredicator

[English](README.md) · [導入手順](docs/getting-started.md) · [目的別 API 一覧](docs/recipes.md) · [ベンチマーク](#ベンチマーク結果) · [AI 向けの索引](llms.txt)

ZenPredicator は、C# で書いた検索条件を EF Core、Dapper、ADO.NET で共有できる .NET 10 / .NET 11 向けライブラリです。

```csharp
static ScopedFilter<Order> Search(int tenantId, string? number)
{
    var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId);
    var search = Filter.For<Order>().ContainsIfSpecified(OrderFields.Number, number);
    return ScopedFilter<Order>.Create(tenant, search);
}
```

注文番号を省略しても、指定したテナントの注文だけを検索します。
同じ条件から EF Core 用の式と Dapper・ADO.NET 用のパラメーター化 SQL を作れます。[3 通りの実行例](#テナント条件と検索条件を分ける)で使い方を確認できます。

[ベンチマーク](#ベンチマーク結果)の平均時間を .NET 10 / .NET 11 の順に示します。データベースとの通信は含みません。

- 検索条件を用意した後、`SqlTemplate.Compile` でテンプレートを準備し、最初の SQL を組み立てる処理（P07-first）は 31.59 ns / 32.03 ns で、どちらも 288 B でした。同じ形の SQL の再利用（P07-compiled）は **4.40 ns / 4.39 ns、どちらも 0 B** でした。
- NULL を考慮した不等比較と LIKE のエスケープを含む検索（P10）は、生成済みの計画から SQL を取得してバインダーを作るまでに **16.27 ns / 14.77 ns、どちらも 40 B** を要しました。毎回フィルターを組み立てる場合は、手書きの方が速くなりました。

## パッケージの選び方

| パッケージ | 用途 |
|---|---|
| [`ZenPredicator.Abstractions`](https://www.nuget.org/packages/ZenPredicator.Abstractions/0.1.0) | ドメイン層で `Optional<T>`、属性、フィルター、`ISpecification<T>` を共有する |
| [`ZenPredicator`](https://www.nuget.org/packages/ZenPredicator/0.1.0) | 検索条件と式を組み立てる。生成器とアナライザーを含む |
| [`ZenPredicator.Sql`](https://www.nuget.org/packages/ZenPredicator.Sql/0.1.0) | WHERE 条件や SELECT 文を作り、ADO.NET のコマンドに値を設定する |
| [`ZenPredicator.Dapper`](https://www.nuget.org/packages/ZenPredicator.Dapper/0.1.0) | 生成したパラメーターを Dapper に渡す |
| [`ZenPredicator.EntityFrameworkCore`](https://www.nuget.org/packages/ZenPredicator.EntityFrameworkCore/0.1.0) | EF Core 10・11 から列名やコンバーターを取得し、`IQueryable<T>` に条件を適用する |
| [`ZenPredicator.CodeFixes`](https://www.nuget.org/packages/ZenPredicator.CodeFixes/0.1.0) | エディターで条件をグループ化し、生成フィールドへの置換や固定条件の抽出を支援する。`PrivateAssets="all"` で参照する |

EF Core と Dapper で検索条件を共有するには、プロジェクトのディレクトリで次のコマンドを実行します。

```sh
dotnet add package ZenPredicator.EntityFrameworkCore --version 0.1.0
dotnet add package ZenPredicator.Dapper --version 0.1.0
```

利用するデータベースのプロバイダーも追加してください。式だけを使う場合は `dotnet add package ZenPredicator --version 0.1.0` で始められます。
[SQLite の実行例](docs/getting-started.md)で .NET 10 と .NET 11 の導入手順を確認できます。

接続、トランザクション、結果のマッピングはアプリケーション側で管理します。DI コンテナーや Zendiator、ZenValidation は不要です。

[生成クエリ](docs/generated-queries.md) · [クエリの仕様](docs/query-contract.md) · [診断一覧](docs/diagnostics.md) · [対応 DB と Native AOT](docs/compatibility.md) · [計測条件](docs/benchmarks.md)

## テナント条件と検索条件を分ける

冒頭の `Search` では、次の `Order` から生成された `OrderFields` を使います。

```csharp
using ZenPredicator;

[ZenEntity]
public sealed record Order(
    int Id,
    int TenantId,
    [property: System.ComponentModel.DataAnnotations.Schema.Column("order_no")] string Number);
```

検索語を指定しなくてもテナント条件は残ります。`Contains` は入力中の `%` を文字として扱います。
ワイルドカードを使う場合は `Like` を選びます。
`Optional<string?>.Specified(null)` を `EqualIfSpecified` に渡すと、明示的に NULL を検索できます。
条件が空のまま変換すると、既定では例外が発生します。

SQLite の接続を開き、同じ接続を使う EF Core のコンテキストを用意します。次の例では 3 通りの方法で同じ注文 ID を取得します。

```csharp
var filter = Search(7, "A-10%");
var page = new QuerySpec<Order>(filter).OrderByField(OrderFields.Id).Page(take: 10);

var efIds = await db.Orders.Apply(page).Select(o => o.Id).ToArrayAsync();

var map = db.Model.CreateEntityMap<Order>();
var sql = page.SelectFields(OrderFields.Id).ToSql(SqlDialect.Sqlite, map);
var dapperIds = await connection.QueryAsync<int>(sql.Text, sql.ToDapperParameters());

using var ado = connection.CreateCommand();
ado.CommandText = sql.Text;
sql.ApplyTo(ado);

var adoIds = new List<int>();
await using (var reader = await ado.ExecuteReaderAsync())
{
    while (await reader.ReadAsync()) adoIds.Add(reader.GetInt32(0));
}
```

[単独利用のサンプル](samples/StandaloneEfAndDapper/Program.cs)は SQLite にデータを登録して EF Core と Dapper の結果を照合します。
同じ EF モデルでは列マップを再利用できます。EF 側の列名には `[Column("order_no")]` またはモデル設定を使ってください。
[任意連携のサンプル](samples/ZenEcosystemCqrs/SearchOrders.cs)では入力検証と CQRS の処理を組み合わせています。

## 固定の検索条件を生成する

```csharp
public static partial class OrderQueries
{
    [ZenPredicate(typeof(Order))]
    public static partial CompiledPredicate<Order, (int TenantId, int Id)> ByTenantAndId();
}
```

引数と同じ名前・型のプロパティを等価比較し、AND で結合します。
`OrderQueries.ByTenantAndId().GetSql(SqlDialectKind.Sqlite)` で SQL を取得できます。
Dapper には `new OrderQueries.ByTenantAndIdParameters((7, 42), SqlDialectKind.Sqlite)` を渡します。
EF 用の式はプランの `ToExpression((7, 42))` で作成します。
ビルド時の列マップ、SQL、パラメーター、NULL の扱いは `obj/ZenPredicatorPlan.md` に出力されます。
出力を止める場合は `ZenPredicatorEmitPlan=false` を指定します。

## SELECT 文を生成してパラメーターを使い回す

同じ `Order` に対して、テナントの一致と注文番号の部分一致を組み合わせます。`[ZenQuery]` が取得列と並び順、件数制限を含む SQL を生成します。

```csharp
public static partial class OrderQueries
{
    [ZenQuery(typeof(Order), "Orders", nameof(Order.Id), Take = "Limit")]
    [ZenWhere(nameof(Order.Number), ZenOperator.Contains)]
    [ZenOrderBy(nameof(Order.Id))]
    public static partial CompiledQuery<Order, (int TenantId, string Number, int Limit)> Search();
}
```

接続を開いたら、コマンドごとに 1 回だけ `Prepare` を呼びます。実行前に `Bind` で値を設定します。

```csharp
using var command = connection.CreateCommand();
var binding = OrderQueries.Search().Prepare(command, SqlDialectKind.Sqlite);
binding.Bind((7, "A-10%", 10));
var first = command.ExecuteScalar();
binding.Bind((8, "B", 10));
var second = command.ExecuteScalar();
```

`[ZenWhere]` は `NotEqual`、`Contains`、`StartsWith`、`EndsWith`、`Between`、`In`、`NotIn` に対応します。
指定のない項目は等価比較です。生成したプランは共有できます。バインドしたコマンドは同時に複数の処理から使わないでください。
[生成クエリの引数と SQL](docs/generated-queries.md)と[実行できるサンプル](samples/StandaloneEfAndDapper/Program.cs)を参照してください。

引数とエンティティのプロパティ名が違う場合や、必須のテナント条件に任意の検索条件を加える場合は、
[`ZenPlan`](docs/generated-queries.md#define-a-fluent-plan-with-zenplan) で対応を定義できます。
生成されたメソッドを呼ぶと、指定した条件に応じた SQL を取得してパラメーターを設定できます。

### 何を使い回せるか

- 検索条件の組み合わせが変わる場合は `SqlTemplate.Compile` の結果を保持します。完成した SQL を最大 8 件保存し、新しく組み立てるたびにパラメーター名の重複を確認します。
- IN 条件が 1 つなら `OrderFields.Id.In(ids).ToSql(dialect, map)` で SQL を取得できます。複数の条件で同じリストを使う場合は `FrozenValues.Create(ids)` で一度だけコピーします。必須のキーだけを変えるときは、`PrepareWith` で準備してから毎回 `Bind(key)` を呼びます。
- 同じ IN リストを繰り返し使う場合は、`result.PrepareSets()` を 1 回呼びます。戻り値は PostgreSQL の配列、SQL Server の OPENJSON、SQLite の json_each に渡す値を保持します。
- PostgreSQL の整数キーを毎回変える場合は、生成クエリに `[ZenNpgsqlBinding]` を付けます。メソッド名が `Find` なら `FindParameters.Prepare` を呼びます。条件を満たす Npgsql コマンドでは型付きパラメーターを使います。

[使い回しの例](docs/reusing-sql.md)は DB サーバーなしで実行できます。バインドはコマンドごとに作ってください。

## 対応範囲

SQLite、PostgreSQL、SQL Server の互換レベル 150・160 で EF Core と Dapper の結果を照合しています。
MySQL、MariaDB、Oracle 用の SQL 方言も提供します。[DB ごとの仕様](docs/query-contract.md#provider-semantics)を確認してください。
`RawSql` は開発者が管理する固定の SQL 断片に限り、値は番号付きプレースホルダーで渡します。
未登録の列や変換できない条件は例外になります。

[Native AOT](docs/compatibility.md#native-aot) で生成フィールドや固定プランを使う場合は、ADO.NET または Dapper.AOT の型付きコマンドファクトリを使用してください。
通常の Dapper の動的実行ではトリミングや AOT の警告が出ることがあります。
EF Core には[動的に合成したクエリの事前コンパイルに制約](https://learn.microsoft.com/ef/core/performance/nativeaot-and-precompiled-queries)があります。

[MIT ライセンス](LICENSE)

## ベンチマーク結果

[.NET 10](#net-10) · [.NET 11](#net-11) · [各項目の測定内容](#各項目の測定内容)

[比較対象のバージョンと測定範囲](docs/benchmarks.md)

2026 年 12 月 29 日に 0.1.0 の Release ビルドを測定しました。CPU は Intel Core Ultra 7 258V、OS は Windows 10.0.26300 x64 です。
SDK 11.0.100、ランタイム 10.0.16 と 11.0.0 を使い、GC は Workstation、遅延モードは Interactive でした。
定常処理は各メソッドを 500 ミリ秒以上ウォームアップし、実行順を交互に入れ替えて 8 回測定しました。
別途、BenchmarkDotNet 0.16.0-preview.2 でも P01〜P13 の同じ処理を検証しました。
表の数値は論理 CPU 0〜3 で測定したものです。論理 CPU 4〜7 での追加測定は集計に含めていません。

各セルは **平均時間 / 1 回当たりの割り当て量** です。比較対象外の組み合わせは「—」で示します。
DB への問い合わせ、接続、起動にかかる時間は表に含みません。初回と再利用時では処理の範囲が異なります。
他ライブラリを比較対象に含む定常処理 22 項目では、両ランタイムで ZenPredicator の標準経路の平均時間が最短で、割り当て量も最小または同率最小でした。
測定範囲が重なる場合は、平均時間の差だけでは優劣を判断できません。実 DB の応答時間はプロバイダーによって変わります。

### 手書きと比べてどこが速いか

手書きと比較した定常処理は、50 項目です。固定文字列を取得する P07-fixed と P12-static は、わずかな時間差を優劣の判定に使いません。
残る 48 項目のうち、標準経路の平均時間が短く、割り当て量も同じか少なかった項目は、.NET 10 で 18 件、.NET 11 で 18 件でした。
[各項目が含む処理](docs/benchmarks.md#workloads)を確認したうえで、用途に合った API を選んでください。

- P05 は準備済みの入力から毎回新しい式を作ります。P05-input はフィルターの作成も含めます。どちらも手書きの式より平均時間が短く、割り当ても少なくなりました。
- P08-prepared はコマンドのパラメーター構成を確認します。保存した参照に手書きで直接代入する方が速く、整数 2 組を交互に使う場合は準備済みのバインドでも 0 B でした。65,536 通りの異なるキーでは SQLite が 48 B、型付きの P08-pg-typed は 0 B でした。

### .NET 10

#### 条件の組み立て

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 26.56 ns / 64 B | 216.67 ns / 720 B | 324.42 ns / 1,128 B | — | 549.40 ns / 2,128 B | 389.25 ns / 1,128 B | 98.13 ns / 64 B |
| P02 | 132.64 ns / 376 B | 673.98 ns / 2,032 B | 1.97 µs / 5,376 B | 2.64 µs / 7,888 B | 2.89 µs / 9,416 B | — | — |
| P03 | 80.19 ns / 128 B | — | 752.62 ns / 2,376 B | — | 1.10 µs / 3,976 B | 5.37 µs / 11,296 B | — |

#### 仕様の再利用と式ツリー

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 41.83 ns / 128 B | 324.15 ns / 1,048 B | 631.88 ns / 1,856 B | 787.16 ns / 2,584 B | 342.55 ns / 1,208 B | — |
| P05 | 53.06 ns / 248 B | 321.27 ns / 1,048 B | 619.82 ns / 1,856 B | 790.12 ns / 2,584 B | — | 1.06 µs / 2,760 B |

#### SQL の生成とパラメーターの設定

| Case | ZenPredicator 0.1.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 16.40 ns / 0 B | 2.07 ns / 0 B | — | 154.13 ns / 1,120 B | 488.26 ns / 1,648 B | 69.48 µs / 6,271 B | 3.23 µs / 13,785 B |
| P08 | 34.11 ns / 176 B | 22.03 ns / 176 B | 169.97 ns / 192 B | 216.17 ns / 344 B | 50.54 ns / 248 B | — | — |
| P10 | 128.98 ns / 192 B | 47.06 ns / 152 B | — | — | — | — | 10.74 µs / 42,489 B |
| P11-sql | 133.81 ns / 248 B | — | — | — | — | — | 3.95 µs / 17,009 B |

#### SELECT 文のテンプレート

| Case | ZenPredicator 0.1.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 25.37 ns / 160 B | 3.10 ns / 0 B | 162.55 ns / 1,160 B | 135.37 ns / 1,200 B | 118.68 ns / 1,232 B |

#### ページングを含むクエリ仕様

| Case | ZenPredicator 0.1.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 36.40 ns / 208 B | 461.08 ns / 1,680 B | 458.49 ns / 1,496 B | 62.32 ns / 720 B | 262.64 ns / 2,104 B |

#### キャッシュの有無と生成プランの比較

| Case | ZenPredicator 0.1.0 | ZenPredicator-new 0.1.0 | ZenPredicator-static 0.1.0 |
|---|---:|---:|---:|
| P05 | 53.06 ns / 248 B | 146.35 ns / 656 B | 218.78 ns / 504 B |
| P06 | 16.40 ns / 0 B | 118.09 ns / 360 B | — |
| P08 | 34.11 ns / 176 B | — | 31.77 ns / 176 B |
| P10 | 128.98 ns / 192 B | — | 16.27 ns / 40 B |

#### 生成フィールドとラムダ式

| Case | ZenPredicator-generated 0.1.0 | ZenPredicator-lambda 0.1.0 | Hand |
|---|---:|---:|---:|
| P12 | 56.94 ns / 64 B | 448.65 ns / 1,296 B | 3.10 ns / 0 B |

#### 初回の準備と値の変更

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P05-input | 170.83 ns / 608 B | 321.89 ns / 1,048 B |
| P07-compile | 13.33 ns / 96 B | — |
| P07-first | 31.59 ns / 288 B | — |
| P07-compiled | 4.40 ns / 0 B | — |
| P07-rotation | 23.46 ns / 216 B | — |
| P07-fixed | 3.23 ns / 0 B | 3.13 ns / 0 B |
| P08-rebind | 29.53 ns / 48 B | 10.48 ns / 48 B |
| P08-ref | 20.67 ns / 0 B | 10.26 ns / 0 B |
| P08-ref-rebind | 13.66 ns / 0 B | 6.42 ns / 0 B |
| P08-setup | 45.29 ns / 264 B | 21.78 ns / 176 B |
| P08-prepared | 12.15 ns / 0 B | 9.09 ns / 48 B |
| P08-prepared-both | 14.35 ns / 0 B | 9.10 ns / 48 B |
| P08-prepared-distinct | 15.22 ns / 48 B | 9.01 ns / 48 B |
| P08-prepared-text | 8.03 ns / 0 B | 4.77 ns / 0 B |
| P12-static | 3.09 ns / 0 B | 3.06 ns / 0 B |

#### Npgsql の整数パラメーター

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 59.97 ns / 584 B | 39.48 ns / 496 B |
| P08-pg-typed-setup | 53.88 ns / 496 B | 48.80 ns / 448 B |
| P08-pg-object | 15.59 ns / 48 B | 10.82 ns / 48 B |
| P08-pg-typed | 11.50 ns / 0 B | 3.63 ns / 0 B |

#### PostgreSQL の IN 条件

| Case | ZenPredicator 0.1.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 21.38 ns / 0 B | 49.52 ns / 24 B | 1.93 µs / 10,377 B |
| P09-PostgreSql-5 | 48.27 ns / 112 B | 47.14 ns / 48 B | 3.84 µs / 15,249 B |
| P09-PostgreSql-100 | 61.37 ns / 488 B | 57.62 ns / 424 B | 24.35 µs / 69,094 B |
| P09-PostgreSql-3000 | 584.79 ns / 12,088 B | 374.27 ns / 12,024 B | 1.17 ms / 1,797,853 B |

#### 3,000 件の値の準備と読み出し

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 386.95 ns / 12,024 B | 366.56 ns / 12,024 B |
| P09-PostgreSql-3000-prepare | 19.53 ns / 24 B | 7.65 ns / 56 B |
| P09-PostgreSql-3000-prepared | 4.88 ns / 0 B | 3.59 ns / 0 B |
| P09-SqlServer-3000-payload | 9.47 µs / 27,816 B | 14.20 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 9.40 µs / 27,816 B | 13.92 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 4.87 ns / 0 B | 3.59 ns / 0 B |
| P09-Sqlite-3000-payload | 9.34 µs / 27,816 B | 13.90 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 9.38 µs / 27,816 B | 13.88 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 4.86 ns / 0 B | 3.55 ns / 0 B |

### .NET 11

#### 条件の組み立て

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 23.34 ns / 64 B | 200.03 ns / 720 B | 306.75 ns / 1,128 B | — | 505.04 ns / 2,120 B | 333.68 ns / 1,120 B | 99.68 ns / 64 B |
| P02 | 113.07 ns / 376 B | 625.63 ns / 2,032 B | 1.82 µs / 5,376 B | 2.44 µs / 7,888 B | 2.65 µs / 9,368 B | — | — |
| P03 | 48.21 ns / 128 B | — | 662.69 ns / 2,376 B | — | 1.04 µs / 3,960 B | 4.77 µs / 11,272 B | — |

#### 仕様の再利用と式ツリー

| Case | ZenPredicator 0.1.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 36.11 ns / 128 B | 300.15 ns / 1,048 B | 568.89 ns / 1,856 B | 716.94 ns / 2,584 B | 306.32 ns / 1,208 B | — |
| P05 | 50.18 ns / 248 B | 318.34 ns / 1,048 B | 586.99 ns / 1,856 B | 741.09 ns / 2,584 B | — | 985.05 ns / 2,760 B |

#### SQL の生成とパラメーターの設定

| Case | ZenPredicator 0.1.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 17.12 ns / 0 B | 2.07 ns / 0 B | — | 150.72 ns / 1,120 B | 452.23 ns / 1,648 B | 59.86 µs / 6,225 B | 3.30 µs / 13,363 B |
| P08 | 33.31 ns / 176 B | 22.43 ns / 176 B | 140.89 ns / 192 B | 185.38 ns / 344 B | 50.28 ns / 248 B | — | — |
| P10 | 108.27 ns / 192 B | 46.10 ns / 152 B | — | — | — | — | 10.64 µs / 41,953 B |
| P11-sql | 132.31 ns / 248 B | — | — | — | — | — | 3.79 µs / 16,457 B |

#### SELECT 文のテンプレート

| Case | ZenPredicator 0.1.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 23.58 ns / 160 B | 3.08 ns / 0 B | 158.53 ns / 1,160 B | 137.12 ns / 1,200 B | 118.22 ns / 1,232 B |

#### ページングを含むクエリ仕様

| Case | ZenPredicator 0.1.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 33.23 ns / 208 B | 435.13 ns / 1,680 B | 418.48 ns / 1,496 B | 60.99 ns / 720 B | 258.88 ns / 2,024 B |

#### キャッシュの有無と生成プランの比較

| Case | ZenPredicator 0.1.0 | ZenPredicator-new 0.1.0 | ZenPredicator-static 0.1.0 |
|---|---:|---:|---:|
| P05 | 50.18 ns / 248 B | 146.23 ns / 656 B | 183.51 ns / 504 B |
| P06 | 17.12 ns / 0 B | 117.87 ns / 360 B | — |
| P08 | 33.31 ns / 176 B | — | 30.58 ns / 176 B |
| P10 | 108.27 ns / 192 B | — | 14.77 ns / 40 B |

#### 生成フィールドとラムダ式

| Case | ZenPredicator-generated 0.1.0 | ZenPredicator-lambda 0.1.0 | Hand |
|---|---:|---:|---:|
| P12 | 53.53 ns / 64 B | 442.71 ns / 1,296 B | 3.14 ns / 0 B |

#### 初回の準備と値の変更

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P05-input | 160.71 ns / 608 B | 302.12 ns / 1,048 B |
| P07-compile | 13.05 ns / 96 B | — |
| P07-first | 32.03 ns / 288 B | — |
| P07-compiled | 4.39 ns / 0 B | — |
| P07-rotation | 24.41 ns / 216 B | — |
| P07-fixed | 3.11 ns / 0 B | 3.08 ns / 0 B |
| P08-rebind | 24.75 ns / 48 B | 10.99 ns / 48 B |
| P08-ref | 19.71 ns / 0 B | 10.33 ns / 0 B |
| P08-ref-rebind | 13.57 ns / 0 B | 6.65 ns / 0 B |
| P08-setup | 47.32 ns / 264 B | 21.14 ns / 176 B |
| P08-prepared | 12.70 ns / 0 B | 9.13 ns / 48 B |
| P08-prepared-both | 14.43 ns / 0 B | 9.15 ns / 48 B |
| P08-prepared-distinct | 15.20 ns / 48 B | 9.17 ns / 48 B |
| P08-prepared-text | 8.08 ns / 0 B | 4.75 ns / 0 B |
| P12-static | 3.09 ns / 0 B | 3.09 ns / 0 B |

#### Npgsql の整数パラメーター

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 63.68 ns / 584 B | 41.50 ns / 496 B |
| P08-pg-typed-setup | 66.82 ns / 512 B | 62.96 ns / 464 B |
| P08-pg-object | 17.12 ns / 48 B | 14.24 ns / 48 B |
| P08-pg-typed | 14.95 ns / 0 B | 8.24 ns / 0 B |

#### PostgreSQL の IN 条件

| Case | ZenPredicator 0.1.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 21.06 ns / 0 B | 46.86 ns / 24 B | 1.77 µs / 9,977 B |
| P09-PostgreSql-5 | 43.71 ns / 112 B | 45.55 ns / 48 B | 3.64 µs / 14,825 B |
| P09-PostgreSql-100 | 58.54 ns / 488 B | 54.21 ns / 424 B | 23.55 µs / 68,670 B |
| P09-PostgreSql-3000 | 580.72 ns / 12,088 B | 372.06 ns / 12,024 B | 1.15 ms / 1,797,420 B |

#### 3,000 件の値の準備と読み出し

| Case | ZenPredicator 0.1.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 388.22 ns / 12,024 B | 368.24 ns / 12,024 B |
| P09-PostgreSql-3000-prepare | 20.64 ns / 24 B | 7.66 ns / 56 B |
| P09-PostgreSql-3000-prepared | 4.81 ns / 0 B | 3.53 ns / 0 B |
| P09-SqlServer-3000-payload | 9.49 µs / 27,816 B | 11.87 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 9.46 µs / 27,816 B | 11.80 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 4.77 ns / 0 B | 3.58 ns / 0 B |
| P09-Sqlite-3000-payload | 9.38 µs / 27,816 B | 11.90 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 9.42 µs / 27,816 B | 11.85 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 4.83 ns / 0 B | 3.57 ns / 0 B |

### 各項目の測定内容

#### 条件の組み立てと式ツリー

ZenPredicator では生成フィールドを使います。P12 ではラムダ式でプロパティを指定した場合も測定しています。
P01 は等価条件 1 個、P02 は 5 条件の合成、P03 は検索項目 10 個のうち 2 個を指定する場合です。
P04 は値を変えて Specification を再利用し、P05 は準備済みのフィルターから式ツリーを作ります。
手書きの処理は式ツリーを、DataFilters はフィールド名を使った条件を作ります。

#### SQL とパラメーター

P06 はキャッシュ済みの WHERE 条件を取得します。P08 は SQLite のパラメーター作成を含め、整数 2 個をバインドします。
P10 は NULL を考慮した不等価比較と LIKE のエスケープ、P11-sql は並び順とページを指定した SQL の生成です。
P06 と P07 の手書きコードは固定 SQL を返します。

P07 は SELECT 文のテンプレートに条件を組み込む処理です。

#### クエリの構築と再利用

P11 は条件、ソートキー、開始位置、取得件数を持つクエリ仕様を作ります。

`new` は変換計画のキャッシュを使わず、`static` はソースジェネレーターが作った計画を使います。P10 の `static` にはバインダーの作成と検索語のエスケープも含みます。

P12 は生成フィールドとラムダ式のそれぞれで 2 条件を組み立て、SQL に変換します。

#### 初回の準備と値を変えたときの比較

P07-fixed は SELECT 文全体、P12-static は固定の条件式を取得します。P08-setup は準備と初回のバインドを含みます。
P08-prepared はテナントだけを変更します。`both` は整数 2 組を交互に使い、`distinct` は 65,536 通りのキーを順に使います。
短い処理の測定値は CPU 負荷によって変わります。同じ論理 CPU 0〜3 で全項目を測った別の 3 回では、SQLite に異なる整数 2 個を設定する時間が 19.39 ns / 20.41 ns、30.88 ns / 19.92 ns、16.69 ns / 16.17 ns でした（.NET 10 / .NET 11 の順）。2 回目は別のビルドと重なりました。割り当てはいずれも 48 B でした。文字列 1 個の再設定は .NET 10 で 9.84–11.76 ns、.NET 11 で 8.41–9.78 ns、どちらも 0 B でした。
この環境では新しく整数 1 個をボックス化すると 24 B を割り当てます。P08-ref と P08-ref-rebind は文字列 1 個と再利用可能なパラメーターを使います。
別の[割り当て検査](docs/benchmarks.md#interpret-the-samples)では、両ランタイムの 8 経路で、ウォームアップ後の各 4,096 回の追加割り当てが合計 0 B でした。
さらに P07-compiled、P08-pg-typed、P09 の準備済みペイロード 5 経路を加え、同じ検査で合計 15 経路が 0 B でした。

P12-lambda は毎回 2 つの式ツリーを作る費用を含みます。表では 1,296 B ですが、別の試行では同じバイナリで 1,376 B と 1,408 B も観測しました。生成済みのフィールドを使うと、セレクターを毎回作る処理を省けます。

P12-generated の割り当ては、ウォームアップの順序や長さを変えると同じバイナリでも 64 B と 128 B の両方を観測しました。利用する環境でも確認してください。

#### 再利用の範囲

P07-compile はテンプレートの解析、P07-first は解析から最初の SQL 生成まで、P07-compiled はキャッシュにある SQL の取得です。
P07-rotation はパラメーター名が異なる 64 通りの条件を 8 枠で順に処理します。
P08-pg は Npgsql の通常の値代入と型付きの代入を比べます。setup は準備と初回の代入を含みます。
P08-setup はコマンドを返します。後でバインドを再利用するために保持すると、初回の割り当てが増えることがあります。
P09 は入力のスナップショットと SQL 取得、payload は値の取り出し、prepare は再利用の準備、prepared は準備済みの値の取り出しを測定します。
