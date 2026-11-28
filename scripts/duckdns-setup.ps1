<#
.SYNOPSIS
    Points a free DuckDNS name at this PC and issues a Let's Encrypt
    certificate for the embedded web controller.

.DESCRIPTION
    The web controller needs HTTPS for motion input, which needs a certificate
    for a real name. This script wires up the no-cost path:

      1. sets <name>.duckdns.org to this PC's LAN address (the embedded server
         is only reachable inside the LAN),
      2. stores the DuckDNS token where the SYSTEM renewal task can read it,
      3. runs win-acme with DNS-01 validation through scripts\duckdns-acme.ps1
         and exports the certificate as a .pfx,
      4. prints the values to enter in GKME's "网页手柄 HTTPS" dialog.

    win-acme registers a scheduled task, so renewals happen by themselves;
    GKME reloads a changed .pfx on the next connection (within ~10 seconds).

.PARAMETER Name
    The DuckDNS subdomain label, without .duckdns.org (e.g. gkme-pad).

.PARAMETER Token
    The account token shown on duckdns.org.

.PARAMETER LanIp
    LAN address to publish. Defaults to the address of the default route.

.PARAMETER Email
    ACME account e-mail, required when a certificate is requested.

.PARAMETER WinAcme
    Path to wacs.exe (win-acme 2.2.x). Download it from https://www.win-acme.com/.

.PARAMETER PfxPath
    Destination .pfx, defaults to %ProgramData%\GKME\web.pfx.

.PARAMETER PfxPassword
    Password for the .pfx. Generated and printed when omitted.

.PARAMETER Port
    Port the controller listens on; only used in the printed summary.

.PARAMETER SkipCertificate
    Sets the DNS record and token only. Useful to verify the setup before
    downloading win-acme.

.PARAMETER SkipDnsCheck
    Skips the post-update lookup (resolvers can be slow or filtered).

.PARAMETER TokenFile
    Where the DuckDNS token is stored for the renewal task.

.PARAMETER ApiBase
    DuckDNS-compatible endpoint; override only for testing.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\duckdns-setup.ps1 -Name gkme-pad -Token 064a0540-... -SkipCertificate

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\duckdns-setup.ps1 -Name gkme-pad -Token 064a0540-... -Email me@example.com -WinAcme C:\tools\win-acme\wacs.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidatePattern('^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$')]
    [string]$Name,

    [Parameter(Mandatory, Position = 1)]
    [string]$Token,

    [string]$LanIp,
    [string]$Email,
    [string]$WinAcme,
    [string]$PfxPath = (Join-Path $env:ProgramData 'GKME\web.pfx'),
    [string]$PfxPassword,
    [string]$TokenFile = (Join-Path $env:ProgramData 'GKME\duckdns-token.txt'),
    [string]$ApiBase = 'https://www.duckdns.org',
    [int]$Port = 37285,
    [switch]$SkipCertificate,
    [switch]$SkipDnsCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-PrimaryLanIp {
    try {
        $route = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction Stop |
            Sort-Object RouteMetric, ifIndex | Select-Object -First 1
        foreach ($address in Get-NetIPAddress -InterfaceIndex $route.InterfaceIndex `
                -AddressFamily IPv4 -ErrorAction Stop) {
            if ($address.IPAddress -notlike '169.254.*') { return $address.IPAddress }
        }
    }
    catch { }

    # Fallback: the source address the OS would use for an external route.
    try {
        $socket = New-Object Net.Sockets.Socket(
            [Net.Sockets.AddressFamily]::InterNetwork,
            [Net.Sockets.SocketType]::Dgram,
            [Net.Sockets.ProtocolType]::Udp)
        try {
            $socket.Connect('1.1.1.1', 53)
            return $socket.LocalEndPoint.Address.ToString()
        }
        finally { $socket.Dispose() }
    }
    catch { }

    return ''
}

function New-RandomPassword {
    $chars = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    return -join (1..24 | ForEach-Object { $chars | Get-Random })
}

function Restrict-ToAdmins([string]$Path) {
    try {
        $acl = Get-Acl -LiteralPath $Path
        $acl.SetAccessRuleProtection($true, $false)
        $admins = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')
        $system = New-Object Security.Principal.SecurityIdentifier('S-1-5-18')
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
            $system, 'FullControl', 'Allow')))
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
            $admins, 'FullControl', 'Allow')))
        Set-Acl -LiteralPath $Path -AclObject $acl
    }
    catch {
        Write-Warning "Could not restrict access to $Path : $($_.Exception.Message)"
    }
}

$isElevated = (New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)

$name = $Name.Trim().ToLowerInvariant()
$domain = "$name.duckdns.org"

if ([string]::IsNullOrWhiteSpace($LanIp)) { $LanIp = Get-PrimaryLanIp }
if ([string]::IsNullOrWhiteSpace($LanIp)) {
    throw 'Could not determine this PC''s LAN address. Pass -LanIp 192.168.x.x.'
}

Write-Host "DuckDNS : $domain -> $LanIp"
$updateUri = $ApiBase.TrimEnd('/') + '/update?domains=' + [uri]::EscapeDataString($name) +
             '&token=' + [uri]::EscapeDataString($Token) +
             '&ip=' + [uri]::EscapeDataString($LanIp)
$content = (Invoke-WebRequest -UseBasicParsing -Uri $updateUri -TimeoutSec 20).Content
if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
$response = ([string]$content).Trim()
if ($response -ne 'OK') {
    throw "DuckDNS rejected the address update ('$response'). Check the token and the name."
}

$tokenDir = Split-Path -Parent $TokenFile
if ($tokenDir -and -not (Test-Path -LiteralPath $tokenDir)) {
    New-Item -ItemType Directory -Path $tokenDir -Force | Out-Null
}
[IO.File]::WriteAllText($TokenFile, $Token.Trim(), (New-Object Text.UTF8Encoding($false)))
if ($isElevated) { Restrict-ToAdmins $TokenFile }
Write-Host "Token   : $TokenFile"

if (-not $SkipDnsCheck) {
    $resolved = @()
    $ok = $false
    for ($attempt = 1; $attempt -le 6; $attempt++) {
        try {
            $resolved = @(Resolve-DnsName -Name $domain -Type A -Server 1.1.1.1 `
                    -DnsOnly -ErrorAction Stop |
                Where-Object { $_.Type -eq 'A' } |
                Select-Object -ExpandProperty IPAddress)
            if ($resolved -contains $LanIp) { $ok = $true; break }
        }
        catch {
            $resolved = @($_.Exception.Message)
        }
        if ($attempt -lt 6) { Start-Sleep -Seconds 5 }
    }

    if ($ok) {
        Write-Host "DNS     : $domain resolves to $LanIp"
    }
    else {
        $message = ("$domain does not resolve to $LanIp yet (saw: {0}). " -f ($resolved -join ', ')) +
            'DuckDNS may need a minute; if it persists, your resolver may filter private addresses: ' +
            'point the name at this PC with a router DNS override instead.'
        Write-Warning $message
    }
}

