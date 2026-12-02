#Requires -Version 5.1
<#
.SYNOPSIS
  Sends a Calendly-shaped webhook with a valid, invalid, or stale HMAC signature.

.DESCRIPTION
  Reads CALENDLY_SIGNING_KEY from the environment. The key is never printed.
  The script signs the exact file bytes: HMAC-SHA256("{unix}.{raw body}").

.EXAMPLE
  $env:CALENDLY_SIGNING_KEY = 'local-dev-key'
  .\Invoke-CalendlyWebhook.ps1 -Mode Valid -Url http://localhost:7071/api/webhooks/calendly
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Valid', 'Invalid', 'Stale')]
    [string] $Mode,

    [Parameter(Mandatory = $true)]
    [string] $Url,

    [string] $PayloadPath = (Join-Path $PSScriptRoot 'calendly-invitee.created.json')
)

$ErrorActionPreference = 'Stop'

$signingKey = $env:CALENDLY_SIGNING_KEY
if ([string]::IsNullOrWhiteSpace($signingKey)) {
    Write-Error 'Set CALENDLY_SIGNING_KEY in the environment. The value is not stored in this repo.'
    exit 1
}

$bodyBytes = [System.IO.File]::ReadAllBytes($PayloadPath)
$now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$timestamp = if ($Mode -eq 'Stale') { $now - 600 } else { $now }

function Get-HexHmac([string] $key, [string] $timestampText, [byte[]] $body) {
    $prefix = [System.Text.Encoding]::UTF8.GetBytes("$timestampText.")
    $signed = New-Object byte[] ($prefix.Length + $body.Length)
    [System.Buffer]::BlockCopy($prefix, 0, $signed, 0, $prefix.Length)
    [System.Buffer]::BlockCopy($body, 0, $signed, $prefix.Length, $body.Length)
    $hmac = [System.Security.Cryptography.HMACSHA256]::new([System.Text.Encoding]::UTF8.GetBytes($key))
    try {
        $hash = $hmac.ComputeHash($signed)
    }
    finally {
        $hmac.Dispose()
    }
    return ([System.BitConverter]::ToString($hash)).Replace('-', '').ToLowerInvariant()
}

$signature = if ($Mode -eq 'Invalid') {
    '0000000000000000000000000000000000000000000000000000000000000000'
}
else {
    Get-HexHmac $signingKey "$timestamp" $bodyBytes
}

$headerValue = "t=$timestamp,v1=$signature"
Write-Output "Mode: $Mode"
Write-Output "POST $Url"
Write-Output "Calendly-Webhook-Signature: $headerValue"
Write-Output "curl.exe -X POST `"$Url`" -H `"Content-Type: application/json`" -H `"Calendly-Webhook-Signature: $headerValue`" --data-binary `"@$PayloadPath`""

$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(30)
try {
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $Url)
    $content = [System.Net.Http.ByteArrayContent]::new($bodyBytes)
    $content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('application/json')
    $request.Content = $content
    [void]$request.Headers.TryAddWithoutValidation('Calendly-Webhook-Signature', $headerValue)
    $response = $client.SendAsync($request).GetAwaiter().GetResult()
    $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    Write-Output "HTTP $([int]$response.StatusCode)"
    Write-Output $text
    if ($Mode -eq 'Valid' -and [int]$response.StatusCode -ne 200) { exit 2 }
    if ($Mode -eq 'Invalid' -and [int]$response.StatusCode -ne 401) { exit 2 }
    if ($Mode -eq 'Stale' -and [int]$response.StatusCode -ne 403) { exit 2 }
}
finally {
    $client.Dispose()
}
