param(
    [string]$PublishDir = "$PSScriptRoot\..\publish\server",
    [string]$ServiceName = "Expertex"
)

$ErrorActionPreference = "Stop"
$exe = Join-Path $PublishDir "AllInOne.Web.exe"

if (-not (Test-Path $exe)) {
    throw "Publish the server first. Expected: $exe"
}

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $ServiceName -Force
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName "Expertex Server" -StartupType Automatic
Start-Service -Name $ServiceName

New-NetFirewallRule -DisplayName "Expertex HTTP 5080" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -ErrorAction SilentlyContinue | Out-Null

Write-Host "Expertex is running. Open http://THIS-PC-IP:5080 from the desktop app."
