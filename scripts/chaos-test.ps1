param(
    [int]$Duration = 30,
    [int]$KillAfterSeconds = 15,
    [int]$DmPairs = 40,
    [int]$DmRate = 160,
    [int]$Listeners = 200,
    [int]$Posters = 5,
    [int]$PostRate = 15
)

$ErrorActionPreference = "Stop"
$Targets = "http://localhost:5001,http://localhost:5002,http://localhost:5003"

Write-Host "[chaos] Building Chat.LoadGenerator (Release)..." -ForegroundColor Cyan
dotnet build tools\Chat.LoadGenerator -c Release --nologo | Out-Null

Write-Host "[chaos] Starting 3-node cluster + Redis + Postgres..." -ForegroundColor Cyan
docker compose up --build -d | Out-Null

foreach ($port in 5001, 5002, 5003) {
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            Invoke-RestMethod -Uri "http://localhost:$port/health/ready" -TimeoutSec 2 | Out-Null
            $ready = $true
            break
        } catch {
            Start-Sleep -Seconds 1
        }
    }
    if (-not $ready) { throw "Node on port $port did not become ready." }
}

# Schedule SIGKILL on node2 mid-run (after seed + JWT + 205-client ramp complete).
$killJob = Start-Job -ScriptBlock {
    param($DelaySec, $WorkDir)
    Start-Sleep -Seconds $DelaySec
    Set-Location $WorkDir
    cmd /c "docker compose kill node2 2>&1"
} -ArgumentList $KillAfterSeconds, (Get-Location).Path

try {
    Write-Host "[chaos] Running chaos scenario (node2 will be killed in ${KillAfterSeconds}s)..." -ForegroundColor Yellow
    dotnet run --project tools\Chat.LoadGenerator -c Release --no-build -- `
        --target $Targets `
        --scenario chaos `
        --dm-pairs $DmPairs `
        --dm-rate $DmRate `
        --posters $Posters `
        --channel-listeners $Listeners `
        --post-rate $PostRate `
        --ramp-per-sec 200 `
        --duration $Duration `
        --reset true
}
finally {
    Receive-Job -Job $killJob -Wait -AutoRemoveJob | Out-Null
    Write-Host "[chaos] Bringing node2 back online..." -ForegroundColor Cyan
    cmd /c "docker compose up -d node2 2>&1" | Out-Null
}
