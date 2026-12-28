<#
.SYNOPSIS
  Installs only the Windows Packet Filter driver that Sluice needs. Run as administrator.

.DESCRIPTION
  Takes the official installer you downloaded yourself (Windows.Packet.Filter.3.6.2.1.x64.msi from
  https://github.com/wiresock/ndisapi/releases/tag/v3.6.2), checks it, and adds the driver with
  Windows' own netcfg tool.

  It does not run the installer, so the installer's extra step of adding the author's certificate
  to Windows' Trusted Publishers list does not happen. The driver is signed by Microsoft and does
  not need it.

  The network drops for a few seconds while the driver is added.
#>
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][string]$Msi,
    [string]$Log
)

$ErrorActionPreference = 'Stop'
if ($Log) { Start-Transcript -Path $Log -Force | Out-Null }
$unpack = Join-Path $env:TEMP ('sluice-driver-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    $expected = '9c388c0b7f189f7fa98720bae2caecf7d64f30910838b80b438ecf8956b8502c'
    $actual = (Get-FileHash $Msi -Algorithm SHA256).Hash.ToLower()
    if ($actual -ne $expected) { throw "This is not the expected installer file (SHA-256 $actual)." }

    $extract = Start-Process msiexec.exe -ArgumentList '/a', "`"$((Resolve-Path $Msi).Path)`"", '/qn', "TARGETDIR=`"$unpack`"" -Wait -PassThru
    if ($extract.ExitCode -ne 0) { throw "Could not unpack the installer (msiexec exit $($extract.ExitCode))." }

    $driver = Join-Path $unpack 'PFiles64\Windows Packet Filter\drivers\win10'
    $signature = Get-AuthenticodeSignature (Join-Path $driver 'ndisrd.cat')
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Windows Hardware Compatibility Publisher') {
        throw 'The driver catalog is not signed by Microsoft. Nothing was installed.'
    }

    & netcfg.exe -v -l (Join-Path $driver 'ndisrd_lwf.inf') -c s -i nt_ndisrd
    if ($LASTEXITCODE -ne 0) { throw "netcfg failed with exit code $LASTEXITCODE." }
    Write-Output 'RESULT: driver installed'
} catch {
    Write-Output "RESULT: failed - $($_.Exception.Message)"
    exit 1
} finally {
    if (Test-Path $unpack) { Remove-Item $unpack -Recurse -Force }
    if ($Log) { Stop-Transcript | Out-Null }
}
