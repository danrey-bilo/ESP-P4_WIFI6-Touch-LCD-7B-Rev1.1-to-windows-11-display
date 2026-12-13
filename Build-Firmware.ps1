param([string]$IdfPath = $env:IDF_PATH)
$ErrorActionPreference = 'Stop'
$sdk = Join-Path $env:LOCALAPPDATA 'P4DisplaySDK'
$env:PYTHONUTF8 = '1'
if (!$IdfPath) {
    $IdfPath = Join-Path $sdk 'idf'
    $env:IDF_TOOLS_PATH = Join-Path $sdk 'tools'
}
if (!(Test-Path -LiteralPath (Join-Path $IdfPath 'export.ps1'))) {
    throw 'Install ESP-IDF 5.5.5 and pass -IdfPath or set IDF_PATH.'
}
$env:IDF_PATH = (Resolve-Path -LiteralPath $IdfPath).Path
# ESP-IDF needs a source directory without spaces. Never reuse stale sdkconfig or CMake caches.
$stage = Join-Path $env:TEMP ('p4-7b-' + [guid]::NewGuid().ToString('N'))
if ($stage -match '\s') { throw 'Set TEMP to a directory without spaces before building.' }
$src = Join-Path $PSScriptRoot 'firmware'
$out = Join-Path $PSScriptRoot 'dist\release\firmware'
New-Item -ItemType Directory -Force $stage, $out | Out-Null
Copy-Item "$src\main" -Destination $stage -Recurse -Force
Copy-Item "$src\CMakeLists.txt","$src\sdkconfig.defaults","$src\partitions.csv" $stage -Force
if (Test-Path "$src\dependencies.lock") { Copy-Item "$src\dependencies.lock" $stage -Force }
Push-Location $stage
try {
    . "$env:IDF_PATH\export.ps1"
    python "$env:IDF_PATH\tools\idf.py" build
    if ($LASTEXITCODE -ne 0) { throw 'ESP-IDF build failed' }
    if (!(Select-String -Path sdkconfig -Quiet -Pattern '^CONFIG_ESP32P4_SELECTS_REV_LESS_V3=y$')) {
        throw 'Wrong P4 revision'
    }
    Copy-Item build\bootloader\bootloader.bin $out -Force
    Copy-Item build\partition_table\partition-table.bin,build\p4screen.bin $out -Force
} finally {
    Pop-Location
    Write-Output "Build tree: $stage"
}
