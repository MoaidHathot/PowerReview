#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string[]] $Packages, [string] $Payload)

$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'artifacts'
if (!$Payload) {
    $version = ([xml](Get-Content -Raw "$PSScriptRoot/src/Directory.Build.props")).Project.PropertyGroup.Version
    $Payload = Join-Path $out "win-x64-$version"
}

function Assert-UserInstaller([string] $Path) {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.OpenDatabase($Path, 0)
    $view = $db.OpenView('SELECT `Directory_`, `Attributes`, `KeyPath` FROM `Component`')
    $view.Execute()
    $expected = @{}
    while ($row = $view.Fetch()) {
        $directory = $row.StringData(1)
        if (!($row.IntegerData(2) -band 4) -or !$row.StringData(3)) { throw "Missing registry key path in $directory" }
        if ($directory -ne 'ProgramMenuFolder') { $expected[$directory] = $true }
    }
    $view.Close()
    $view = $db.OpenView('SELECT `DirProperty`,`InstallMode` FROM `RemoveFile`')
    $view.Execute()
    while ($row = $view.Fetch()) {
        if ($row.IntegerData(2) -band 2) { $expected.Remove($row.StringData(1)) }
    }
    $view.Close()
    if ($expected.Count) { throw "Missing uninstall metadata: $($expected.Keys -join ', ')" }
    $view = $db.OpenView('SELECT `Directory_`, `Target` FROM `Shortcut`')
    $view.Execute()
    $shortcut = $view.Fetch()
    if ($shortcut.StringData(1) -ne 'ProgramMenuFolder' -or $shortcut.StringData(2) -ne '[INSTALLFOLDER]PowerReviewer.Studio.exe') {
        throw 'The Studio Start menu shortcut is missing.'
    }
    $view.Close()
}

foreach ($package in $Packages) {
    $file = Get-Item -LiteralPath $package
    $kind = $file.Extension.TrimStart('.')
    $temp = [IO.Directory]::CreateTempSubdirectory('StudioDistribution-').FullName
    try {
        $app = Join-Path $temp 'app'
        if ($kind -eq 'zip') {
            [IO.Compression.ZipFile]::ExtractToDirectory($file.FullName, $app)
        } elseif ($kind -eq 'msi') {
            Assert-UserInstaller $file.FullName
            # Administrative extraction only: no registration or change to a user's installation.
            $msiexec = Start-Process msiexec.exe -PassThru -ArgumentList @('/a', ('"'+$file.FullName+'"'),
                '/qn', '/norestart', ('TARGETDIR="'+$app+'"'), '/L*v', ('"'+$out+'\extract.log"'))
            if (!$msiexec.WaitForExit(90000) -or $msiexec.ExitCode) { throw "MSI extraction failed. See $out/extract.log" }
            $app = (Get-ChildItem -Path $app -Recurse -Filter 'PowerReviewer.Studio.exe' -File | Select-Object -First 1).DirectoryName
        } else { throw "Unknown package: $file" }
        $count = 0
        foreach ($source in (Get-ChildItem -LiteralPath $payload -File -Recurse)) {
            $relative = [IO.Path]::GetRelativePath($payload, $source.FullName)
            $target = Join-Path $app $relative
            if ((Get-FileHash -LiteralPath $source.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                throw "Unexpected $relative in $kind"
            }
            $count++
        }
        $capture = Join-Path $out "desktop-$kind.png"
        if (Test-Path $capture) { Remove-Item -LiteralPath $capture }
        $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $app 'PowerReviewer.Studio.exe'))
        $start.WorkingDirectory = $app
        $start.UseShellExecute = $false
        $start.ArgumentList.Add('--capture')
        $start.ArgumentList.Add($capture)
        $start.Environment['XDG_CONFIG_HOME'] = $temp
        $start.Environment['XDG_DATA_HOME'] = $temp
        $start.Environment['POWERREVIEW_STUDIO_CONFIG'] = Join-Path $temp 'studio.json'
        $start.Environment['POWERREVIEW_WORKSPACE'] = 'default'
        $process = [Diagnostics.Process]::Start($start)
        if (!$process.WaitForExit(45000)) { $process.Kill($true); throw "${kind}: Studio did not signal readiness." }
        if ($process.ExitCode -ne 0 -or !(Test-Path $capture) -or (Get-Item $capture).Length -lt 10000) {
            throw "Studio did not start from $kind. Check $capture.error."
        }
        $start.FileName = Join-Path $app 'PowerReviewer.exe'
        $start.ArgumentList.Clear()
        $start.ArgumentList.Add('list')
        $start.RedirectStandardOutput = $true
        $start.CreateNoWindow = $true
        $cli = [Diagnostics.Process]::Start($start)
        if (!$cli.WaitForExit(15000)) { $cli.Kill($true); throw "${kind}: PowerReviewer CLI didn't respond." }
        if ($cli.ExitCode -ne 0 -or $cli.StandardOutput.ReadToEnd().Trim() -ne '[]') {
            throw "PowerReviewer CLI could not list reviews in the disposable workspace from $kind."
        }
        Write-Host "Verified $count files, captured Studio and ran PowerReviewer CLI from $kind."
    } finally {
        Remove-Item -LiteralPath $temp -Force -Recurse
    }
}
