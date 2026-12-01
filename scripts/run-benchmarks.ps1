param(
    [int]$Duration = 30,
    [int]$DmPairs = 100,
    [int]$DmRate = 400,
    [int]$Listeners = 400,
    [int]$Posters = 5,
    [int]$PostRate = 25
)

$ErrorActionPreference = "Stop"
$Targets = "http://localhost:5001,http://localhost:5002,http://localhost:5003"

function Wait-Healthy {
    param([string]$Url)
    for ($i = 0; $i -lt 30; $i++) {
        try {
            Invoke-RestMethod -Uri "$Url/health/ready" -TimeoutSec 2 | Out-Null
            return
        } catch {
            Start-Sleep -Seconds 1
        }
    }
    throw "Timed out waiting for $Url/health/ready"
}

function Run-Suite {
    param([string]$RoutingMode)
    Write-Host "`n=== Starting 3-node cluster with ROUTING_MODE=$RoutingMode ===" -ForegroundColor Cyan
    $env:ROUTING_MODE = $RoutingMode
    docker compose up --build -d --force-recreate node1 node2 node3 | Out-Null

    Wait-Healthy "http://localhost:5001"
    Wait-Healthy "http://localhost:5002"
    Wait-Healthy "http://localhost:5003"

    Write-Host "Running mixed benchmark ($RoutingMode)..." -ForegroundColor Yellow
    dotnet run --project tools\Chat.LoadGenerator -c Release -- `
        --target $Targets `
        --scenario mixed `
        --dm-pairs $DmPairs `
        --dm-rate $DmRate `
        --posters $Posters `
        --channel-listeners $Listeners `
        --post-rate $PostRate `
        --ramp-per-sec 300 `
        --duration $Duration `
        --reset true

    Write-Host "Node health snapshots ($RoutingMode):"
    foreach ($port in 5001, 5002, 5003) {
        $h = Invoke-RestMethod -Uri "http://localhost:$port/health"
        Write-Host "  node($port): persisted=$($h.totalPersisted) lagMs=$($h.persistWriteLagMs) ramMb=$($h.workingSetMb) gcPauseMs=$($h.gcPauseMsTotal)"
    }
}

docker compose up -d postgres redis | Out-Null
Run-Suite -RoutingMode "Custom"
Run-Suite -RoutingMode "StockBackplane"

Write-Host "`nBenchmark complete. Inspect results\*_summary.json and record measured values in NOTES.md." -ForegroundColor Green
