# Task 4b demo: performs a REST create, update and cancel so that a console WebSocket client
# (already subscribed in ANOTHER terminal) receives three events on its open connection.
#
# Terminal 1 (Service B), Terminal 2 (Service A), then:
#   Terminal 3:  $env:Jwt__Key = "<same key>"
#                $t = .\tools\New-Token.ps1 -Role user
#                dotnet run --project WsClient -- --token $t --resource 4084-R1
#   Terminal 4:  $env:Jwt__Key = "<same key>"
#                .\tools\demo-ws-events.ps1              # watch Terminal 3 while this runs
#
# Optional: a second client subscribed to --resource 4084-R2 must NOT receive these events.
param([string]$Resource = "4084-R1")

$base = "http://localhost:5001"
$newToken = "$PSScriptRoot\New-Token.ps1"
$admin = & $newToken -Role admin
$h = @{ Authorization = "Bearer $admin" }

Write-Host "1. Reset"
Invoke-RestMethod -Method Post "$base/admin/reset" -Headers $h | ConvertTo-Json -Compress
Start-Sleep -Seconds 1

Write-Host "2. REST create (3 seats)  -> expect event 'created'"
$e = Invoke-RestMethod -Method Post "$base/api/enrolments" -Headers $h -ContentType "application/json" `
        -Body (@{ teamId = "TEAM-WS"; resourceId = $Resource; seats = 3 } | ConvertTo-Json)
$e | ConvertTo-Json -Compress
Start-Sleep -Seconds 2

Write-Host "3. REST update (4 seats)  -> expect event 'updated'"
Invoke-RestMethod -Method Put "$base/api/enrolments/$($e.id)" -Headers $h -ContentType "application/json" `
        -Body '{"seats":4}' | ConvertTo-Json -Compress
Start-Sleep -Seconds 2

Write-Host "4. REST cancel            -> expect event 'cancelled'"
Invoke-WebRequest -Method Delete "$base/api/enrolments/$($e.id)" -Headers $h -UseBasicParsing |
    Select-Object StatusCode | ConvertTo-Json -Compress
