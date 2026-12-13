param([switch]$TestPanel)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $driver = Join-Path $PSScriptRoot 'windows\driver\VirtualDisplayDriver-x64.zip'
    $expected = '9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066'
    if ((Get-FileHash -LiteralPath $driver).Hash -ne $expected) { throw 'Unexpected VDD archive' }
    $stage = Join-Path $PSScriptRoot 'tmp\signatures'
    New-Item -ItemType Directory -Force $stage | Out-Null
    Expand-Archive -LiteralPath $driver -DestinationPath $stage -Force
    foreach ($name in @('MttVDD.cat','MttVDD.dll')) {
        $signature = Get-AuthenticodeSignature -LiteralPath (Join-Path $stage $name)
        if ($signature.Status -ne 'Valid' -or
            $signature.SignerCertificate.Thumbprint -ne '3CF8CF26D8BA266C3A483AB7D26D4A818E317D76') {
            throw "Driver signature check failed for $name"
        }
        Write-Output "$name - valid SignPath Foundation signature"
    }
    dotnet restore windows\P4Display.csproj --locked-mode
    if ($LASTEXITCODE) {throw 'Restore failed'}
    dotnet publish windows\P4Display.csproj -c Release -warnaserror --no-restore -o tmp\publish
    if ($LASTEXITCODE) {throw 'Publish failed'}
    New-Item -ItemType Directory -Force dist | Out-Null
    $setup = Join-Path $PSScriptRoot 'dist\P4Display-Setup.exe'
    Copy-Item tmp\publish\P4Display.exe $setup -Force
    $flag = if ($TestPanel) {'--panel-test'} else {'--verify'}
    $check = Start-Process -FilePath $setup -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -ArgumentList $flag,'tmp\check-pc.log' -PassThru -Wait
    Get-Content tmp\check-pc.log -Tail 8
    if ($check.ExitCode -ne 0) {throw 'Diagnostic test failed'}
    $hash = (Get-FileHash $setup).Hash
    Set-Content dist\P4Display-Setup.sha256 "$hash  P4Display-Setup.exe" -Encoding ASCII
    Write-Output $setup
} finally {
    Pop-Location
}
