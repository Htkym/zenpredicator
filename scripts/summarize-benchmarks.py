import argparse
import csv
import json
import math
import re
from collections import defaultdict
from pathlib import Path
from statistics import fmean, median
from xml.etree import ElementTree

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description="Summarize the paired ZenPredicator benchmarks.")
parser.add_argument("folder", type=Path, nargs="?", default=root / "artifacts/benchmarks")
parser.add_argument("--update-readmes", action="store_true", help="Update the .NET 10 and .NET 11 tables in both root READMEs.")
args = parser.parse_args()
folder = args.folder
versions = {item.get("Include"): item.get("Version") for item in
            ElementTree.parse(root / "Directory.Packages.props").iter("PackageVersion")}
versions["ZenPredicator"] = ElementTree.parse(root / "Directory.Build.props").findtext(".//Version")
versions["FlexQuery.NET"] = versions["FlexQuery.NET.Dapper"]


def load(tfm, source=folder):
    groups = defaultdict(list)
    with (source / f"net{tfm}.tsv").open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t"):
            key = row["Case"], row["Method"]
            if int(row["Operations"]) <= 0 or not (0 < float(row["MeanNs"]) < math.inf):
                raise ValueError(f"Invalid sample {key}")
            if not row["BinaryBytes"] and not (0 <= float(row["BytesPerOp"]) < math.inf):
                raise ValueError(f"Invalid allocation {key}")
            groups[key].append(row)
    for key, rows in groups.items():
        if [int(r["Pair"]) for r in rows] != list(range(1, 9)):
            raise ValueError(f"Incomplete rounds {key}")
    return groups


def time(ns):
    if ns == 0:
        return "Below timer resolution"
    for scale, unit in [(1e6, "ms"), (1e3, "µs"), (1, "ns")]:
        if ns >= scale or scale == 1:
            return f"{ns / scale:,.2f} {unit}"


def mean(rows, key):
    return fmean(float(row[key]) for row in rows)


def cell(rows):
    size = (f'{int(rows[0]["BinaryBytes"]) / 2**20:.2f} MiB' if rows[0]["BinaryBytes"]
            else f'{mean(rows, "BytesPerOp"):,.0f} B')
    return f'{time(mean(rows, "MeanNs"))} / {size}'


def label(method):
    base = method.split("-")[0] if method.startswith("ZenPredicator") else method
    return f"{method} {versions[base]}" if base in versions else method


def comparisons(lines, runtime, source, groups, time_column, bytes_column):
    methods = defaultdict(dict)
    for (case, method), rows in groups.items():
        if case[:3] <= "P12":
            times = [float(r[time_column]) for r in rows]
            methods[case][method] = fmean(times), mean(rows, bytes_column), min(times), max(times)

    for baseline in ("Libraries", "Hand"):
        counts = []
        for case, entries in methods.items():
            if "ZenPredicator" not in entries:
                continue
            peers = [v for name, v in entries.items() if not name.startswith("ZenPredicator")
                     and (name == "Hand") == (baseline == "Hand")]
            if not peers:
                continue
            ns, size, _, slowest = entries["ZenPredicator"]
            timed = case not in ("P07-fixed", "P12-static")
            faster = timed and ns < min(p[0] for p in peers)
            smallest = size <= min(p[1] for p in peers)
            counts.append((faster, smallest, faster and smallest, faster and slowest < min(p[2] for p in peers)))
        totals = " | ".join(str(sum(values)) for values in zip(*counts))
        lines.append(f"| .NET {runtime} | {source} | {baseline} | {len(counts)} | {totals} |")


def extract_bdn(directory, tfm, groups):
    jobs = {}
    for kind in ("steady", "cold"):
        report, = (directory / f"net{tfm}.0-{kind}" / "results").glob("*-full-compressed.json")
        data = json.loads(report.read_text(encoding="utf-8-sig"))
        host = data["HostEnvironmentInfo"]
        if not host["RuntimeVersion"].startswith(f".NET {tfm}.") or host["BenchmarkDotNetVersion"] != versions["BenchmarkDotNet"]:
            raise ValueError(f"Unexpected runtime or BenchmarkDotNet version in {report}")
        for job in data["Benchmarks"]:
            name = job["FullName"].split('"')[1]
            key = ("P13", name) if kind == "cold" else tuple(name.split("/", 1))
            if key in jobs or not job["Statistics"]:
                raise ValueError(f"Duplicate or invalid result for {name}")
            samples = [m for m in job["Measurements"] if m["IterationMode"] == "Workload" and m["IterationStage"] == "Result"]
            if len(samples) != (8 if kind == "cold" else 3) or job["Statistics"]["N"] != len(samples):
                raise ValueError(f"Incomplete BenchmarkDotNet result for {name}")
            jobs[key] = samples, job["Memory"]["BytesAllocatedPerOperation"]
    if set(jobs) != {key for key in groups if key[0][:3] <= "P13"}:
        raise ValueError(f"Inconsistent BenchmarkDotNet matrix for .NET {tfm}")
    with (folder / f"bdn-net{tfm}.tsv").open("w", encoding="utf-8", newline="") as stream:
        output = csv.writer(stream, delimiter="\t", lineterminator="\n")
        output.writerow(["Case", "Method", "Launch", "Iteration", "Operations", "ResultNsPerOp", "JobBytesPerOp"])
        for key, (samples, size) in sorted(jobs.items()):
            for sample in samples:
                n = sample["Operations"]
                output.writerow([*key, sample["LaunchIndex"], sample["IterationIndex"], n,
                                 f'{sample["Nanoseconds"] / n:.6f}', size])