if ($SkipCertificate) {
    Write-Host ''
    Write-Host 'DNS and token are ready. Re-run without -SkipCertificate (and with -WinAcme / -Email) to issue the certificate.'
    return
}

if ([string]::IsNullOrWhiteSpace($WinAcme)) {
    throw 'Pass -WinAcme <path to wacs.exe> to issue the certificate.'
}
if (-not (Test-Path -LiteralPath $WinAcme)) {
    throw "wacs.exe not found: $WinAcme"
}
if ([string]::IsNullOrWhiteSpace($Email)) {
    throw 'Pass -Email for the ACME account.'
}

$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated PowerShell: win-acme registers a scheduled task and the .pfx goes to ProgramData.'
}
if ([string]::IsNullOrWhiteSpace($PfxPassword)) {
    $PfxPassword = New-RandomPassword
    Write-Host "PFX password (generated): $PfxPassword"
}

$pfxDir = Split-Path -Parent $PfxPath
$pfxName = [IO.Path]::GetFileNameWithoutExtension($PfxPath)
if ($pfxDir -and -not (Test-Path -LiteralPath $pfxDir)) {
    New-Item -ItemType Directory -Path $pfxDir -Force | Out-Null
}

$winAcmeArgs = @(
    '--source', 'manual',
    '--host', $domain,
    '--validationmode', 'dns-01',
    '--validation', 'script',
    '--dnsscript', (Join-Path $PSScriptRoot 'duckdns-acme.cmd'),
    '--store', 'pfxfile',
    '--pfxfilepath', $pfxDir,
    '--pfxfilename', $pfxName,
    '--pfxpassword', $PfxPassword,
    '--accepttos',
    '--emailaddress', $Email,
    '--friendlyname', "GKME Web ($domain)"
)

Write-Host ''
Write-Host "Running: $WinAcme $($winAcmeArgs -join ' ')"
& $WinAcme @winAcmeArgs
if ($LASTEXITCODE -ne 0) {
    throw "win-acme exited with code $LASTEXITCODE."
}

if (-not (Test-Path -LiteralPath $PfxPath)) {
    $produced = Get-ChildItem -LiteralPath $pfxDir -Filter '*.pfx' -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($produced) {
        Write-Warning "win-acme wrote $($produced.FullName); use that path in GKME."
        $PfxPath = $produced.FullName
    }
    else {
        throw "win-acme did not produce a .pfx in $pfxDir."
    }
}

# The .pfx holds the private key; keep it readable by admins and SYSTEM only.
if ($isElevated) { Restrict-ToAdmins $PfxPath }

Write-Host ''
Write-Host 'Certificate ready. In GKME: 连接 -> 网页手柄 HTTPS…'
Write-Host "  Domain   : $domain"
Write-Host "  PFX      : $PfxPath"
Write-Host "  Password : $PfxPassword"
Write-Host "  Port     : $Port"
Write-Host "  URL      : https://${domain}:$Port/"
Write-Host ''
Write-Host 'win-acme registered a renewal task; GKME picks up the renewed file automatically.'
