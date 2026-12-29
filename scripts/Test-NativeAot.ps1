param(
    [ValidateSet('net10.0','net11.0')][string[]]$Framework = @('net10.0','net11.0'),
    [ValidateSet('win-x64','linux-x64')][string]$RuntimeIdentifier = $(if ($IsWindows) { 'win-x64' } else { 'linux-x64' }),
    [switch]$Measure
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$flags = @('-c', 'Release', '-r', $RuntimeIdentifier, '-p:ILLinkTreatWarningsAsErrors=true', '-p:IlcTreatWarningsAsErrors=true')
if ($IsWindows) {
    $where = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $where -latest -prerelease -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$vs) { throw 'Install MSVC x64 and the Windows SDK.' }
    if (!$env:VCToolsInstallDir) {
        $env:Path = "$env:SystemRoot\System32;$env:SystemRoot;$env:ProgramFiles\dotnet;$PSHOME"
        Import-Module "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll"
        Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
    }
    if ((Get-Command link.exe -CommandType Application).Source -notlike '*\VC\Tools\MSVC\*') { throw 'Expected the MSVC linker.' }
    $flags += '-p:IlcUseEnvironmentalTools=true'
}
$variants = @('ZenPredicator')
if ($Measure) { $variants += 'Ado', 'Dapper' }
foreach ($tfm in $Framework) {
    $output = Join-Path $root "artifacts/aot/$RuntimeIdentifier/$tfm"
    $exe = if ($IsWindows) { "ZenPredicator.AotTests.exe" } else { "ZenPredicator.AotTests" }
    foreach ($variant in $variants) {
        $baseline = if ($variant -eq 'ZenPredicator') { '' } else { $variant }
        dotnet publish "$root/tests/ZenPredicator.AotTests" @flags -f $tfm "-p:Baseline=$baseline" -o "$output/$variant"
        $line = & "$output/$variant/$exe"
        if ($line -ne 'checksum=8 warm_bytes=0') { throw "Failed validation for $tfm $variant. $line" }
        Write-Host "$RuntimeIdentifier $tfm $variant $line"
    }
    if ($Measure) {
        $rows = foreach ($pair in 1..8) {
            for ($index = 0; $index -lt $variants.Count; $index++) {
                $variant = $variants[($index + $pair) % $variants.Count]
                $binary = Get-Item "$output/$variant/$exe"
                $start = [Diagnostics.ProcessStartInfo]::new($binary.FullName, '--query-only')
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardOutput = $true
                $timer = [Diagnostics.Stopwatch]::StartNew()
                $process = [Diagnostics.Process]::Start($start)
                try {
                    $line = $process.StandardOutput.ReadToEnd().Trim()
                    $process.WaitForExit()
                    $timer.Stop()
                    if ($process.ExitCode -ne 0 -or $line -ne 'checksum=8') { throw "Unexpected result $line" }
                    [pscustomobject]@{
                        Variant = $variant
                        Pair = $pair
                        Position = $index + 1
                        BinaryBytes = $binary.Length
                        ProcessMs = $timer.Elapsed.TotalMilliseconds.ToString('F5', [Globalization.CultureInfo]::InvariantCulture)
                    }
                } finally { $process.Dispose() }
            }
        }
        $rows | Export-Csv "$output/process.tsv" -Delimiter "`t" -UseQuotes Never
    }
}
