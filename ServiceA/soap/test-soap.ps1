Set-Location "$PSScriptRoot\.."
$base = "http://localhost:5001"
$soap = "$base/soap/availability"
Start-Transcript -Path "soap\soap-test-log.txt" -Force | Out-Null

function Send-Soap($file) {
    curl.exe -s -i -X POST $soap -H "@soap/headers.txt" --data-binary "@soap/$file"
    Write-Host ""
}

Write-Host "=== 0. Reset data ==="
Invoke-RestMethod -Method Post "$base/admin/reset" | ConvertTo-Json

Write-Host "=== 1. SOAP availability BEFORE the REST transaction (4084-R1) ==="
Send-Soap "availability-valid.xml"

Write-Host "=== 2. REST: create enrolment, 3 seats on 4084-R1 ==="
$body = '{"teamId":"TEAM-01","resourceId":"4084-R1","seats":3}'
Invoke-RestMethod -Method Post "$base/api/enrolments" -ContentType "application/json" -Body $body | ConvertTo-Json

Write-Host "=== 3. SOAP availability AFTER (available must drop by 3) ==="
Send-Soap "availability-valid.xml"

Write-Host "=== 4. SOAP with invalid resource ID (must be a SOAP Fault) ==="
Send-Soap "availability-invalid.xml"

Stop-Transcript | Out-Null
