<#
.SYNOPSIS
  Measures that Sluice's caps work, using curl.exe as the capped app.

.DESCRIPTION
  Needs the Windows Packet Filter driver installed and a built Sluice.exe. Close Sluice first.
  It sends and receives dummy data through speed.cloudflare.com; nothing downloaded is saved.
  Every run of the engine has a time limit, so the network is released even if the script is stopped.

  Steps: speed with Sluice not running; with a cap on curl.exe (and on another copy, which must
  not be capped); after switching the cap off; after closing; and after a simulated crash.
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$WorkFolder,
    [int]$DownCapKB = 2048,
    [int]$UpCapKB = 512
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $WorkFolder -Force | Out-Null
$curl = Join-Path $env:WINDIR 'System32\curl.exe'
$otherCurl = Join-Path $WorkFolder 'uncapped-curl.exe'
Copy-Item $curl $otherCurl -Force
$dummy = Join-Path $WorkFolder 'dummy.bin'
$noise = New-Object byte[] (5MB)
(New-Object Random).NextBytes($noise)
[IO.File]::WriteAllBytes($dummy, $noise)
$settingsFile = Join-Path $WorkFolder 'settings.json'
$results = New-Object Collections.Generic.List[object]

function Set-Rules([bool]$capsOn) {
    @{ CapsOn = $capsOn; Unit = 'KB/s'; Rules = @(@{ Path = $curl; DownLimit = $DownCapKB * 1024; UpLimit = $UpCapKB * 1024; Enabled = $true }) } |
        ConvertTo-Json -Depth 4 | Set-Content $settingsFile -Encoding utf8
}

function Measure-Speed([string]$step, [string]$program, [string]$who) {
    $down = & $program -s -o NUL --max-time 90 -w '%{speed_download} %{http_code}' 'https://speed.cloudflare.com/__down?bytes=20000000'
    $up = & $program -s -o NUL --max-time 90 -w '%{speed_upload} %{http_code}' -H 'Content-Type: application/octet-stream' --data-binary "@$dummy" 'https://speed.cloudflare.com/__up'
    $downParts = "$down" -split ' '
    $upParts = "$up" -split ' '
    $row = [pscustomobject]@{
        Step = $step; App = $who
        DownKBs = [math]::Round([double]$downParts[0] / 1024); DownStatus = $downParts[1]
        UpKBs = [math]::Round([double]$upParts[0] / 1024); UpStatus = $upParts[1]
    }
    $results.Add($row)
    Write-Host ("{0,-28} {1,-9} down {2,7} KB/s ({3})   up {4,7} KB/s ({5})" -f $row.Step, $row.App, $row.DownKBs, $row.DownStatus, $row.UpKBs, $row.UpStatus)
}

function Start-Sluice([string]$log, [int]$seconds, [int]$crashAfter = 0) {
    $arguments = @('--data', "`"$WorkFolder`"", '--headless', '--seconds', $seconds, '--log', "`"$log`"")
    if ($crashAfter -gt 0) { $arguments += @('--crash-after', $crashAfter) }
    Start-Process $Exe -ArgumentList $arguments -PassThru -WindowStyle Hidden
}

function Get-DriverState([string]$label) {
    $file = Join-Path $WorkFolder 'check.txt'
    (Start-Process $Exe -ArgumentList '--check', "`"$file`"" -PassThru -Wait -WindowStyle Hidden) | Out-Null
    Write-Host "driver state ($label):"
    Get-Content $file | ForEach-Object { Write-Host "    $_" }
}

Get-DriverState 'before'
Set-Rules $true
Measure-Speed '1 Sluice not running' $curl 'curl'

$engine = Start-Sluice (Join-Path $WorkFolder 'run1.log') 150
Start-Sleep -Seconds 4
Get-DriverState 'cap on'
Measure-Speed '2 cap on' $curl 'curl'
Measure-Speed '2 cap on' $otherCurl 'other'

Set-Rules $false
Start-Sleep -Seconds 4
Get-DriverState 'cap switched off'
Measure-Speed '3 cap switched off' $curl 'curl'

Set-Rules $true
Start-Sleep -Seconds 4
Measure-Speed '4 cap switched on again' $curl 'curl'
Measure-Speed '4 and a new connection' $curl 'curl'
$engine.Refresh()
if (-not $engine.HasExited) { $engine.WaitForExit() }
Get-DriverState 'closed'
Measure-Speed '5 Sluice closed' $curl 'curl'

$engine = Start-Sluice (Join-Path $WorkFolder 'run2.log') 70 45
Start-Sleep -Seconds 4
Measure-Speed '6 cap on, before crash' $curl 'curl'
$engine.WaitForExit()
Start-Sleep -Seconds 3
Get-DriverState 'after crash'
Measure-Speed '7 after crash' $curl 'curl'

$results | Export-Csv (Join-Path $WorkFolder 'results.csv') -NoTypeInformation
