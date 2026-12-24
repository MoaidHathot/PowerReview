#requires -Version 7.4
# Exercise replacement and rollback using a disposable output directory. Real
# compilation, MSI extraction and launches are covered by Publish.ps1 -SmokeTest.
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This test requires Windows file locking.' }
$base = Join-Path $env:LOCALAPPDATA 'Temp/opencode'
if (!(Test-Path $base)) { $base = [IO.Path]::GetTempPath() }
$root = New-Item -Type Directory -Path (Join-Path $base ('Studio publish ' + [guid]::NewGuid()))
$publish = Join-Path $root 'Publish.ps1'
$output = Join-Path $root 'artifacts'
$package = 'PowerReviewer-Studio-win-x64'

function dotnet {
    $global:LASTEXITCODE = 0
    switch ($args[0]) {
        'restore' { return }
        'publish' {
            $folder = $args[[array]::IndexOf($args, '-o') + 1]
            New-Item -ItemType Directory (Join-Path $folder 'wwwroot') -Force | Out-Null
            foreach ($item in 'PowerReviewer.Studio.exe','Studio.Core.dll','WebView2Loader.dll','coreclr.dll',
                'PowerReviewer.exe','PowerReviewer.dll','PowerReviewer.runtimeconfig.json',
                'wwwroot/index.html','wwwroot/studio.js','wwwroot/studio.css','wwwroot/worker.js','wwwroot/THIRD-PARTY-NOTICES.txt') {
                [IO.File]::WriteAllText((Join-Path $folder $item), $buildTag)
            }
        }
        'build' {
            if ($failBuild) { $global:LASTEXITCODE = 7; return }
            $folder = $args[[array]::IndexOf($args, '--output') + 1]
            [IO.File]::WriteAllText((Join-Path $folder "$package.msi"), $buildTag)
        }
        default { throw "Unexpected tool call: $args" }
    }
}

function Snapshot {
    (Get-ChildItem -LiteralPath $output -Recurse -File | Sort-Object FullName | ForEach-Object {
        "$($_.FullName) $((Get-FileHash -LiteralPath $_.FullName).Hash)"
    }) -join "`n"
}

try {
    foreach ($file in 'Publish.ps1','Test-Package.ps1','README.md','studio.example.json') {
        Copy-Item (Join-Path $PSScriptRoot "../studio/$file") $root
    }
    $buildTag = 'first'
    & $publish -Version 1.0.0 | Out-Null
    $before = Snapshot
    $buildTag = 'second'
    foreach ($failure in 'build','smoke','locked') {
        $failBuild = $failure -eq 'build'
        $lock = if ($failure -eq 'locked') { [IO.File]::Open((Join-Path $output "$package.msi"), 'Open', 'Read', 'None') }
        $failed = $false
        try { & $publish -Version 1.0.0 -SmokeTest:($failure -eq 'smoke') 2>$null | Out-Null }
        catch { $failed = $true }
        finally { if ($lock) { $lock.Dispose() } }
        if (!$failed -or $before -ne (Snapshot)) { throw "$failure did not preserve the last good release." }
    }
    & $publish -Version 1.0.0 | Out-Null
    if ((Get-Content -Raw (Join-Path $output "$package.msi")) -ne 'second') { throw 'Replacement failed.' }
    $buildTag = 'portable'
    & $publish -Version 1.0.1 -PortableOnly | Out-Null
    if (!(Test-Path (Join-Path $output 'win-x64-1.0.1/Studio.Core.dll'))) { throw 'Portable publish failed.' }
    Write-Host 'Studio publish passed: build and smoke failures, locked destination rollback, replacement, portable output.'
} finally { Remove-Item -LiteralPath $root -Recurse -Force }
