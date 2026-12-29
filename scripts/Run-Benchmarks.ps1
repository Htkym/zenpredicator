param(
    [ValidateSet('net10.0', 'net11.0')][string[]]$Framework = @('net10.0', 'net11.0'),
    [switch]$WithContainers,
    [switch]$WithNativeAot,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/benchmarks')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$project = Join-Path $PSScriptRoot '../benchmarks/ZenPredicator.Benchmarks'
$destination = New-Item -ItemType Directory -Path $OutputDirectory -Force
$cpu = if ($IsWindows) {
    (Get-CimInstance Win32_Processor).Name
} elseif ($IsLinux) {
    (Select-String -Path /proc/cpuinfo -Pattern '^model name' | Select-Object -First 1).Line
} else {
    sysctl -n machdep.cpu.brand_string
}
[Console]::Error.WriteLine("CPU=$cpu SDK=$(dotnet --version) revision=$(git -C $project rev-parse HEAD)")
$arguments = @('--paired')
if ($WithContainers) { $arguments += '--with-containers' }

foreach ($tfm in $Framework) {
    $binary = Join-Path $project "bin/Release/$tfm/ZenPredicator.Benchmarks.dll"
    if (-not (Test-Path -LiteralPath $binary)) {
        throw "Build the benchmark project in Release for $tfm before measuring."
    }
    $name = $tfm.Split('.')[0] + '.tsv'
    $temporary = Join-Path $destination.FullName "$name.$PID.tmp"
    dotnet $binary @arguments > $temporary
    $rows = Import-Csv -LiteralPath $temporary -Delimiter "`t"
    $ids = $rows | ForEach-Object { $_.Case.Substring(0, 3) } | Sort-Object -Unique
    if (($ids -join ',') -ne ((1..16 | ForEach-Object { 'P{0:D2}' -f $_ }) -join ',')) {
        throw "Incomplete benchmark results in $temporary."
    }
    foreach ($group in $rows | Group-Object Case, Method) {
        if (($group.Group.Pair -join ',') -ne '1,2,3,4,5,6,7,8') {
            throw "Incomplete measurement rounds for $($group.Name)."
        }
    }
    if ($WithNativeAot) {
        $rid = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
        pwsh -NoProfile -File "$PSScriptRoot/Test-NativeAot.ps1" -Framework $tfm -RuntimeIdentifier $rid -Measure
        $native = Import-Csv "$PSScriptRoot/../artifacts/aot/$rid/$tfm/process.tsv" -Delimiter "`t"
        if ($native.Count -ne 24) { throw "Missing native results for $tfm" }
        foreach ($row in $native) {
            $elapsed = [double]::Parse($row.ProcessMs, [Globalization.CultureInfo]::InvariantCulture)
            "P16-$rid`t$($row.Variant)`t$($row.Pair)`t$($row.Position)`t$([math]::Round($elapsed * 1000000))`t`t`t`t`t`t$($row.ProcessMs)`t$($row.BinaryBytes)`t1" |
                Add-Content -LiteralPath $temporary
        }
    }
    Move-Item -LiteralPath $temporary -Destination (Join-Path $destination.FullName $name) -Force
}
