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
$staging = Join-Path $out ([guid]::NewGuid().ToString('N'))
$app = "win-x64-$Version"
$payload = Join-Path $staging $app
$name = 'PowerReviewer-Studio-win-x64'
$zip = Join-Path $staging "$name.zip"
$msi = Join-Path $staging "$name.msi"
$installer = Join-Path $PSScriptRoot 'installer/Studio.wixproj'
$cleanup = $true
New-Item -ItemType Directory -Force -Path $out | Out-Null
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    & dotnet publish "$PSScriptRoot/src/PowerReviewer.Studio" -c Release -r win-x64 --self-contained true `
        --nologo -v minimal -o $payload -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version"
    if ($LASTEXITCODE) { throw 'Studio publish failed.' }
    foreach ($file in 'PowerReviewer.Studio.exe','Studio.Core.dll','WebView2Loader.dll','coreclr.dll',
        'PowerReviewer.exe','PowerReviewer.dll','PowerReviewer.runtimeconfig.json',
        'wwwroot/index.html','wwwroot/studio.js','wwwroot/studio.css','wwwroot/worker.js','wwwroot/THIRD-PARTY-NOTICES.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $payload $file))) { throw "Missing $file in Studio distribution." }
    }
    Copy-Item "$PSScriptRoot/README.md","$PSScriptRoot/studio.example.json" -Destination $payload
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip)
    $packages = @($zip)
    if (!$PortableOnly) {
        & dotnet restore $installer -v quiet
        if ($LASTEXITCODE) { throw "WiX restore failed (exit $LASTEXITCODE)." }
        # WiX normally hard-links its outputs to obj/Release. A shared intermediate
        # could therefore overwrite the published installer *during* compilation.
        & dotnet build $installer -c Release --no-restore --nologo --output $staging `
            "-p:StudioVersion=$Version" "-p:StudioPayload=$payload" "-p:IntermediateOutputPath=$staging/obj/" `
            -p:CreateHardLinksForCopyFilesToOutputDirectoryIfPossible=false
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath $msi)) { throw "Studio MSI build failed (exit $LASTEXITCODE)." }
        $packages += $msi
    }
    if ($SmokeTest) {
        # Windows Installer's COM reader can keep the MSI open past view.Close().
        # End the reader process before attempting to promote the staged files.
        foreach ($package in $packages) {
            & pwsh -NoProfile -NonInteractive -File "$PSScriptRoot/Test-Package.ps1" -Packages $package -Payload $payload
            if ($LASTEXITCODE) { throw "Package smoke test failed: $package (exit $LASTEXITCODE)." }
        }
    }

    # A failed MSI build or smoke test must never leave a new ZIP beside an old
    # installer. Rename on the same volume, retaining the previous set until all
    # destinations have been replaced (including when a file is in use).
    $existing = Join-Path $out $app
    if (Test-Path -LiteralPath $existing) {
        if (Get-Process PowerReviewer.Studio -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $existing 'PowerReviewer.Studio.exe')) {
            throw "This build is open. Choose another version or close the app before publishing to $existing."
        }
        if ((Get-Item -LiteralPath $existing).LinkType -or !(Test-Path "$existing/PowerReviewer.Studio.exe")) {
            throw "Expected a generated Studio distribution in $existing."
        }
    }
    $entries = @($app) + @($packages | Split-Path -Leaf)
    if (Test-Path -LiteralPath (Join-Path $staging "$name.wixpdb")) { $entries += "$name.wixpdb" }
    $previous = New-Item -ItemType Directory -Path (Join-Path $staging 'previous')
    $moved = @()
    try {
        foreach ($entry in $entries) {
            $old = Join-Path $out $entry
            if (Test-Path -LiteralPath $old) { Move-Item -LiteralPath $old -Destination $previous.FullName }
            Move-Item -LiteralPath (Join-Path $staging $entry) -Destination $out
            $moved += $entry
        }
    } catch {
        $cleanup = $false
        Write-Warning "Restoring previous packages. If recovery fails, retain $staging."
        foreach ($entry in $moved) { Move-Item -LiteralPath (Join-Path $out $entry) -Destination $staging }
        Get-ChildItem -LiteralPath $previous.FullName -Force | Move-Item -Destination $out
        $cleanup = $true
        throw
    }
    $packages | ForEach-Object { Get-Item -LiteralPath (Join-Path $out (Split-Path $_ -Leaf)) } | Select-Object FullName,Length
} finally {
    if ($cleanup -and (Test-Path -LiteralPath $staging)) {
        try { Remove-Item -LiteralPath $staging -Force -Recurse }
        catch { Write-Warning "Could not remove staging directory $staging`: $_" }
    }
}
