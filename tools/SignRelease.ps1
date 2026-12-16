# Signing is local and never uploads a release. Never print or export the private key.
param([switch]$Initialize, [string]$Executable)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$keyPath = Join-Path $root 'src\UpdateKey.xml'
$cfg = [Security.Cryptography.CspParameters]::new(24)
$cfg.KeyContainerName = 'Yunchaeshin.ReportPhoto.ReleaseKey.v1'
$cfg.Flags = [Security.Cryptography.CspProviderFlags]::NoPrompt
if ($Initialize) {
    if (Test-Path -LiteralPath $keyPath) { throw 'An update key is already pinned.' }
    $cfg.Flags = $cfg.Flags -bor [Security.Cryptography.CspProviderFlags]::UseNonExportableKey
} else {
    $cfg.Flags = $cfg.Flags -bor [Security.Cryptography.CspProviderFlags]::UseExistingKey
}
$key = [Security.Cryptography.RSACryptoServiceProvider]::new(3072, $cfg)
try {
    $key.PersistKeyInCsp = $true
    $public = $key.ToXmlString($false)
    if ($Initialize) {
        [IO.File]::WriteAllText($keyPath, $public, [Text.Encoding]::ASCII)
        Write-Output "Public verification key created ($($key.KeySize) bits)."
        return
    }
    if ($public -cne [IO.File]::ReadAllText($keyPath).Trim()) { throw 'Signing key mismatch.' }
    $file = Get-Item -LiteralPath $Executable
    $version = $file.VersionInfo.ProductVersion
    if ($version -notmatch '^\d+\.\d+\.\d+$' -or $file.Length -gt 16777216) { throw 'Invalid release.' }
    $sha = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $payload = [Text.Encoding]::ASCII.GetBytes("Yunchaeshin/report-photo-resizer|ReportPhoto.exe|$version|$($file.Length)|$sha")
    $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $manifest = [ordered]@{version=$version; size=$file.Length; sha256=$sha; signature=[Convert]::ToBase64String($signature)}
    $folder = Join-Path $root "dist\v$version"
    if (Test-Path -LiteralPath $folder) { throw 'Release directory already exists.' }
    [void][IO.Directory]::CreateDirectory($folder)
    [IO.File]::Copy($file.FullName, (Join-Path $folder 'ReportPhoto.exe'), $false)
    [IO.File]::WriteAllText((Join-Path $folder 'update.json'), ($manifest | ConvertTo-Json), [Text.Encoding]::ASCII)
    Write-Output "Signed v$version for GitHub Releases"
} finally { $key.Dispose() }
