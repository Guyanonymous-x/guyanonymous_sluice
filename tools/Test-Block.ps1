<#
.SYNOPSIS
  Measures that Sluice's Block works, using curl.exe (TCP) and nslookup.exe (UDP) as blocked apps.

.DESCRIPTION
  Needs the Windows Packet Filter driver installed and a built Sluice.exe. Exit Sluice first.
  It fetches a few bytes from speed.cloudflare.com and asks 1.1.1.1 for one address.
  The engine run has a time limit, so the network is released even if the script is stopped.
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$WorkFolder
)

$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Path $WorkFolder -Force | Out-Null
$curl = Join-Path $env:WINDIR 'System32\curl.exe'
$lookup = Join-Path $env:WINDIR 'System32\nslookup.exe'
$otherCurl = Join-Path $WorkFolder 'unblocked-curl.exe'
Copy-Item $curl $otherCurl -Force
$settingsFile = Join-Path $WorkFolder 'settings.json'

function Set-Rules([bool]$blocked, [bool]$on = $true) {
    @{ CapsOn = $on; Unit = 'KB/s'; Rules = @(
        @{ Path = $curl; DownLimit = 0; UpLimit = 0; Enabled = $true; Blocked = $blocked },
        @{ Path = $lookup; DownLimit = 0; UpLimit = 0; Enabled = $true; Blocked = $blocked }) } |
        ConvertTo-Json -Depth 4 | Set-Content $settingsFile -Encoding utf8
}

function Get-Page([string]$program) {
    $code = & $program -s -o NUL --connect-timeout 5 --max-time 8 -w '%{http_code}' 'https://speed.cloudflare.com/__down?bytes=1000'
    if ($code -eq '200') { 'reached' } else { 'no connection' }
}

function Get-Lookup {
    $answer = & $lookup -timeout=2 -retry=1 example.com 1.1.1.1 2>&1 | Out-String
    if ($answer -match '(?m)^Name:') { 'answered' } else { 'no answer' }
}

function Show-State([string]$step) {
    Write-Host ("{0,-26} curl {1,-14} other curl {2,-14} nslookup {3}" -f $step, (Get-Page $curl), (Get-Page $otherCurl), (Get-Lookup))
}

Set-Rules $false
Show-State '1 Sluice not running'

$log = Join-Path $WorkFolder 'run.log'
$engine = Start-Process $Exe -ArgumentList '--data', "`"$WorkFolder`"", '--headless', '--seconds', 100, '--log', "`"$log`"" -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3
Show-State '2 running, not blocked'

# Block while a long download is under way.
$sizeFile = Join-Path $WorkFolder 'long.txt'
$long = Start-Process $curl -ArgumentList '-s', '-o', 'NUL', '--max-time', '14', '-w', '%{size_download}', 'https://speed.cloudflare.com/__down?bytes=90000000', '--limit-rate', '2M' -RedirectStandardOutput $sizeFile -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 4
Set-Rules $true
$long.WaitForExit()
$got = [double](Get-Content $sizeFile)
Write-Host ("3 blocked mid-download       received {0:N1} MB of 86, then nothing more in the remaining time" -f ($got / 1MB))

Show-State '4 blocked'
$ping = if ((& ping.exe -n 1 -w 2000 1.1.1.1 | Out-String) -match 'TTL=') { 'replied' } else { 'no reply' }
Write-Host "  ping (not a connection Windows ties to an app): $ping"

Set-Rules $true $false
Start-Sleep -Seconds 3
Show-State '5 all rules switched off'

Set-Rules $false
Start-Sleep -Seconds 3
Show-State '6 unblocked'

Set-Rules $true
Start-Sleep -Seconds 3
Show-State '7 blocked again'

$engine.WaitForExit()
Show-State '8 Sluice closed'
$check = Join-Path $WorkFolder 'check.txt'
(Start-Process $Exe -ArgumentList '--check', "`"$check`"" -PassThru -Wait -WindowStyle Hidden) | Out-Null
Write-Host (Get-Content $check | Select-Object -Last 1)
