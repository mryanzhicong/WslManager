$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
$stage = Join-Path $root ('build-tmp-' + [guid]::NewGuid().ToString('N'))
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $root '.cache'
    $env:NUGET_PACKAGES = Join-Path $root '.cache\packages'
    $config = Join-Path $root 'NuGet.Config'
    Write-Host '[1/3] Build and run offline tests'
    & dotnet restore tests\WslManager.Tests.csproj --configfile $config -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Test restore failed.' }
    & dotnet run --project tests\WslManager.Tests.csproj -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Offline tests failed.' }
    Write-Host '[2/3] Publish Windows x64 framework-dependent single-file EXE'
    & dotnet publish src\WslManager.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -p:NuGetAudit=false -p:RestoreConfigFile=$config -o $stage
    if ($LASTEXITCODE) { throw 'Publish failed.' }
    $app = Join-Path $stage 'WslManager.exe'
    $extraFiles = @(Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object { $_.FullName -ne $app })
    if ($extraFiles.Count) { throw "Unexpected additional publish files: $($extraFiles.Name -join ', ')" }
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($app).ProductVersion
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $version" }
    Write-Host '[3/3] Install versioned release'
    $dist = Join-Path $root 'dist'
    [IO.Directory]::CreateDirectory($dist) | Out-Null
    $target = Join-Path $dist "WslManager-v$version-win-x64.exe"
    if (Test-Path -LiteralPath $target) { [IO.File]::Replace($app, $target, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($app, $target) }
    Write-Host "Build succeeded: $target" -ForegroundColor Green
} catch { Write-Host "Build failed: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
finally {
    if (Test-Path -LiteralPath $stage) { [IO.Directory]::Delete($stage, $true) }
    Pop-Location
}
