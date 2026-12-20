param(
    [string]$Role = "User",
    [string]$Subject = "demo-user",
    [int]$TtlSeconds = 3600,
    [string]$Issuer = $(if ($env:JWT_ISSUER) { $env:JWT_ISSUER } else { "scm-4108-auth" }),
    [string]$Audience = $(if ($env:JWT_AUDIENCE) { $env:JWT_AUDIENCE } else { "scm-4108-api" }),
    [string]$Secret = $env:JWT_SECRET_KEY
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($Secret)) {
    throw "JWT_SECRET_KEY environment variable or -Secret parameter is required."
}

$secretBytes = [System.Text.Encoding]::UTF8.GetBytes($Secret)
if ($secretBytes.Length -lt 32) {
    throw "Secret must be at least 32 bytes for HS256 (got $($secretBytes.Length))."
}

function ConvertTo-Base64Url([byte[]]$Bytes) {
    return [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$nbf = if ($TtlSeconds -ge 0) { $now } else { $now + $TtlSeconds - 60 }

$header = [ordered]@{
    alg = "HS256"
    typ = "JWT"
} | ConvertTo-Json -Compress

$payload = [ordered]@{
    sub = $Subject
    jti = [guid]::NewGuid().ToString()
    iss = $Issuer
    aud = $Audience
    role = $Role
    "http://schemas.microsoft.com/ws/2008/06/identity/claims/role" = $Role
    iat = $now
    nbf = $nbf
    exp = $now + $TtlSeconds
} | ConvertTo-Json -Compress

$headerB64 = ConvertTo-Base64Url([System.Text.Encoding]::UTF8.GetBytes($header))
$payloadB64 = ConvertTo-Base64Url([System.Text.Encoding]::UTF8.GetBytes($payload))
$signingInput = "$headerB64.$payloadB64"

$hmac = [System.Security.Cryptography.HMACSHA256]::new($secretBytes)
try {
    $sigBytes = $hmac.ComputeHash([System.Text.Encoding]::ASCII.GetBytes($signingInput))
} finally {
    $hmac.Dispose()
}

Write-Output "$signingInput.$(ConvertTo-Base64Url($sigBytes))"
