# Builds the app and out\FeatherCap-Setup-<version>.exe. Needs only the .NET 10 SDK.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$app = Join-Path $root 'out\app'
$version = ([xml](Get-Content (Join-Path $root 'FeatherCap.csproj') -Raw)).Project.PropertyGroup.Version

dotnet publish (Join-Path $root 'FeatherCap.csproj') -c Release -o $app --no-self-contained -v q -nologo
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

$versionFile = Join-Path $root 'out\Version.cs'
"static partial class Setup { public const string Version = `"$version`"; }" | Out-File $versionFile -Encoding utf8
$setup = Join-Path $root "out\FeatherCap-Setup-$version.exe"
$options = @('/nologo', '/target:winexe', '/optimize', '/codepage:65001', "/out:$setup",
    "/win32icon:$root\assets\feathercap.ico", "/win32manifest:$root\installer\setup.manifest",
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Core.dll', '/r:Microsoft.CSharp.dll',
    "/resource:$root\assets\logo.png,logo.png")
foreach ($f in 'FeatherCap.exe', 'FeatherCap.dll', 'FeatherCap.deps.json', 'FeatherCap.runtimeconfig.json') { $options += "/resource:$app\$f,$f" }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" $options "$root\installer\Setup.cs" $versionFile
if ($LASTEXITCODE) { throw 'installer build failed' }
Write-Host "Done: $setup"
