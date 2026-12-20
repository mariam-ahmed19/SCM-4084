<#
.SYNOPSIS
  Generates a DUMMY HS256 JWT for testing Service A locally (Task 5).

.DESCRIPTION
  The signing key is read from the environment variable Jwt__Key - the same variable Service A reads.
  It is never stored in the repository. Set it in your terminal first:

      $env:Jwt__Key = "put-a-long-random-string-of-32+-characters-here"

.EXAMPLE
  .\tools\New-Token.ps1 -Role admin
  .\tools\New-Token.ps1 -Role user -Subject mariam
  .\tools\New-Token.ps1 -Role admin -Expired          # expired token  (must be rejected)
  .\tools\New-Token.ps1 -Role admin -Audience wrong   # wrong audience (must be rejected)
  .\tools\New-Token.ps1 -Role admin -Issuer wrong     # wrong issuer   (must be rejected)
#>
param(
    [ValidateSet("admin", "user")] [string]$Role = "user",
    [string]$Subject = "dummy-user",
    [string]$Issuer = "scm-4084-issuer",
    [string]$Audience = "scm-4084-enrolment-api",
    [int]$Minutes = 60,
    [switch]$Expired,
    [string]$Key = $env:Jwt__Key
)

if ([string]::IsNullOrWhiteSpace($Key)) {
    Write-Error 'Jwt__Key is not set. Run:  $env:Jwt__Key = "<at least 32 characters>"'
    exit 1
}

function ConvertTo-Base64Url([byte[]]$Bytes) {
    [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$now = [DateTimeOffset]::UtcNow
if ($Expired) {
    $iat = $now.AddHours(-2).ToUnixTimeSeconds()
    $exp = $now.AddHours(-1).ToUnixTimeSeconds()
} else {
    $iat = $now.ToUnixTimeSeconds()
    $exp = $now.AddMinutes($Minutes).ToUnixTimeSeconds()
}

$header  = '{"alg":"HS256","typ":"JWT"}'
$payload = [ordered]@{
    sub  = $Subject
    role = $Role
    iss  = $Issuer
    aud  = $Audience
    iat  = $iat
    exp  = $exp
} | ConvertTo-Json -Compress

$h = ConvertTo-Base64Url ([Text.Encoding]::UTF8.GetBytes($header))
$p = ConvertTo-Base64Url ([Text.Encoding]::UTF8.GetBytes($payload))

$hmac = [System.Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($Key))
$s = ConvertTo-Base64Url ($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes("$h.$p")))

"$h.$p.$s"
