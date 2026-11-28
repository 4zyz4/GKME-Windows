<#
.SYNOPSIS
    DuckDNS TXT hook for win-acme's DNS-01 "Script" validation.

.DESCRIPTION
    win-acme calls this script as:

        create <identifier> <recordName> <txtValue>
        delete <identifier> <recordName> <txtValue>

    DuckDNS keeps a single TXT record per name and serves it for every
    sub-subdomain (that is what their spec promises, and why _acme-challenge
    works). The script therefore updates the TXT of the registered name rather
    than trying to create a record at _acme-challenge.<name>.

    The DuckDNS account token is read from, in order:
      1. the DUCKDNS_TOKEN environment variable,
      2. %ProgramData%\GKME\duckdns-token.txt,
      3. %LOCALAPPDATA%\GKME\duckdns-token.txt.

    The scheduled renewal task runs as SYSTEM, whose LOCALAPPDATA is not the
    user's profile, so the ProgramData file is the one that matters for
    renewals. scripts\duckdns-setup.ps1 writes it.

.PARAMETER ApiBase
    DuckDNS-compatible endpoint; override only for testing.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\duckdns-acme.ps1 create gkme-pad.duckdns.org _acme-challenge.gkme-pad.duckdns.org abc123
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('create', 'delete')]
    [string]$Mode,

    [Parameter(Mandatory, Position = 1)]
    [string]$Identifier,

    [Parameter(Mandatory, Position = 2)]
    [string]$RecordName,

    [Parameter(Mandatory, Position = 3)]
    [string]$TxtValue,

    [string]$ApiBase = 'https://www.duckdns.org'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$hostName = $Identifier.Trim().TrimEnd('.').ToLowerInvariant()
if (-not $hostName.EndsWith('.duckdns.org')) {
    throw "duckdns-acme.ps1 manages *.duckdns.org names only (got '$Identifier')."
}

$alias = $hostName.Substring(0, $hostName.Length - '.duckdns.org'.Length)
if ($alias.Contains('.')) {
    throw "Expected a single-label DuckDNS name (got '$alias')."
}

$token = $env:DUCKDNS_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) {
    $candidates = @(
        (Join-Path $env:ProgramData 'GKME\duckdns-token.txt'),
        (Join-Path $env:LOCALAPPDATA 'GKME\duckdns-token.txt')
    )
    foreach ($path in $candidates) {
        if (Test-Path -LiteralPath $path) {
            $token = (Get-Content -LiteralPath $path -Raw).Trim()
            if ($token) { break }
        }
    }
}

if ([string]::IsNullOrWhiteSpace($token)) {
    throw 'DuckDNS token not found. Run scripts\duckdns-setup.ps1 first, or set DUCKDNS_TOKEN.'
}

$query = 'domains=' + [uri]::EscapeDataString($alias) +
         '&token=' + [uri]::EscapeDataString($token)
if ($Mode -eq 'create') {
    $query += '&txt=' + [uri]::EscapeDataString($TxtValue)
}
else {
    $query += '&clear=true'
}

$uri = $ApiBase.TrimEnd('/') + '/update?' + $query
$lastError = 'unknown error'
$response = ''

for ($attempt = 1; $attempt -le 3; $attempt++) {
    try {
        $content = (Invoke-WebRequest -UseBasicParsing -Uri $uri -TimeoutSec 20).Content
        if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
        $response = ([string]$content).Trim()
        if ($response -eq 'OK') { exit 0 }
        $lastError = "DuckDNS returned '$response'"
    }
    catch {
        $lastError = $_.Exception.Message
    }

    if ($attempt -lt 3) { Start-Sleep -Seconds 3 }
}

Write-Error ("DuckDNS {0} failed for {1}: {2}" -f $Mode, $hostName, $lastError)
exit 1
