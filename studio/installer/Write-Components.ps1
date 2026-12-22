#requires -Version 7.4
param([Parameter(Mandatory)][string] $Payload, [Parameter(Mandatory)][string] $Output)

# WiX's Files wildcard makes each file a key path. Under LocalAppData, Windows
# Installer needs HKCU key paths and explicit cleanup for every directory (ICE38,
# ICE64). This is a major-upgrade package, with one component per directory.
$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $Payload).FullName
function StableId([string] $name) {
    $key = [Text.Encoding]::UTF8.GetBytes('PowerReviewerStudio/' + $name.ToLowerInvariant())
    $digest = [Security.Cryptography.SHA256]::HashData($key)
    return [guid]::new([byte[]]$digest[0..15])
}
function DirectoryId([string] $path) {
    if ($path -eq $root) { return 'INSTALLFOLDER' }
    return 'Folder' + (StableId ([IO.Path]::GetRelativePath($root, $path))).ToString('N')
}

$folders = @((Get-Item -LiteralPath $root)) + @(Get-ChildItem -LiteralPath $root -Directory -Recurse | Sort-Object FullName)
$xml = [Text.StringBuilder]::new()
[void]$xml.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs"><Fragment>')
foreach ($folder in $folders) {
    if ($folder.FullName -eq $root) { continue }
    $id = DirectoryId $folder.FullName
    $parent = DirectoryId $folder.Parent.FullName
    $name = [Security.SecurityElement]::Escape($folder.Name)
    [void]$xml.AppendLine("<DirectoryRef Id='$parent'><Directory Id='$id' Name='$name' /></DirectoryRef>")
}
[void]$xml.AppendLine('<ComponentGroup Id="StudioPayload">')
foreach ($folder in $folders) {
    $id = DirectoryId $folder.FullName
    $guid = (StableId ('component/' + $id)).ToString('D')
    [void]$xml.AppendLine("<Component Id='Part$id' Directory='$id' Guid='$guid'>")
    [void]$xml.AppendLine("<RegistryValue Root='HKCU' Key='Software\PowerReview\Studio\Components' Name='$id' Type='integer' Value='1' KeyPath='yes' />")
    [void]$xml.AppendLine("<RemoveFolder Id='Clean$id' On='uninstall' />")
    foreach ($file in (Get-ChildItem -LiteralPath $folder.FullName -File | Sort-Object Name)) {
        $relative = [IO.Path]::GetRelativePath($root,$file.FullName)
        $key = (StableId $relative).ToString('N')
        $source = [Security.SecurityElement]::Escape($relative)
        [void]$xml.AppendLine("<File Id='File$key' Source='`$(Payload)\$source' />")
    }
    [void]$xml.AppendLine('</Component>')
}
[void]$xml.AppendLine('</ComponentGroup></Fragment></Wix>')
Set-Content -LiteralPath $Output -Value $xml.ToString() -Encoding utf8NoBOM
