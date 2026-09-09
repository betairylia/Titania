[CmdletBinding()]
param(
    [ValidateSet('smoke','standard')][string]$Profile = 'smoke',
    [ValidateSet('join','corruption','physics-contact','alien-wire','mixed')][string[]]$Cases = @('join','corruption','physics-contact','alien-wire','mixed'),
    [int]$Repeats = 1,
    [ValidateSet('full','upload-only')][string]$RenderMode = 'full',
    [ValidateSet('bulk','point')][string]$EditMode = 'bulk',
    [string]$Player = '',
    [string]$Output = '',
    [int]$TimeoutSeconds = 300
)
$ErrorActionPreference = 'Stop'
$family = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'Caelix-family'
if (!$Player) { $Player = Join-Path $family 'Benchmarks/build/TitaniaBenchmark.exe' }
if (!$Output) { $Output = Join-Path $family ('Benchmarks/runs/' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')) }
$Player = [IO.Path]::GetFullPath($Player)
$Output = [IO.Path]::GetFullPath($Output)
if (!(Test-Path -LiteralPath $Player)) { throw "Build the player first: $Player" }
if (Test-Path -LiteralPath $Output) { throw "Use a fresh output directory: $Output" }
if ($Repeats -lt 1 -or $TimeoutSeconds -lt 1) { throw 'Repeats and timeout must be positive' }
[IO.Directory]::CreateDirectory($Output) | Out-Null
$warmup = if($Profile -eq 'smoke'){16}else{256}
$ticks = if($Profile -eq 'smoke'){64}else{512}
$size = if($Profile -eq 'smoke'){16}else{128}
$tiles = if($Profile -eq 'smoke'){2}else{4}
$results = @()
foreach ($case in $Cases) {
    for ($repeat=1; $repeat -le $Repeats; $repeat++) {
        $dir = Join-Path $Output "$case-$repeat"
        [IO.Directory]::CreateDirectory($dir) | Out-Null
        $arguments = @('-force-d3d12','-screen-fullscreen','0','-screen-width','1280','-screen-height','720',
            '-benchmark-case',$case,'-benchmark-output',$dir,'-benchmark-warmup',"$warmup",
            '-benchmark-render',$RenderMode,
            '-benchmark-edit',$EditMode,
            '-benchmark-ticks',"$ticks",'-benchmark-size',"$size",'-benchmark-tiles',"$tiles",'-logFile',(Join-Path $dir 'Player.log'))
        # Start-Process joins argument arrays. Quote each argument explicitly for paths containing spaces.
        if (($arguments -join '') -match '"') { throw 'Double quotes in argument paths are unsupported' }
        $quoted = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
        Write-Output "Running $case repetition $repeat -> $dir"
        $process = Start-Process -FilePath $Player -ArgumentList $quoted -WorkingDirectory (Split-Path $Player -Parent) -WindowStyle Hidden -PassThru
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while (!$process.WaitForExit(1000)) {
            if ([DateTime]::UtcNow -gt $deadline) {
                $process.Kill()
                $process.WaitForExit()
                @{state='timeout'; timeoutSeconds=$TimeoutSeconds} | ConvertTo-Json | Set-Content (Join-Path $dir 'runner-status.json')
                break
            }
        }
        $process.Refresh()
        $summaryPath = Join-Path $dir 'summary.json'
        $summary = if(Test-Path -LiteralPath $summaryPath){Get-Content -Raw -LiteralPath $summaryPath | ConvertFrom-Json}else{$null}
        $passed = $process.ExitCode -eq 0 -and $summary -and $summary.status -eq 'passed'
        $logPath = Join-Path $dir 'Player.log'
        $log = if(Test-Path -LiteralPath $logPath){Get-Content -Raw -LiteralPath $logPath}else{''}
        $warnings = @([regex]::Matches($log, '(?m)^.*(?:Leak Detected :|Ran out of Graphics Ring Buffer).*$') | ForEach-Object { $_.Value.Trim() })
        $results += [ordered]@{case=$case; repeat=$repeat; passed=[bool]$passed; exitCode=$process.ExitCode; directory=$dir; warnings=$warnings; summary=$summary}
        ConvertTo-Json -InputObject $results -Depth 16 | Set-Content (Join-Path $Output 'suite.json')
        Write-Output "$case repetition $repeat passed=$passed exit=$($process.ExitCode)"
    }
}
Write-Output "Results: $Output"
if (@($results | Where-Object { !$_.passed }).Count) { throw 'One or more benchmark cases failed; inspect suite.json and Player.log' }
