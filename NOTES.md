

## Phase 7 — OpenTelemetry Metrics, Readiness Health Checks, StockBackplane Mode, Multi-Node Tests

### What Was Built
- **Observability (`ChatMetrics` + OpenTelemetry):** Added `System.Diagnostics.Metrics` instruments (`chat.connections.active`, `chat.messages.in`, `chat.messages.out`, `chat.channel.batch_size`, `chat.channel.flush_duration_ms`, `chat.redis.publish_duration_ms`, `chat.persist.queue_depth`, `chat.persist.write_lag_ms`, `chat.clients.slow_disconnected`, `chat.runtime.gc_pause_ms_total`, `chat.runtime.working_set_bytes`) plus .NET `System.Runtime` metrics and structured `NodeId` log scopes. Console exporter toggles via `OTEL_CONSOLE_EXPORTER=true`.
- **Health checks:** Added `/health/ready` (`DependencyHealthCheck`) checking draining state, Redis connection health, and PostgreSQL `SELECT 1`. Enriched `/health` with `workingSetMb` and `gcPauseMsTotal`.
- **StockBackplane comparison mode (`ROUTING_MODE=StockBackplane`):** Added `StockBackplaneMessageRouter` and `AddStackExchangeRedis` wiring so `Custom` targeted routing and `StockBackplane` can be benchmarked side-by-side under identical load generator runs.
- **Multi-node Testcontainers integration suite (`MultiNodeClusterTests`):** Spins up 2 independent gateway nodes + real Redis 7 + real PostgreSQL 16 and verifies: (1) cross-node DM delivery, (2) cross-node channel fan-out, (3) duplicate `clientMsgId` single delivery, (4) message recovery via replay while a node is down, and (5) Redis sequencer cold-start seeding from PostgreSQL `MAX(seq)`.