runs = {tfm: load(tfm) for tfm in [10, 11]}
if runs[10].keys() != runs[11].keys() or {k[0][:3] for k in runs[10]} != {f"P{i:02}" for i in range(1, 17)}:
    raise ValueError("Incomplete case matrix")

if (folder / "bdn").is_dir():
    for tfm, groups in runs.items():
        extract_bdn(folder / "bdn", tfm, groups)

lines = ["# Paired benchmark results", "",
         "[.NET 10](net10.tsv) · [.NET 11](net11.tsv)", "",
         "Times are means of eight batch means. The adjacent columns show median and range of batch means.",
         "Sizes are mean allocated bytes per operation, rounded to the nearest byte. Native rows report executable size.",
         "A hand-written constant, an AST and a full query have different costs. Compare equivalent work only.", "",
         "## Steady comparisons", "",
         "Each P01–P12 case with a plain `ZenPredicator` row and at least one applicable baseline counts once.",
         "The Libraries group includes all other packages in each case. Hand covers the separate handwritten controls.",
         "Different IN sizes and dialects count separately. The SQL Server 3,000-ID case has no SqlKata baseline.",
         "Generated, static, uncached and lambda variants with their own suffixes are reported in the full table.", "",
         "Time counts strictly lower means. Bytes includes ties for lowest allocation. Both counts cases meeting both conditions.",
         "The P07-fixed and P12-static constant lookups contribute only to Cases and Bytes. Their timing differences are inconclusive.",
         "Separated counts cases where the slowest standard ZenPredicator sample was faster than the fastest baseline sample.",
         "The counts describe these samples. In particular, overlapping ranges provide little evidence of a consistent lead.", "",
         "| Runtime | Source | Baseline | Cases | Time | Bytes | Both | Separated |",
         "|---|---|---|---:|---:|---:|---:|---:|"]
for tfm, groups in runs.items():
    comparisons(lines, tfm, "Paired", groups, "MeanNs", "BytesPerOp")
    report = folder / f"bdn-net{tfm}.tsv"
    if report.exists():
        jobs = defaultdict(list)
        with report.open(encoding="utf-8-sig", newline="") as stream:
            for row in csv.DictReader(stream, delimiter="\t"):
                jobs[row["Case"], row["Method"]].append(row)
        if jobs.keys() != {k for k in groups if k[0][:3] <= "P13"}:
            raise ValueError(f"Inconsistent job list in {report}")
        comparisons(lines, tfm, f"[BenchmarkDotNet]({report.name})", jobs, "ResultNsPerOp", "JobBytesPerOp")

lines += ["", "## All methods", "",
          "| Case | Method | .NET 10 | Median [min, max] | .NET 11 | Median [min, max] |",
          "|---|---|---:|---:|---:|---:|"]
for case, method in sorted(runs[10]):
    name = label("Dapper.AOT") if case.startswith("P16-") and method == "Dapper" else label(method)
    cells = [case, name]
    for groups in runs.values():
        rows = groups[case, method]
        times = [float(row["MeanNs"]) for row in rows]
        cells.extend([cell(rows), f"{time(median(times))} [{time(min(times))}, {time(max(times))}]"])
    lines.append("| " + " | ".join(cells) + " |")

lines += ["", "## Request latency and throughput", "",
          "Each percentile is the median of the eight within-round percentiles. Rates and managed heap snapshots are arithmetic means.",
          "Database rates include the ordered ID check. Concurrent throughput covers all workers.",
          "A zero latency in the TSV means both timestamps fell on the same timer tick.", "",
          "| Case | Method | Runtime | p50 | p95 | ops/s | Managed heap |", "|---|---|---|---:|---:|---:|---:|"]
for case, method in sorted(runs[10]):
    for runtime, groups in runs.items():
        rows = groups[case, method]
        if rows[0]["P95Ns"]:
            p50, p95 = (time(median(float(r[k]) for r in rows)) for k in ("P50Ns", "P95Ns"))
            heap = f'{mean(rows, "ManagedBytes") / 2**20:.2f} MiB' if rows[0]["ManagedBytes"] else "—"
            lines.append(f'| {case} | {label(method)} | .NET {runtime} | {p50} | {p95} | {mean(rows, "OpsPerSec"):,.0f} | {heap} |')
