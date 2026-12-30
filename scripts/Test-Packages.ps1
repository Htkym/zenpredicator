param(
    [string]$Packages = (Join-Path $PSScriptRoot '../artifacts/packages'),
    [ValidateSet('net10.0','net11.0')][string[]]$Framework = @('net10.0','net11.0'),
    [switch]$UseSdk10,
    [string]$ReleaseCommit
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$feed = (Resolve-Path $Packages).Path
$runtime = 'ZenPredicator','ZenPredicator.Abstractions','ZenPredicator.Sql','ZenPredicator.Dapper','ZenPredicator.EntityFrameworkCore'
$version = ([xml](Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$documents = Get-Item "$PSScriptRoot/../README.md", "$PSScriptRoot/../README.ja.md", "$PSScriptRoot/../llms.txt",
    "$PSScriptRoot/../docs/packages/*.md", "$PSScriptRoot/../docs/api/*.md"
$versionPattern = '(?i)(?:/v|\bZenPredicator(?:[.-][\w-]+)*[`"]?(?:/|\s+(?:--version\s+|Version=")?v?)|^Version )(?<version>\d+\.\d+\.\d+(?:-[\w.-]+)?)'
foreach ($document in $documents) {
    $references = [regex]::Matches((Get-Content -LiteralPath $document.FullName -Raw), "(?m)$versionPattern")
    if (!$references.Count) { throw "Missing ZenPredicator version in $document" }
    foreach ($reference in $references) {
        if ($reference.Groups['version'].Value -cne $version) {
            throw "Expected ZenPredicator $version in $document, found $($reference.Value)"
        }
    }
}
$manifest = foreach ($id in $runtime + 'ZenPredicator.CodeFixes') {
    foreach ($extension in 'nupkg','snupkg') {
        $file = Get-Item -LiteralPath (Join-Path $feed "$id.$version.$extension")
        $archive = [IO.Compression.ZipFile]::OpenRead($file.FullName)
        try {
            $files = $archive.Entries.FullName
            $type = if ($extension -eq 'snupkg') { 'pdb' } else { 'dll' }
            if ($id -in $runtime) {
                foreach ($tfm in 'net10.0','net11.0') {
                    if ("lib/$tfm/$id.$type" -notin $files) { throw "Missing $tfm $type in $id" }
                    if ($extension -eq 'nupkg') {
                        $reader = [IO.StreamReader]::new($archive.GetEntry("lib/$tfm/$id.xml").Open())
                        try { $doc = ([xml]$reader.ReadToEnd()).doc } finally { $reader.Dispose() }
                        if ($doc.assembly.name -cne $id -or !$doc.members.member.summary) { throw "Missing XML documentation in $id $tfm" }
                    }
                }
            }
            if ($id -in 'ZenPredicator','ZenPredicator.CodeFixes') {
                $assembly = if ($id -eq 'ZenPredicator') { 'ZenPredicator.SourceGenerator' } else { $id }
                if ("analyzers/dotnet/cs/$assembly.$type" -notin $files) { throw "Missing analyzer $type in $id" }
            }
            $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
            try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata } finally { $reader.Dispose() }
            if ($metadata.id -cne $id -or $metadata.version -ne $version -or !$metadata.tags -or
                !$metadata.description -or $metadata.description -eq 'Package Description' -or !$metadata.repository.commit) { throw "Incomplete metadata in $id" }
            if ($ReleaseCommit) {
                if ($metadata.repository.commit -cne $ReleaseCommit) { throw "Wrong source revision in $($file.Name)" }
                [ordered]@{ Name = $file.Name; Size = $file.Length; SHA256 = (Get-FileHash $file.FullName).Hash }
            }
            if ($extension -eq 'snupkg') { continue }
            foreach ($document in 'README.md','AGENTS.md') {
                if ($document -cnotin $files) { throw "Missing $document in $id" }
                $reader = [IO.StreamReader]::new($archive.GetEntry($document).Open())
                try {
                    $heading = $reader.ReadLine()
                    $body = $reader.ReadToEnd()
                } finally { $reader.Dispose() }
                $expected = if ($document -eq 'AGENTS.md') { "# $id $version" } else { "# $id" }
                if ($heading -cne $expected -or !$body.Contains("/v$version/llms.txt")) {
                    throw "Wrong package or documentation version in $id $document"
                }
            }
            $deps = @($metadata.dependencies.group.dependency.id | Where-Object { $_ })
            if ($deps -match '^(Zendiator|ZenValidation|ZenMapper|Microsoft.Extensions.DependencyInjection)') { throw "Unexpected $id dependency" }
            if ($id -eq 'ZenPredicator.Abstractions' -and $deps.Count -ne 0) { throw "Unexpected contract dependency" }
            if ($id -eq 'ZenPredicator' -and ($deps | Where-Object { $_ -ne 'ZenPredicator.Abstractions' })) { throw "Unexpected core dependency" }
        } finally { $archive.Dispose() }
    }
}
$work = [IO.Directory]::CreateTempSubdirectory("ZenPredicator-consumer-").FullName
Push-Location $work
try {
    $localSource = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources>
    <clear />
    <add key="staged" value="$localSource" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="staged"><package pattern="ZenPredicator*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content NuGet.Config
    foreach ($tfm in $Framework) {
        $sdk = if ($UseSdk10 -and $tfm -eq 'net10.0') { '10.0.100' } else { '11.0.100' }
        Set-Content global.json (@{sdk=@{version=$sdk;rollForward='latestFeature'}} | ConvertTo-Json)
        foreach ($package in 'ZenPredicator','ZenPredicator.Dapper','ZenPredicator.EntityFrameworkCore') {
            $folder = New-Item -ItemType Directory -Path "$tfm-$package"
            $sql = $package -eq 'ZenPredicator.Dapper'
            $ef = $package -eq 'ZenPredicator.EntityFrameworkCore'
            $extra = if ($ef) {
                $versions = ([xml](Get-Content "$PSScriptRoot/../Directory.Packages.props" -Raw)).Project.PropertyGroup.EfVersion
                $efVersion = if ($tfm -eq 'net10.0') { $versions[0] } else { $versions[1].InnerText }
                "<PackageReference Include=""ZenPredicator.Dapper"" Version=""$version"" />
                <PackageReference Include=""Microsoft.EntityFrameworkCore.Sqlite"" Version=""$efVersion"" />"
            } elseif (!$sql) { "<PackageReference Include=""ZenPredicator.CodeFixes"" Version=""$version"" PrivateAssets=""all"" />" }
            @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$tfm</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <RestorePackagesPath>../cache</RestorePackagesPath>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$package" Version="$version" />
    $extra
  </ItemGroup>
</Project>
"@ | Set-Content "$folder/Consumer.csproj"
            $check = if ($sql) { 'if (predicate.ToSql(SqlDialect.Sqlite, RowFields.CreateMap()).Text != "\"key\" = @zp0") throw new System.Exception();' }
            else { 'if (!predicate.ToExpression().Compile()(new Row(42))) throw new System.Exception();' }
            @"
using ZenPredicator;
[assembly: ZenEntity(typeof(System.Version))]
var predicate = Filter.For<Row>().Equal(RowFields.Id, 42);
$check
[ZenEntity]
internal record Row([property: ZenColumn("key")] int Id);
"@ | Set-Content "$folder/Program.cs"
            if ($ef) { Copy-Item "$PSScriptRoot/../samples/StandaloneEfAndDapper/Program.cs" "$folder/Program.cs" }
            dotnet restore "$folder/Consumer.csproj" --configfile NuGet.Config
            dotnet run --project "$folder/Consumer.csproj" -c Release --no-restore
            if (!$ef -and !(Select-String -LiteralPath "$folder/bin/Release/$tfm/Consumer.xml" -SimpleMatch 'T:System.VersionFields')) {
                throw "Missing generated documentation for $package $tfm"
            }
            $plan = "$folder/obj/ZenPredicatorPlan.md"
            if (!(Select-String -LiteralPath $plan -SimpleMatch 'Fields') -or
                (Get-FileHash $plan).Hash -ne (Get-FileHash "$folder/obj/Release/$tfm/ZenPredicatorPlan.md").Hash) {
                throw "Missing or inconsistent build plan for $package $tfm"
            }
            Write-Host "$package $tfm SDK $(dotnet --version) passed"
        }
    }
} finally {
    Pop-Location
    if ([IO.Path]::GetFileName($work).StartsWith("ZenPredicator-consumer-") -and [IO.Path]::GetDirectoryName($work) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
if ($ReleaseCommit) {
    [ordered]@{ SourceCommit = $ReleaseCommit; Version = $version; Files = $manifest } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $feed 'manifest.json') -Encoding utf8NoBOM
}