### Decisions Made
- **BCL `System.Diagnostics.Metrics` inside `Chat.Core`:** Keeps `Chat.Core` free of OpenTelemetry SDK packages while exporting seamlessly through `OpenTelemetry.Extensions.Hosting` in `Chat.Api`.
- **Keep Redis `ISequencer` and `IDedupeStore` active in `StockBackplane` mode:** Isolates the routing layer (`node:{id}` targeted pub/sub vs SignalR's broadcast backplane) so benchmark differences measure routing overhead cleanly. (Metric to compare: Redis network bytes/sec, gateway CPU, and p99 DM latency under `Custom` vs `StockBackplane`.)

### Known Limitations (Phase 7)
- `MultiNodeClusterTests` requires Docker to be running for Testcontainers.
- Phase 8 (load-driven optimization pass) and Phase 9 (EC2 deploy scripts, chaos script, final README with decision records and measured results) remain.



## Phase 7 — OpenTelemetry Metrics, Readiness Health Checks, StockBackplane Mode, Multi-Node Tests

### What Was Built
- **Observability (`ChatMetrics` + OpenTelemetry):** Added `System.Diagnostics.Metrics` instruments (`chat.connections.active`, `chat.messages.in`, `chat.messages.out`, `chat.channel.batch_size`, `chat.channel.flush_duration_ms`, `chat.redis.publish_duration_ms`, `chat.persist.queue_depth`, `chat.persist.write_lag_ms`, `chat.clients.slow_disconnected`, `chat.runtime.gc_pause_ms_total`, `chat.runtime.working_set_bytes`) plus .NET `System.Runtime` metrics and structured `NodeId` log scopes. Console exporter toggles via `OTEL_CONSOLE_EXPORTER=true`.
- **Health checks:** Added `/health/ready` (`DependencyHealthCheck`) checking draining state, Redis connection health, and PostgreSQL `SELECT 1`. Enriched `/health` with `workingSetMb` and `gcPauseMsTotal`.
- **StockBackplane comparison mode (`ROUTING_MODE=StockBackplane`):** Added `StockBackplaneMessageRouter` and `AddStackExchangeRedis` wiring so `Custom` targeted routing and `StockBackplane` can be benchmarked side-by-side under identical load generator runs.
- **Multi-node Testcontainers integration suite (`MultiNodeClusterTests`):** Spins up 2 independent gateway nodes + real Redis 7 + real PostgreSQL 16 and verifies: (1) cross-node DM delivery, (2) cross-node channel fan-out, (3) duplicate `clientMsgId` single delivery, (4) message recovery via replay while a node is down, and (5) Redis sequencer cold-start seeding from PostgreSQL `MAX(seq)`.

### Decisions Made
- **BCL `System.Diagnostics.Metrics` inside `Chat.Core`:** Keeps `Chat.Core` free of OpenTelemetry SDK packages while exporting seamlessly through `OpenTelemetry.Extensions.Hosting` in `Chat.Api`.
- **Keep Redis `ISequencer` and `IDedupeStore` active in `StockBackplane` mode:** Isolates the routing layer (`node:{id}` targeted pub/sub vs SignalR's broadcast backplane) so benchmark differences measure routing overhead cleanly. (Metric to compare: Redis network bytes/sec, gateway CPU, and p99 DM latency under `Custom` vs `StockBackplane`.)

### Known Limitations (Phase 7)
- `MultiNodeClusterTests` requires Docker to be running for Testcontainers.
- Phase 8 (load-driven optimization pass) and Phase 9 (EC2 deploy scripts, chaos script, final README with decision records and measured results) remain.



## Phase 7 — OpenTelemetry Metrics, Readiness Health Checks, StockBackplane Mode, Multi-Node Tests

### What Was Built
- **Observability (`ChatMetrics` + OpenTelemetry):** Added `System.Diagnostics.Metrics` instruments (`chat.connections.active`, `chat.messages.in`, `chat.messages.out`, `chat.channel.batch_size`, `chat.channel.flush_duration_ms`, `chat.redis.publish_duration_ms`, `chat.persist.queue_depth`, `chat.persist.write_lag_ms`, `chat.clients.slow_disconnected`, `chat.runtime.gc_pause_ms_total`, `chat.runtime.working_set_bytes`) plus .NET `System.Runtime` metrics and structured `NodeId` log scopes. Console exporter toggles via `OTEL_CONSOLE_EXPORTER=true`.
- **Health checks:** Added `/health/ready` (`DependencyHealthCheck`) checking draining state, Redis connection health, and PostgreSQL `SELECT 1`. Enriched `/health` with `workingSetMb` and `gcPauseMsTotal`.
- **StockBackplane comparison mode (`ROUTING_MODE=StockBackplane`):** Added `StockBackplaneMessageRouter` and `AddStackExchangeRedis` wiring so `Custom` targeted routing and `StockBackplane` can be benchmarked side-by-side under identical load generator runs.
- **Multi-node Testcontainers integration suite (`MultiNodeClusterTests`):** Spins up 2 independent gateway nodes + real Redis 7 + real PostgreSQL 16 and verifies: (1) cross-node DM delivery, (2) cross-node channel fan-out, (3) duplicate `clientMsgId` single delivery, (4) message recovery via replay while a node is down, and (5) Redis sequencer cold-start seeding from PostgreSQL `MAX(seq)`.

### Decisions Made
- **BCL `System.Diagnostics.Metrics` inside `Chat.Core`:** Keeps `Chat.Core` free of OpenTelemetry SDK packages while exporting seamlessly through `OpenTelemetry.Extensions.Hosting` in `Chat.Api`.
- **Keep Redis `ISequencer` and `IDedupeStore` active in `StockBackplane` mode:** Isolates the routing layer (`node:{id}` targeted pub/sub vs SignalR's broadcast backplane) so benchmark differences measure routing overhead cleanly. (Metric to compare: Redis network bytes/sec, gateway CPU, and p99 DM latency under `Custom` vs `StockBackplane`.)

### Known Limitations (Phase 7)
- `MultiNodeClusterTests` requires Docker to be running for Testcontainers.
- Phase 8 (load-driven optimization pass) and Phase 9 (EC2 deploy scripts, chaos script, final README with decision records and measured results) remain.


## Phase 8 — Hot-Path Optimization Pass

### Optimizations Implemented (Problem -> Target Metric -> Fix)

1. **Per-message Redis key/channel & buffer allocations**
   - *Problem:* `RedisSequencer`, `RedisMessageRouter`, and `RedisSubscriberHostedService` allocated new `string`/`RedisChannel` objects and copied `byte[]` buffers on every publish/receive.
   - *Target metric:* `chat.redis.publish_duration_ms`, Gen0 GC frequency, `gcPauseMsTotal`, and p99 DM latency.
   - *Fix:* Cached `RedisKey` per conversation in `RedisSequencer`, cached `RedisChannel` per node/broadcast channel in `RedisMessageRouter`, and deserialized MessagePack directly from `ReadOnlyMemory<byte>` in `RedisSubscriberHostedService`.

2. **PostgreSQL batch writer latency under bursts**
   - *Problem:* `PostgresMessageStore` opened a new `NpgsqlConnection` per flush without `NpgsqlDataSource` and waited for the full 30 ms `PeriodicTimer` tick even when `MaxBatchSize` was already queued.
   - *Target metric:* `persistWriteLagMs` and `persistQueueDepth` on `/health`.
   - *Fix:* Switched to shared `NpgsqlDataSource` and added a `SemaphoreSlim` burst wake-up when `QueueDepth >= MaxBatchSize`.

3. **Kestrel & ThreadPool connection ramp headroom**
   - *Problem:* Default ThreadPool hill-climbing stalls during rapid 10K-connection ramps and post-crash reconnect storms.
   - *Target metric:* Load generator ramp duration and zero connect timeouts/503s during `--ramp-per-sec` bursts.
   - *Fix:* Pre-sized `ThreadPool.SetMinThreads` in `Chat.Api/Program.cs` and removed Kestrel's `MaxConcurrentUpgradedConnections` limit.

4. **Channel group key allocation on broadcast flushes**
   - *Problem:* `SignalRLocalDelivery.SendBatchToChannelAsync` called `channelId.ToString()` on every flush.
   - *Target metric:* Gen0 allocations/sec under channel fan-out.
   - *Fix:* Cached `Guid -> string` group names in `SignalRLocalDelivery`.

5. **Load generator O(1) memory per conversation**
   - *Problem:* `VirtualClient` retained every seen `(convId, seq)` and `clientMsgId` indefinitely, causing RAM to grow linearly with message count across 10K virtual clients.
   - *Target metric:* Load-generator working-set RAM over sustained runs.
   - *Fix:* Replaced unbounded sets with a contiguous high-water mark (`HighestContiguousSeq`) plus a small out-of-order set for gaps above it.

---

## Phase 9 — EC2 Deploy Scripts, Chaos Automation & Final Documentation

### What Was Built
- **`deploy/aws/`:** Added `bootstrap-common.sh` (Docker, `sysctl.conf`, `ulimit -n 200000`, `chrony`), `run-infra.sh` (Redis 7 in-memory + tuned Postgres 16), `run-gateway.sh` (per-node container with host networking), `run-loadgen.sh`, and `teardown-checklist.md`.
- **Chaos automation:** Added `scripts/chaos-test.ps1` (Windows) and `scripts/chaos-test.sh` (Linux/macOS) to run `--scenario chaos`, SIGKILL `node2` mid-run, verify `unresolvedGaps=0`, and restore `node2`.
- **Final `README.md`:** Documented architecture diagram, quickstart, 5 ADRs, clock-sync limitation, results table template (zero unbacked claims), real "What broke first & how it was fixed" log, and EC2 cost-aware topology.

### Next Step (Measurement & Portfolio Proof)
1. Start Docker Desktop and run `dotnet test` (confirm 16/16 pass including `MultiNodeClusterTests`).
2. Run `.\scripts\run-benchmarks.ps1` and `.\scripts\chaos-test.ps1` to generate real CSV + `_summary.json` files in `results/`.
3. Paste the measured numbers from `results/*_summary.json` into the `README.md` results table and commit `results/` alongside the repo.
