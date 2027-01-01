param(
    [ValidateSet('win-x64', 'win-arm64', 'win-x86')]
    [string]$Rid = 'win-x64',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $root 'Directory.Build.props'
$appProject = Join-Path $root 'src\WslManager.csproj'
$testProject = Join-Path $root 'tests\WslManager.Tests.csproj'

function Get-MsBuildProperty {
    param([string]$XmlPath, [string]$Name)
    $doc = [xml]([IO.File]::ReadAllText($XmlPath, [Text.Encoding]::UTF8))
    $node = $doc.SelectSingleNode("/Project/PropertyGroup/$Name")
    if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
        return $node.InnerText.Trim()
    }
    return $null
}

Push-Location -LiteralPath $root
$stage = Join-Path $root ('build-tmp-' + [guid]::NewGuid().ToString('N'))
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $root '.cache'
    $env:NUGET_PACKAGES = Join-Path $root '.cache\packages'
    $config = Join-Path $root 'NuGet.Config'

    $version = Get-MsBuildProperty -XmlPath $propsPath -Name 'Version'
    if (-not $version -or $version -notmatch '^\d+\.\d+\.\d+') { throw "Invalid or missing Version in $propsPath" }
    $copyright = Get-MsBuildProperty -XmlPath $propsPath -Name 'Copyright'
    $assemblyName = Get-MsBuildProperty -XmlPath $appProject -Name 'AssemblyName'
    if (-not $assemblyName) { $assemblyName = [IO.Path]::GetFileNameWithoutExtension($appProject) }

    if (-not $SkipTests) {
        Write-Host "[1/3] Build and run offline tests ($Configuration)"
        if (-not $NoRestore) {
            & dotnet restore $testProject --configfile $config -p:NuGetAudit=false
            if ($LASTEXITCODE) { throw 'Test restore failed.' }
        }
        & dotnet run --project $testProject -c $Configuration --no-restore
        if ($LASTEXITCODE) { throw 'Offline tests failed.' }
    }

    Write-Host "[2/3] Publish $Rid single-file EXE ($assemblyName v$version, $Configuration)"
    $publishArgs = @(
        'publish', $appProject,
        '-c', $Configuration,
        '-r', $Rid,
        '--self-contained', 'false',
        '-p:PublishSingleFile=true',
        '-p:DebugType=none',
        '-p:NuGetAudit=false',
        "-p:RestoreConfigFile=$config",
        '-o', $stage
    )
    if ($NoRestore) { $publishArgs += '--no-restore' }
    & dotnet @publishArgs
    if ($LASTEXITCODE) { throw 'Publish failed.' }

    $app = Join-Path $stage "$assemblyName.exe"
    $extraFiles = @(Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object { $_.FullName -ne $app })
    if ($extraFiles.Count) { throw "Unexpected additional publish files: $($extraFiles.Name -join ', ')" }

    $fileInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($app)
    if ($fileInfo.ProductVersion -ne $version) { throw "Published ProductVersion '$($fileInfo.ProductVersion)' does not match Directory.Build.props Version '$version'." }
    if ($copyright -and $fileInfo.LegalCopyright -ne $copyright) { throw "Published LegalCopyright '$($fileInfo.LegalCopyright)' does not match Directory.Build.props Copyright '$copyright'." }

    Write-Host "[3/3] Install versioned release ($assemblyName-v$version-$Rid.exe)"
    $dist = Join-Path $root 'dist'
    [IO.Directory]::CreateDirectory($dist) | Out-Null
    $target = Join-Path $dist "$assemblyName-v$version-$Rid.exe"
    if (Test-Path -LiteralPath $target) { [IO.File]::Replace($app, $target, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($app, $target) }
    Write-Host "Build succeeded: $target (v$version, $Rid, $copyright)" -ForegroundColor Green
} catch { Write-Host "Build failed: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
finally {
    if (Test-Path -LiteralPath $stage) { [IO.Directory]::Delete($stage, $true) }
    Pop-Location
}
