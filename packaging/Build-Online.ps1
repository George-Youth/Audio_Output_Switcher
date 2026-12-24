param(
    [string] $DotNet = 'dotnet',
    [string] $Iscc = 'ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $root 'obj\online-payload'
$project = Join-Path $root 'AudioSwitcher.csproj'
$scriptFile = Join-Path $PSScriptRoot 'AudioSwitcher.iss'

$options = '-p:DebugType=None', '-p:DebugSymbols=false', '-p:IncludeSourceRevisionInInformationalVersion=false'
& $DotNet publish $project -c Release -r win-x64 --self-contained false -o $payload @options
if ($LASTEXITCODE -ne 0) { throw 'Publishing AudioSwitcher failed. Use a .NET 10 SDK.' }

$config = Get-Content -Raw -LiteralPath (Join-Path $payload 'AudioSwitcher.runtimeconfig.json') | ConvertFrom-Json
$desktop = $config.runtimeOptions.frameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App'
if ($desktop.version -notmatch '^10\.0\.') { throw 'Expected a framework-dependent .NET 10 desktop application.' }
& $Iscc /Qp "/DPayloadDir=$payload" $scriptFile
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

$version = (Get-Item -LiteralPath (Join-Path $payload 'AudioSwitcher.exe')).VersionInfo.ProductVersion
$setup = Join-Path $root "dist\AudioSwitcher-Setup-$version-win-x64-online.exe"
Get-FileHash -Algorithm SHA256 -LiteralPath $setup | Format-List
