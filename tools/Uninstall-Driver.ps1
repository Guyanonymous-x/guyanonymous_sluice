<#
.SYNOPSIS
  Removes the Windows Packet Filter driver again. Run as administrator. Close Sluice first.

.DESCRIPTION
  Takes the filter off the network adapters and deletes its driver package. The network drops for a
  few seconds. Do not use this if another program on this PC also uses Windows Packet Filter.
  If you installed with the official installer instead, remove it in Settings > Apps.
#>
#Requires -RunAsAdministrator
param([string]$Log)

$ErrorActionPreference = 'Stop'
if ($Log) { Start-Transcript -Path $Log -Force | Out-Null }
try {
    & netcfg.exe -v -u nt_ndisrd
    if ($LASTEXITCODE -ne 0) { throw "netcfg failed with exit code $LASTEXITCODE." }
    $packages = Get-WindowsDriver -Online | Where-Object { $_.OriginalFileName -like '*\ndisrd_lwf.inf' }
    foreach ($package in $packages) {
        & pnputil.exe /delete-driver $package.Driver
    }
    Write-Output 'RESULT: driver removed'
} catch {
    Write-Output "RESULT: failed - $($_.Exception.Message)"
    exit 1
} finally {
    if ($Log) { Stop-Transcript | Out-Null }
}
