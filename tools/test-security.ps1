# Task 5 evidence: JWT on REST + WebSocket handshake, and the admin-only restriction.
#
# Prerequisites: Service B and Service A are running, and the SAME key is set in this terminal
# and in the terminal that runs Service A:    $env:Jwt__Key = "<at least 32 characters>"
#
# Run from the repo root:   .\tools\test-security.ps1
Set-Location "$PSScriptRoot\.."
$base = "http://localhost:5001"
$newToken = "$PSScriptRoot\New-Token.ps1"
Start-Transcript -Path "evidence\task5-security-log.txt" -Force | Out-Null

$admin    = & $newToken -Role admin -Subject "dummy-admin"
$user     = & $newToken -Role user  -Subject "dummy-user"
$expired  = & $newToken -Role admin -Expired
$badIss   = & $newToken -Role admin -Issuer "wrong-issuer"
$badAud   = & $newToken -Role admin -Audience "wrong-audience"
$badSig   = & $newToken -Role admin -Key ("x" * 40)
$tampered = $user.Substring(0, $user.LastIndexOf('.') + 1) + ("A" * 43)   # valid header+payload, wrong signature

$script:fail = 0

function Call($label, $method, $path, $token, $body, $expect) {
    $req = @{ Method = $method; Uri = "$base$path"; UseBasicParsing = $true; Headers = @{} }
    if ($token) { $req.Headers["Authorization"] = "Bearer $token" }
    if ($body)  { $req.Body = $body; $req.ContentType = "application/json" }
    $content = ""
    try {
        $r = Invoke-WebRequest @req
        $code = [int]$r.StatusCode
        $content = $r.Content
    } catch {
        $code = [int]$_.Exception.Response.StatusCode
    }
    $verdict = "PASS"
    if ($code -ne $expect) { $verdict = "FAIL"; $script:fail++ }
    Write-Host ("[{0}] {1}  ->  HTTP {2}  (expected {3})" -f $verdict, $label, $code, $expect)
    return $content
}

function Handshake($label, $token, $expect) {
    $hdr = @("-H", "Connection: Upgrade", "-H", "Upgrade: websocket",
             "-H", "Sec-WebSocket-Version: 13", "-H", "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==")
    if ($token) { $hdr += @("-H", "Authorization: Bearer $token") }
    $code = curl.exe -s -o NUL -m 2 -w "%{http_code}" @hdr "$base/ws"
    $verdict = "PASS"
    if ([int]$code -ne $expect) { $verdict = "FAIL"; $script:fail++ }
    Write-Host ("[{0}] {1}  ->  HTTP {2}  (expected {3})" -f $verdict, $label, $code, $expect)
}

Write-Host "=== 0. Reset data (admin) ==="
Call "POST /admin/reset with admin token" "POST" "/admin/reset" $admin $null 200 | Out-Null

Write-Host "`n=== 1. REST: missing / invalid tokens (all must be 401) ==="
Call "GET  no token"                 "GET" "/api/enrolments" $null     $null 401 | Out-Null
Call "GET  malformed token"          "GET" "/api/enrolments" "abc.def.ghi" $null 401 | Out-Null
Call "GET  wrong signing key"        "GET" "/api/enrolments" $badSig   $null 401 | Out-Null
Call "GET  tampered signature"       "GET" "/api/enrolments" $tampered $null 401 | Out-Null
Call "GET  expired token"            "GET" "/api/enrolments" $expired  $null 401 | Out-Null
Call "GET  wrong issuer"             "GET" "/api/enrolments" $badIss   $null 401 | Out-Null
Call "GET  wrong audience"           "GET" "/api/enrolments" $badAud   $null 401 | Out-Null

Write-Host "`n=== 2. REST: valid tokens ==="
Call "GET  valid user token"         "GET" "/api/enrolments" $user     $null 200 | Out-Null
$created = Call "POST valid user token (3 seats on 4084-R1)" "POST" "/api/enrolments" $user '{"teamId":"TEAM-SEC","resourceId":"4084-R1","seats":3}' 201
$id = ($created | ConvertFrom-Json).id
Write-Host "    created enrolment: $id"

Write-Host "`n=== 3. Roles: PUT and DELETE are admin only ==="
Call "PUT    no token"               "PUT"    "/api/enrolments/$id" $null  '{"seats":4}' 401 | Out-Null
Call "PUT    valid NON-admin token"  "PUT"    "/api/enrolments/$id" $user  '{"seats":4}' 403 | Out-Null
Call "DELETE valid NON-admin token"  "DELETE" "/api/enrolments/$id" $user  $null         403 | Out-Null
Call "PUT    admin token"            "PUT"    "/api/enrolments/$id" $admin '{"seats":4}' 200 | Out-Null
Call "DELETE admin token"            "DELETE" "/api/enrolments/$id" $admin $null         204 | Out-Null

Write-Host "`n=== 4. WebSocket handshake (HTTP upgrade request) ==="
Handshake "handshake no token"        $null     401
Handshake "handshake invalid token"   $badSig   401
Handshake "handshake expired token"   $expired  401
Handshake "handshake valid token"     $user     101

Write-Host ""
if ($script:fail -eq 0) { Write-Host "ALL SECURITY CHECKS PASSED" } else { Write-Host "$($script:fail) CHECK(S) FAILED" }
Stop-Transcript | Out-Null
