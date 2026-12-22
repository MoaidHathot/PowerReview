#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string] $Version = ([xml](Get-Content -Raw "$PSScriptRoot/src/Directory.Build.props")).Project.PropertyGroup.Version,
    [switch] $PortableOnly,
    [switch] $SmokeTest
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Build Studio on Windows.' }
$out = Join-Path $PSScriptRoot 'artifacts'
$payload = Join-Path $out "win-x64-$Version"
$name = 'PowerReviewer-Studio-win-x64'
$zip = Join-Path $out "$name.zip"
$msi = Join-Path $out "$name.msi"
$staging = Join-Path $out ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $out | Out-Null

try {
    & dotnet publish "$PSScriptRoot/src/PowerReviewer.Studio" -c Release -r win-x64 --self-contained true `
        --nologo -v minimal -o $staging -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version"
    if ($LASTEXITCODE) { throw 'Studio publish failed.' }
    foreach ($file in 'PowerReviewer.Studio.exe','Studio.Core.dll','WebView2Loader.dll','coreclr.dll',
        'PowerReviewer.exe','PowerReviewer.dll','PowerReviewer.runtimeconfig.json',
        'wwwroot/index.html','wwwroot/studio.js','wwwroot/studio.css','wwwroot/worker.js','wwwroot/THIRD-PARTY-NOTICES.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $staging $file))) { throw "Missing $file in Studio distribution." }
    }
    Copy-Item "$PSScriptRoot/README.md","$PSScriptRoot/studio.example.json" -Destination $staging
    if (Test-Path -LiteralPath $payload) {
        if (Get-Process PowerReviewer.Studio -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $payload 'PowerReviewer.Studio.exe')) {
            throw "This build is open. Choose another version or close the app before publishing to $payload."
        }
        if ((Get-Item -LiteralPath $payload).LinkType -or !(Test-Path "$payload/PowerReviewer.Studio.exe")) {
            throw "Expected a generated Studio distribution in $payload."
        }
        Remove-Item -LiteralPath $payload -Force -Recurse
    }
    Move-Item -LiteralPath $staging -Destination $payload
} finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Force -Recurse }
}

if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip)
$packages = @($zip)
if (!$PortableOnly) {
    & dotnet build "$PSScriptRoot/installer/Studio.wixproj" -c Release --nologo "-p:StudioVersion=$Version"
    if ($LASTEXITCODE -or !(Test-Path $msi)) { throw 'Studio MSI build failed.' }
    $packages += $msi
}
if ($SmokeTest) {
    & "$PSScriptRoot/Test-Package.ps1" -Packages $packages -Payload $payload
}
$packages | ForEach-Object { Get-Item -LiteralPath $_ } | Select-Object FullName,Length
