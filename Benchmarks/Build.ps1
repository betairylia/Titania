[CmdletBinding()]
param(
    [string]$Output = '',
    [string]$EditorPath = 'F:\Unity\6000.5.6f1\Editor\Unity.exe'
)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$family = Join-Path (Split-Path $project -Parent) 'Caelix-family'
if (!$Output) { $Output = Join-Path $family 'Benchmarks/build/TitaniaBenchmark.exe' }
$Output = [IO.Path]::GetFullPath($Output)
$buildDir = Split-Path $Output -Parent
[IO.Directory]::CreateDirectory($buildDir) | Out-Null
$lockPath = Join-Path $family 'Benchmarks/build.lock'
$lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
$backups = @()
$utf8 = [Text.UTF8Encoding]::new($false)
try {
    $provenance = [ordered]@{ schema=1; utc=[DateTime]::UtcNow.ToString('o'); profile='gameplay-contact-counters'; repositories=@() }
    foreach ($repo in @($project, (Join-Path $family 'Caelix'), (Join-Path $family 'Caelix-Core'), (Join-Path $family 'Caelix-physics'), (Join-Path $family 'com.jiaozi158.unity-physically-based-sky-urp'))) {
        $head = & git -C $repo rev-parse HEAD
        if ($LASTEXITCODE -ne 0) { throw "Cannot read revision: $repo" }
        $dirty = @(& git -C $repo ls-files --modified --others --exclude-standard)
        $files = @($dirty | Sort-Object -Unique | ForEach-Object {
            $path = Join-Path $repo $_
            [ordered]@{path=$_; sha256=if(Test-Path -LiteralPath $path -PathType Leaf){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}else{'deleted'}}
        })
        $provenance.repositories += [ordered]@{path=$repo; head="$head"; workingFiles=$files}
    }
    $workspace = [IO.Path]::GetFullPath((Join-Path $family 'Benchmarks/workspace'))
    $buildProject = Join-Path $workspace 'Titania'
    function Sync-BenchmarkDirectory([string]$source, [string]$destination) {
        $destination = [IO.Path]::GetFullPath($destination)
        if (!$destination.StartsWith($workspace + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Copy target outside benchmark workspace: $destination"
        }
        # /MIR removes stale inputs only inside the verified disposable workspace.
        & robocopy $source $destination /MIR /XD .git Library Temp Obj Logs /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copy failed: $source" }
    }
    foreach ($folder in @('Assets','Packages','ProjectSettings')) {
        Sync-BenchmarkDirectory (Join-Path $project $folder) (Join-Path $buildProject $folder)
    }
    $manifestPath = Join-Path $buildProject 'Packages/manifest.json'
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    foreach ($dependency in $manifest.dependencies.PSObject.Properties) {
        if ($dependency.Value.StartsWith('file:')) {
            $source = [IO.Path]::GetFullPath((Join-Path (Join-Path $project 'Packages') $dependency.Value.Substring(5)))
            $destination = Join-Path $workspace ('LocalPackages/' + $dependency.Name)
            Sync-BenchmarkDirectory $source $destination
            $dependency.Value = 'file:' + $destination.Replace('\','/')
        }
    }
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 16), $utf8)
    foreach ($path in @((Join-Path $workspace 'LocalPackages/ink.irylia.caelix.core/Runtime/BlockEncoding.cs'), (Join-Path $workspace 'LocalPackages/ink.irylia.caelix/Runtime/Rendering/Shaders/def/CaelixMaterialConfig.hlsl'))) {
        $original = [IO.File]::ReadAllBytes($path)
        $source = $utf8.GetString($original)
        $pattern = '(?m)^#define CAELIX_PACKED_SCENE_COLOR\r?$'
        if ([regex]::Matches($source, $pattern).Count -ne 1) { throw "Expected one packed-mode define in $path" }
        $temporary = [regex]::Replace($source, $pattern, '// BENCHMARK BUILD: gameplay encoding')
        $backupPath = Join-Path $buildDir ((Split-Path $path -Leaf) + '.restore')
        [IO.File]::WriteAllBytes($backupPath, $original)
        [IO.File]::WriteAllText($path, $temporary, $utf8)
        $backups += @{path=$path; bytes=$original; backup=$backupPath; hash=(Get-FileHash -LiteralPath $path).Hash}
    }
    & unity.exe build $buildProject --target StandaloneWindows64 --execute-method Titania.Benchmarks.VoxelBenchmarkBuild.Build --output-path $Output --editor-path $EditorPath --log-file (Join-Path $buildDir 'Build.log') --allow-dirty-build --no-tail --timeout 1800
    if ($LASTEXITCODE -ne 0) { throw "Unity build failed ($LASTEXITCODE). See $buildDir/Build.log" }
    if (!(Test-Path -LiteralPath $Output)) { throw 'Build returned success without a player executable' }
    $provenance.executableSha256 = (Get-FileHash -LiteralPath $Output).Hash
    $json = $provenance | ConvertTo-Json -Depth 12
    [IO.File]::WriteAllText((Join-Path $buildDir 'build.json'), $json, $utf8)
    $streaming = Join-Path $buildDir (([IO.Path]::GetFileNameWithoutExtension($Output)) + '_Data/StreamingAssets')
    [IO.Directory]::CreateDirectory($streaming) | Out-Null
    [IO.File]::WriteAllText((Join-Path $streaming 'benchmark-build.json'), $json, $utf8)
    Write-Output "Built $Output"
}
finally {
    foreach ($entry in $backups) {
        if ((Get-FileHash -LiteralPath $entry.path).Hash -eq $entry.hash) {
            [IO.File]::WriteAllBytes($entry.path, $entry.bytes)
            Remove-Item -LiteralPath $entry.backup
        } else {
            Write-Warning "Concurrent edit detected; restore manually from $($entry.backup) to $($entry.path)"
        }
    }
    $lock.Dispose()
}
