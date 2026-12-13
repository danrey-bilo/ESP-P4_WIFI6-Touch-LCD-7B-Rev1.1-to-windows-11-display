#Requires -Version 7.2
param(
    [string]$IdfPath = $env:IDF_PATH,
    [string]$Python = 'python'
)

$ErrorActionPreference = 'Stop'

function Write-Checksums([string]$Directory, [string[]]$Names) {
    $lines = foreach ($name in $Names) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash
        '{0}  {1}' -f $hash.ToLowerInvariant(), $name
    }
    Set-Content -LiteralPath (Join-Path $Directory 'SHA256SUMS.txt') -Value $lines -Encoding ascii
}

Push-Location $PSScriptRoot
try {
    $project = [xml](Get-Content windows\P4Display.csproj -Raw)
    $version = $project.Project.PropertyGroup.Version
    if (!(Select-String -LiteralPath firmware\CMakeLists.txt -SimpleMatch -Quiet -Pattern ('set(PROJECT_VER "{0}")' -f $version))) {
        throw 'Firmware and Windows project versions differ'
    }

    & $Python -m unittest discover -s tests
    if ($LASTEXITCODE) { throw 'Offline flash tests failed' }
    & "$PSScriptRoot\Build-Windows.ps1"
    & "$PSScriptRoot\Build-Firmware.ps1" -IdfPath $IdfPath

    $out = Join-Path $PSScriptRoot 'dist\release'
    $stage = Join-Path $PSScriptRoot ('tmp\package-' + [guid]::NewGuid().ToString('N'))
    $setup = 'P4Display-Setup.exe'
    $zip = "P4Display-Firmware-7B-v$version.zip"
    $images = 'bootloader.bin', 'partition-table.bin', 'p4screen.bin'
    # Only explicitly named inputs may enter the public archive.
    New-Item -ItemType Directory -Path "$stage\licenses" -Force | Out-Null
    foreach ($name in $images) {
        Copy-Item -LiteralPath "$out\firmware\$name" -Destination $stage
    }
    Copy-Item -LiteralPath 'firmware\flash.py','docs\FLASH.md','LICENSE','THIRD_PARTY.md' -Destination $stage
    Copy-Item -LiteralPath 'licenses\Apache-2.0.txt','licenses\FreeRTOS.txt','licenses\Newlib.txt' -Destination "$stage\licenses"
    Write-Checksums $stage $images
    & $Python "$stage\flash.py" check
    if ($LASTEXITCODE) { throw 'Firmware image validation failed' }
    Compress-Archive -Path "$stage\*" -DestinationPath "$out\$zip" -Force
    Copy-Item -LiteralPath "dist\$setup" -Destination $out -Force
    Write-Checksums $out @($setup, $zip)
    Get-Content "$out\SHA256SUMS.txt"
    Write-Output "Release $version packaged in $out"
} finally {
    Pop-Location
}
