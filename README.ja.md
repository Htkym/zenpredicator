# ZenPredicator

[English](README.md) · [導入手順](docs/getting-started.md) · [目的別 API 一覧](docs/recipes.md) · [ベンチマーク](#ベンチマーク結果) · [AI 向けの索引](llms.txt)

EF Core の `Where` と Dapper の SQL の片方だけを直すと、同じ条件で検索しても表示される注文が変わります。
ZenPredicator なら、**1 つの不変フィルターから EF Core 用の式と Dapper・ADO.NET 用のパラメーター化 SQL** を作れます。対象は .NET 10 と .NET 11 です。

| 検索で起きるずれ | 同じ条件を使う方法 |
|---|---|
| 検索語を省くと別テナントの注文まで表示される | 認証済みのテナント ID を `ScopedFilter<T>.Create` の必須条件にする |
| `10%` で `100` も見つかる | 文字どおりの検索には `Contains(OrderFields.Number, "10%")`、ワイルドカードには `Like` を使う |
| `Priority != 3` に含まれる NULL が SQL の `<> 3` で消える | 既定の CLR 互換モードで NULL を含む行も残す |
| EF の `[Column("order_no")]` や `ValueConverter` の変更が手書き SQL に反映されない | `db.Model.CreateEntityMap<Order>()` で同じ列名と変換を使う |
| 未指定と「NULL の注文だけ」を区別できない | `Optional<T>` の未指定と `Optional<string?>.Specified(null)` を使い分ける |

```csharp
static ScopedFilter<Order> Search(int tenantId, string? number)
{
    var tenant = Filter.For<Order>().Equal(OrderFields.TenantId, tenantId);
    var search = Filter.For<Order>().ContainsIfSpecified(OrderFields.Number, number);
    return ScopedFilter<Order>.Create(tenant, search);
}
```

開発者も AI エージェントも、[診断 ZPRD0001〜ZPRD0012](docs/diagnostics.md) と `obj/ZenPredicatorPlan.md` で、生成した SQL とパラメーターをビルド時に確認できます。[3 通りの実行例を見る](#テナント条件と検索条件を分ける)

## パッケージの選び方

| パッケージ | 用途 |
|---|---|
| [`ZenPredicator.Abstractions`](https://www.nuget.org/packages/ZenPredicator.Abstractions/0.2.0) | ドメイン層で `Optional<T>`、属性、フィルター、`ISpecification<T>` を共有する |
| [`ZenPredicator`](https://www.nuget.org/packages/ZenPredicator/0.2.0) | 検索条件と式を組み立てる。生成器とアナライザーを含む |
| [`ZenPredicator.Sql`](https://www.nuget.org/packages/ZenPredicator.Sql/0.2.0) | WHERE 条件や SELECT 文を作り、ADO.NET のコマンドに値を設定する |
| [`ZenPredicator.Dapper`](https://www.nuget.org/packages/ZenPredicator.Dapper/0.2.0) | 生成したパラメーターを Dapper に渡す |
| [`ZenPredicator.EntityFrameworkCore`](https://www.nuget.org/packages/ZenPredicator.EntityFrameworkCore/0.2.0) | EF Core 10・11 から列名やコンバーターを取得し、`IQueryable<T>` に条件を適用する |
| [`ZenPredicator.CodeFixes`](https://www.nuget.org/packages/ZenPredicator.CodeFixes/0.2.0) | SQL の補間をパラメーターに変換し、条件のグループ化、生成フィールドへの置換、固定条件の抽出を支援する。`PrivateAssets="all"` で参照する |

EF Core と Dapper で検索条件を共有するには、プロジェクトのディレクトリで次のコマンドを実行します。

```sh
dotnet add package ZenPredicator.EntityFrameworkCore --version 0.2.0
dotnet add package ZenPredicator.Dapper --version 0.2.0
```

利用するデータベースのプロバイダーも追加してください。式だけを使う場合は `dotnet add package ZenPredicator --version 0.2.0` で始められます。
[SQLite の実行例](docs/getting-started.md)で .NET 10 と .NET 11 の導入手順を確認できます。

各ランタイムパッケージは Zendiator、ZenValidation、ZenMapper を導入せずに使えます。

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
[任意連携のサンプル](samples/ZenEcosystemCqrs/SearchOrders.cs)では ZenValidation で入力を検証し、Zendiator で処理を呼び出し、EF Core と Dapper が同じ注文を返すことを確認してから ZenMapper で DTO を作ります。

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

## 責任範囲と制約

接続、トランザクション、結果のマッピングはアプリケーションが管理します。リポジトリの基底クラスや DI は不要です。
共有できるのは生成プランや同じモデルの `EntityMap<T>` です。プランはリクエストの値を保持しません。値を束縛した式やコマンドはリクエストごとに用意します。
EF Core からのマップ生成は TPT とシャドウプロパティに対応していません。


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

2026 年 12 月 30 日に ZenPredicator 0.2.0 の Release ビルドを測定しました。CPU は Intel Core Ultra 7 258V、OS は Windows 10.0.26300 x64 です。
SDK 11.0.100、ランタイム 10.0.16 と 11.0.0 を使い、GC は Workstation、遅延モードは Interactive でした。
定常処理は各メソッドを 500 ミリ秒以上ウォームアップし、実行順を交互に入れ替えて 8 回測定しました。
別途、BenchmarkDotNet 0.16.0-preview.2 でも P01〜P13 の同じ処理を検証しました。
表の数値は論理 CPU 0〜3 で測定しました。

各セルは **平均時間 / 1 回当たりの割り当て量** です。比較対象外の組み合わせは「—」で示します。
DB への問い合わせ、接続、起動にかかる時間は表に含みません。初回と再利用時では処理の範囲が異なります。
ペア測定で他ライブラリと比較した定常処理 22 項目では、両ランタイムで ZenPredicator の標準経路の平均時間が最短で、割り当て量も最小または同率最小でした。
測定範囲が重なる場合は、平均時間の差だけでは優劣を判断できません。実 DB の応答時間はプロバイダーによって変わります。

### 仕様と生成プランの比較

2 条件の仕様を作る P04 では、1 回の割り当てが ZenPredicator で **128 B**、Ardalis.Specification で **1,208 B** でした。
並べ替えとページ指定を含む P11 では、同じ順に .NET 10 で **34.96 ns と 464.16 ns**、.NET 11 で **64.39 ns と 907.60 ns** でした。
各ライブラリが提供するクエリの構造は異なります。ここで測ったのは仕様を組み立てる時間です。

呼び出すたびに 2 つの引数を渡す場合、生成した述語（P05 の `ZenPredicator-static`）の割り当ては両ランタイムで **440 B** でした。フィルターを組み立てて式に変換する P05-input では **608 B** でした。

手書きと比較した定常処理は、50 項目です。固定文字列を取得する P07-fixed と P12-static は、わずかな時間差を優劣の判定に使いません。
残る 48 項目のうち、標準経路の平均時間が短く、割り当て量も同じか少なかった項目は、.NET 10 で 18 件、.NET 11 で 19 件でした。
[各項目が含む処理](docs/benchmarks.md#workloads)を確認したうえで、用途に合った API を選んでください。

- P05 の標準経路は値を束縛済みのフィルターから式を作り直し、`ZenPredicator-static` は P05-input と同じく毎回新しい引数を束縛します。P05-spec は生成した SELECT プランから `ToQuerySpec` で検索条件と射影を作る時間です。
- P08-prepared はコマンドのパラメーター構成を確認します。保存した参照に手書きで直接代入する方が速く、整数 2 組を交互に使う場合は準備済みのバインドでも 0 B でした。65,536 通りの異なるキーでは SQLite が 48 B、型付きの P08-pg-typed は 0 B でした。

### .NET 10

#### 条件の組み立て

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 28.54 ns / 64 B | 234.08 ns / 720 B | 357.50 ns / 1,128 B | — | 589.26 ns / 2,128 B | 413.16 ns / 1,128 B | 101.65 ns / 64 B |
| P02 | 142.59 ns / 376 B | 713.90 ns / 2,032 B | 2.07 µs / 5,376 B | 2.78 µs / 7,984 B | 3.03 µs / 9,416 B | — | — |
| P03 | 58.06 ns / 128 B | — | 745.68 ns / 2,376 B | — | 1.13 µs / 3,976 B | 5.92 µs / 11,456 B | — |

#### 仕様の再利用と式ツリー

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 43.75 ns / 128 B | 336.81 ns / 1,048 B | 642.27 ns / 1,856 B | 849.55 ns / 2,632 B | 356.19 ns / 1,208 B | — |
| P05 | 53.28 ns / 248 B | 331.15 ns / 1,048 B | 637.13 ns / 1,856 B | 823.74 ns / 2,632 B | — | 1.07 µs / 2,760 B |

#### SQL の生成とパラメーターの設定

| Case | ZenPredicator 0.2.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 18.33 ns / 0 B | 1.98 ns / 0 B | — | 162.49 ns / 1,120 B | 493.35 ns / 1,648 B | 77.28 µs / 6,271 B | 3.35 µs / 13,785 B |
| P08 | 36.13 ns / 176 B | 25.19 ns / 176 B | 183.67 ns / 192 B | 234.15 ns / 344 B | 55.10 ns / 248 B | — | — |
| P10 | 116.48 ns / 192 B | 48.75 ns / 152 B | — | — | — | — | 11.30 µs / 42,489 B |
| P11-sql | 132.80 ns / 248 B | — | — | — | — | — | 3.97 µs / 17,009 B |

#### SELECT 文のテンプレート

| Case | ZenPredicator 0.2.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 25.38 ns / 160 B | 3.16 ns / 0 B | 166.62 ns / 1,160 B | 138.00 ns / 1,200 B | 122.40 ns / 1,232 B |

#### ページングを含むクエリ仕様

| Case | ZenPredicator 0.2.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 34.96 ns / 208 B | 462.87 ns / 1,680 B | 464.16 ns / 1,496 B | 61.32 ns / 720 B | 258.96 ns / 2,104 B |

#### キャッシュの有無と生成プランの比較

| Case | ZenPredicator 0.2.0 | ZenPredicator-new 0.2.0 | ZenPredicator-static 0.2.0 |
|---|---:|---:|---:|
| P05 | 53.28 ns / 248 B | 150.85 ns / 656 B | 82.65 ns / 440 B |
| P06 | 18.33 ns / 0 B | 120.35 ns / 360 B | — |
| P08 | 36.13 ns / 176 B | — | 34.77 ns / 176 B |
| P10 | 116.48 ns / 192 B | — | 17.39 ns / 40 B |

#### 生成フィールドとラムダ式

| Case | ZenPredicator-generated 0.2.0 | ZenPredicator-lambda 0.2.0 | Hand |
|---|---:|---:|---:|
| P12 | 57.81 ns / 64 B | 479.81 ns / 1,296 B | 3.15 ns / 0 B |

#### 初回の準備と値の変更

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P05-input | 171.63 ns / 608 B | 337.19 ns / 1,048 B |
| P05-spec | 55.41 ns / 240 B | — |
| P07-compile | 13.57 ns / 96 B | — |
| P07-first | 32.50 ns / 288 B | — |
| P07-compiled | 4.37 ns / 0 B | — |
| P07-rotation | 23.73 ns / 216 B | — |
| P07-fixed | 3.20 ns / 0 B | 3.18 ns / 0 B |
| P08-rebind | 29.88 ns / 48 B | 13.22 ns / 48 B |
| P08-ref | 21.97 ns / 0 B | 11.05 ns / 0 B |
| P08-ref-rebind | 14.02 ns / 0 B | 6.66 ns / 0 B |
| P08-setup | 47.09 ns / 264 B | 22.96 ns / 176 B |
| P08-prepared | 13.37 ns / 0 B | 10.06 ns / 48 B |
| P08-prepared-both | 15.08 ns / 0 B | 9.63 ns / 48 B |
| P08-prepared-distinct | 15.77 ns / 48 B | 9.27 ns / 48 B |
| P08-prepared-text | 8.23 ns / 0 B | 4.80 ns / 0 B |
| P12-static | 3.17 ns / 0 B | 3.18 ns / 0 B |

#### Npgsql の整数パラメーター

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 62.55 ns / 584 B | 41.99 ns / 496 B |
| P08-pg-typed-setup | 55.52 ns / 496 B | 50.75 ns / 448 B |
| P08-pg-object | 16.10 ns / 48 B | 10.83 ns / 48 B |
| P08-pg-typed | 11.52 ns / 0 B | 3.66 ns / 0 B |

#### PostgreSQL の IN 条件

| Case | ZenPredicator 0.2.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 20.12 ns / 0 B | 53.29 ns / 24 B | 1.88 µs / 10,377 B |
| P09-PostgreSql-5 | 53.61 ns / 112 B | 61.43 ns / 48 B | 4.94 µs / 15,249 B |
| P09-PostgreSql-100 | 66.34 ns / 488 B | 60.73 ns / 424 B | 27.96 µs / 69,094 B |
| P09-PostgreSql-3000 | 509.54 ns / 12,088 B | 369.41 ns / 12,024 B | 1.12 ms / 1,797,844 B |

#### 3,000 件の値の準備と読み出し

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 397.13 ns / 12,024 B | 369.97 ns / 12,024 B |
| P09-PostgreSql-3000-prepare | 20.27 ns / 24 B | 8.63 ns / 56 B |
| P09-PostgreSql-3000-prepared | 5.10 ns / 0 B | 3.73 ns / 0 B |
| P09-SqlServer-3000-payload | 9.57 µs / 27,816 B | 15.39 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 9.80 µs / 27,816 B | 15.03 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 4.95 ns / 0 B | 3.59 ns / 0 B |
| P09-Sqlite-3000-payload | 9.32 µs / 27,816 B | 14.40 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 10.27 µs / 27,816 B | 15.43 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 5.06 ns / 0 B | 3.63 ns / 0 B |

### .NET 11

#### 条件の組み立て

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Vali-Flow.Core 2.0.3 | Linq.PredicateBuilder 1.1.0 | DataFilters 0.13.2 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P01 | 24.09 ns / 64 B | 205.44 ns / 720 B | 341.40 ns / 1,128 B | — | 546.86 ns / 2,120 B | 379.17 ns / 1,120 B | 106.23 ns / 64 B |
| P02 | 161.10 ns / 376 B | 929.87 ns / 2,032 B | 2.79 µs / 5,376 B | 3.52 µs / 7,984 B | 4.35 µs / 9,368 B | — | — |
| P03 | 48.45 ns / 128 B | — | 693.60 ns / 2,376 B | — | 1.05 µs / 3,960 B | 5.08 µs / 11,272 B | — |

#### 仕様の再利用と式ツリー

| Case | ZenPredicator 0.2.0 | Hand | LinqKit.Core 1.3.2 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | Gridify 2.20.0 |
|---|---:|---:|---:|---:|---:|---:|
| P04 | 37.64 ns / 128 B | 323.75 ns / 1,048 B | 599.84 ns / 1,856 B | 788.05 ns / 2,632 B | 342.22 ns / 1,208 B | — |
| P05 | 61.18 ns / 248 B | 372.70 ns / 1,048 B | 739.41 ns / 1,856 B | 973.84 ns / 2,632 B | — | 1.32 µs / 2,760 B |

#### SQL の生成とパラメーターの設定

| Case | ZenPredicator 0.2.0 | Hand | Dapper 2.1.100 | Dapper.SqlBuilder 2.1.100 | Vali-Flow.Sql 1.2.0 | Dommel 3.5.3 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| P06 | 17.23 ns / 0 B | 2.19 ns / 0 B | — | 165.89 ns / 1,120 B | 529.76 ns / 1,648 B | 72.54 µs / 6,272 B | 3.67 µs / 13,364 B |
| P08 | 34.27 ns / 176 B | 22.16 ns / 176 B | 142.69 ns / 192 B | 189.03 ns / 344 B | 52.21 ns / 248 B | — | — |
| P10 | 368.80 ns / 192 B | 133.38 ns / 152 B | — | — | — | — | 48.66 µs / 41,954 B |
| P11-sql | 370.15 ns / 248 B | — | — | — | — | — | 13.01 µs / 16,457 B |

#### SELECT 文のテンプレート

| Case | ZenPredicator 0.2.0 | Hand | Dapper.SqlBuilder 2.1.100 | Dapper.SimpleSqlBuilder 5.0.3 | InterpolatedSql 3.0.0 |
|---|---:|---:|---:|---:|---:|
| P07 | 25.69 ns / 160 B | 3.28 ns / 0 B | 177.03 ns / 1,160 B | 142.80 ns / 1,200 B | 138.52 ns / 1,232 B |

#### ページングを含むクエリ仕様

| Case | ZenPredicator 0.2.0 | LinqBuilder 4.1.0 | Ardalis.Specification 10.0.0 | FlexQuery.NET 4.0.0 | SqlKata 4.0.1 |
|---|---:|---:|---:|---:|---:|
| P11 | 64.39 ns / 208 B | 800.27 ns / 1,680 B | 907.60 ns / 1,496 B | 126.16 ns / 720 B | 518.97 ns / 2,024 B |

#### キャッシュの有無と生成プランの比較

| Case | ZenPredicator 0.2.0 | ZenPredicator-new 0.2.0 | ZenPredicator-static 0.2.0 |
|---|---:|---:|---:|
| P05 | 61.18 ns / 248 B | 182.09 ns / 656 B | 105.93 ns / 440 B |
| P06 | 17.23 ns / 0 B | 138.14 ns / 360 B | — |
| P08 | 34.27 ns / 176 B | — | 29.80 ns / 176 B |
| P10 | 368.80 ns / 192 B | — | 37.60 ns / 40 B |

#### 生成フィールドとラムダ式

| Case | ZenPredicator-generated 0.2.0 | ZenPredicator-lambda 0.2.0 | Hand |
|---|---:|---:|---:|
| P12 | 105.86 ns / 64 B | 1.10 µs / 1,296 B | 5.87 ns / 0 B |

#### 初回の準備と値の変更

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P05-input | 174.17 ns / 608 B | 323.81 ns / 1,048 B |
| P05-spec | 50.82 ns / 240 B | — |
| P07-compile | 14.71 ns / 96 B | — |
| P07-first | 32.77 ns / 288 B | — |
| P07-compiled | 5.09 ns / 0 B | — |
| P07-rotation | 24.73 ns / 216 B | — |
| P07-fixed | 3.36 ns / 0 B | 3.22 ns / 0 B |
| P08-rebind | 26.35 ns / 48 B | 11.57 ns / 48 B |
| P08-ref | 20.56 ns / 0 B | 10.95 ns / 0 B |
| P08-ref-rebind | 14.45 ns / 0 B | 6.81 ns / 0 B |
| P08-setup | 58.35 ns / 264 B | 28.61 ns / 176 B |
| P08-prepared | 13.71 ns / 0 B | 9.48 ns / 48 B |
| P08-prepared-both | 15.21 ns / 0 B | 9.72 ns / 48 B |
| P08-prepared-distinct | 16.10 ns / 48 B | 9.72 ns / 48 B |
| P08-prepared-text | 8.41 ns / 0 B | 4.81 ns / 0 B |
| P12-static | 8.90 ns / 0 B | 7.57 ns / 0 B |

#### Npgsql の整数パラメーター

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P08-pg-object-setup | 62.92 ns / 584 B | 42.26 ns / 496 B |
| P08-pg-typed-setup | 71.17 ns / 512 B | 67.07 ns / 464 B |
| P08-pg-object | 18.88 ns / 48 B | 15.51 ns / 48 B |
| P08-pg-typed | 15.55 ns / 0 B | 8.03 ns / 0 B |

#### PostgreSQL の IN 条件

| Case | ZenPredicator 0.2.0 | Hand | SqlKata 4.0.1 |
|---|---:|---:|---:|
| P09-PostgreSql-0 | 21.18 ns / 0 B | 49.85 ns / 24 B | 2.00 µs / 9,977 B |
| P09-PostgreSql-5 | 87.59 ns / 112 B | 68.16 ns / 48 B | 9.84 µs / 14,825 B |
| P09-PostgreSql-100 | 60.11 ns / 488 B | 56.18 ns / 424 B | 25.12 µs / 68,670 B |
| P09-PostgreSql-3000 | 732.23 ns / 12,088 B | 491.37 ns / 12,024 B | 1.66 ms / 1,797,435 B |

#### 3,000 件の値の準備と読み出し

| Case | ZenPredicator 0.2.0 | Hand |
|---|---:|---:|
| P09-PostgreSql-3000-payload | 666.64 ns / 12,024 B | 1.35 µs / 12,024 B |
| P09-PostgreSql-3000-prepare | 24.87 ns / 24 B | 9.44 ns / 56 B |
| P09-PostgreSql-3000-prepared | 12.95 ns / 0 B | 7.17 ns / 0 B |
| P09-SqlServer-3000-payload | 20.38 µs / 27,816 B | 24.98 µs / 27,816 B |
| P09-SqlServer-3000-prepare | 26.45 µs / 27,816 B | 30.98 µs / 27,816 B |
| P09-SqlServer-3000-prepared | 9.41 ns / 0 B | 7.82 ns / 0 B |
| P09-Sqlite-3000-payload | 27.29 µs / 27,816 B | 31.33 µs / 27,816 B |
| P09-Sqlite-3000-prepare | 18.42 µs / 27,816 B | 21.03 µs / 27,816 B |
| P09-Sqlite-3000-prepared | 17.52 ns / 0 B | 10.62 ns / 0 B |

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
短い処理の測定値は CPU 負荷やウォームアップの順序で変わります。.NET 10 の P08-prepared-distinct は 8 回の測定で 15.44〜16.19 ns、中央値は 15.72 ns でした。P08-ref と P08-ref-rebind は文字列 1 個と再利用可能なパラメーターを使います。
[割り当て検査](docs/benchmarks.md#interpret-the-samples)では、両ランタイムの 15 経路で各 4,096 回のウォームアップ後に 4,096 回実行し、追加の割り当てが合計 0 B になることを確認しました。

P12-lambda は毎回 2 つの式ツリーを作ります。生成済みのフィールドを使うと、セレクターを作り直す処理を省けます。

#### 再利用の範囲

P07-compile はテンプレートの解析、P07-first は解析から最初の SQL 生成まで、P07-compiled はキャッシュにある SQL の取得です。
P07-rotation はパラメーター名が異なる 64 通りの条件を 8 枠で順に処理します。
P08-pg は Npgsql の通常の値代入と型付きの代入を比べます。setup は準備と初回の代入を含みます。
P08-setup はコマンドを返します。後でバインドを再利用するために保持すると、初回の割り当てが増えることがあります。
P09 は入力のスナップショットと SQL 取得、payload は値の取り出し、prepare は再利用の準備、prepared は準備済みの値の取り出しを測定します。
