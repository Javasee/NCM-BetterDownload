$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$deps = Join-Path $projectRoot 'build/deps'
[IO.Directory]::CreateDirectory($deps) | Out-Null
$package = Join-Path $deps 'sqlite-tools-win-x64-3540100.zip'
if (-not (Test-Path -LiteralPath $package)) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $downloaded = $false
    foreach ($base in @('https://www.sqlite.org/2026', 'https://www.sqlite.org/2025')) {
        try { Invoke-WebRequest -UseBasicParsing -Uri "$base/sqlite-tools-win-x64-3540100.zip" -OutFile $package; $downloaded = $true; break } catch { }
    }
    if (-not $downloaded) { throw 'sqlite3.exe download failed.' }
}
# sqlite-tools-win-x64-3540100.zip (SQLite 3.54.1, public domain) — the ledger's SQL runner.
$expected = 'FB20997ADE5583A5FBF1E36DB7BC3C82C9416B3F314F16961E1572AA4E49487D'
if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $expected) { throw 'SQLite package hash mismatch.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('sqlite3.exe'), (Join-Path $projectRoot 'plugin/sqlite3.exe'), $true)
} finally { $zip.Dispose() }
