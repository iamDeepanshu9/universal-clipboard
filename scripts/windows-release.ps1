param(
    [Parameter(Mandatory)] [string] $CertificateThumbprint,
    [Parameter(Mandatory)] [string] $TimestampUrl,
    [string] $SignTool = 'signtool.exe',
    [string] $InnoCompiler = 'ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location (Join-Path $PSScriptRoot '..')
try {
    dotnet run --project apps/windows/ProtocolChecks -c Release
    $publish = Join-Path (Get-Location) 'artifacts/windows'
    if (Test-Path $publish) {
        Remove-Item $publish -Recurse -Force
    }
    dotnet publish apps/windows/UniversalClipboard -c Release -r win-x64 --self-contained true -o $publish
    $app = Join-Path $publish 'UniversalClipboard.exe'
    & $SignTool sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $app
    & $SignTool verify /pa $app
    & $InnoCompiler scripts/windows-installer.iss
    $installer = Join-Path (Get-Location) 'artifacts/UniversalClipboard-Windows-x64.exe'
    & $SignTool sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $installer
    & $SignTool verify /pa $installer
}
finally {
    Pop-Location
}