(folder / "README.md").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

tables = [
    ("Filter construction", "条件の組み立て",
     ["P01", "P02", "P03"],
     ["ZenPredicator", "Hand", "LinqKit.Core", "LinqBuilder", "Vali-Flow.Core", "Linq.PredicateBuilder", "DataFilters"]),
    ("Specifications and expression trees", "仕様の再利用と式ツリー",
     ["P04", "P05"],
     ["ZenPredicator", "Hand", "LinqKit.Core", "LinqBuilder", "Ardalis.Specification", "Gridify"]),
    ("SQL generation and parameter binding", "SQL の生成とパラメーターの設定",
     ["P06", "P08", "P10", "P11-sql"],
     ["ZenPredicator", "Hand", "Dapper", "Dapper.SqlBuilder", "Vali-Flow.Sql", "Dommel", "SqlKata"]),
    ("SELECT templates", "SELECT 文のテンプレート",
     ["P07"],
     ["ZenPredicator", "Hand", "Dapper.SqlBuilder", "Dapper.SimpleSqlBuilder", "InterpolatedSql"]),
    ("Query specification with paging", "ページングを含むクエリ仕様",
     ["P11"],
     ["ZenPredicator", "LinqBuilder", "Ardalis.Specification", "FlexQuery.NET", "SqlKata"]),
    ("Cached, uncached and generated plans", "キャッシュの有無と生成プランの比較",
     ["P05", "P06", "P08", "P10"],
     ["ZenPredicator", "ZenPredicator-new", "ZenPredicator-static"]),
    ("Generated fields and selector lambdas", "生成フィールドとラムダ式",
     ["P12"],
     ["ZenPredicator-generated", "ZenPredicator-lambda", "Hand"]),
    ("Setup and changing inputs", "初回の準備と値の変更",
     ["P05-input", "P05-spec", "P07-compile", "P07-first", "P07-compiled", "P07-rotation", "P07-fixed", "P08-rebind",
      "P08-ref", "P08-ref-rebind", "P08-setup", "P08-prepared", "P08-prepared-both", "P08-prepared-distinct", "P08-prepared-text", "P12-static"],
     ["ZenPredicator", "Hand"]),
    ("Npgsql integer parameters", "Npgsql の整数パラメーター",
     ["P08-pg-object-setup", "P08-pg-typed-setup", "P08-pg-object", "P08-pg-typed"],
     ["ZenPredicator", "Hand"]),
    ("PostgreSQL IN lists", "PostgreSQL の IN 条件",
     [f"P09-PostgreSql-{size}" for size in (0, 5, 100, 3000)],
     ["ZenPredicator", "Hand", "SqlKata"]),
    ("Preparing and reading 3,000 values", "3,000 件の値の準備と読み出し",
     [f"P09-{db}-3000-{step}" for db in ("PostgreSql", "SqlServer", "Sqlite")
      for step in ("payload", "prepare", "prepared")],
     ["ZenPredicator", "Hand"]),
]


def runtime_tables(runtime, groups, japanese):
    summary = [f"### .NET {runtime}", ""]
    for title, translation, cases, methods in tables:
        summary.extend([f"#### {translation if japanese else title}", ""])
        summary.append("| Case | " + " | ".join(map(label, methods)) + " |")
        summary.append("|---|" + "---:|" * len(methods))
        for case in cases:
            cells = [cell(groups[case, method]) if (case, method) in groups else "—" for method in methods]
            summary.append(f"| {case} | " + " | ".join(cells) + " |")
        summary.append("")
    return "\n".join(summary)


for japanese, filename in [(False, "README.md"), (True, "README.ja.md")]:
    sections = {tfm: runtime_tables(tfm, groups, japanese) for tfm, groups in runs.items()}
    output = folder / ("tables.ja.md" if japanese else "tables.md")
    output.write_text("\n".join(sections.values()), encoding="utf-8", newline="\n")
    if args.update_readmes:
        path = root / filename
        text = path.read_text(encoding="utf-8")
        pattern = re.compile(r"^### \.NET (10|11)\n(?:\n|#### [^\n]+\n|\|[^\n]*\n)+(?=^#{1,3} |\Z)", re.M)
        if pattern.findall(text) != ["10", "11"]:
            raise ValueError(f"Expected one .NET 10 and one .NET 11 section in {filename}")
        if re.search(r"^\| P\d\d[\w-]* \|", pattern.sub("", text), re.M):
            raise ValueError(f"Benchmark row outside the runtime sections in {filename}")
        text = pattern.sub(lambda match: sections[int(match[1])] + "\n", text)
        path.write_text(text, encoding="utf-8", newline="\n")
