<<<<<<< HEAD
# Distributed Real-Time Chat System

ASP.NET Core + SignalR (WebSockets + MessagePack) + Redis + PostgreSQL distributed chat backend built for load testing and measurement: 30,000 concurrent WebSocket connections across 3 gateway nodes (~10K each), cross-node 1:1 DMs, a 30K-listener broadcast channel, and zero message loss across a node crash verified by sequence continuity.

---

## Architecture

```text
Load Generators (1-3 machines, WebSockets + MessagePack, SkipNegotiation = true)
          |  direct to node IPs (no load balancer / no sticky sessions)
   +------+----------+
   v      v          v
Node 1  Node 2    Node 3      ASP.NET Core + SignalR (~10K WebSockets each)
   |      |          |         - Thin ChatHub -> Core SendPipeline
   |      |          |         - Per-node TTL membership cache
   |      |          |         - ChannelBatcher (100ms PeriodicTimer)
   +------+----------+
          |
     +----+------------------+
     v                       v
   Redis 7             PostgreSQL 16
   - presence:{uid}    - users, conversations, members, messages
   - node:{nodeId}     - PK (conversation_id, seq)
   - seq:{convId}      - Unique (conversation_id, sender_id, client_msg_id)
   - dedupe:{...}      - Async UNNEST batch writer (off delivery hot path)
   - channel:{cid}
```

### Solution Layout & Dependency Rule

`Chat.Api -> Chat.Infrastructure -> Chat.Core -> Chat.Contracts`

`Chat.LoadGenerator -> Chat.Contracts` only.

`Chat.Core` has zero references to ASP.NET Core, EF Core, or Redis.

---

## Quickstart (Local 3-Node Cluster)

### 1. Run all unit + Testcontainers multi-node integration tests

Requires Docker running for `MultiNodeClusterTests`:

```bash
dotnet test
```

### 2. Start 3 gateway nodes + Redis + PostgreSQL

```bash
docker compose up --build -d
```

* Gateways: `http://localhost:5001`, `http://localhost:5002`, `http://localhost:5003`
* Browser test page: open `http://localhost:5001/` as **Alice** and `http://localhost:5002/` as **Bob** to verify cross-node JWT WebSocket DMs.

### 3. Run load scenarios

```bash
# Mixed DM + broadcast channel across all 3 nodes
dotnet run --project tools/Chat.LoadGenerator -c Release -- \
  --target http://localhost:5001,http://localhost:5002,http://localhost:5003 \
  --scenario mixed \
  --dm-pairs 100 --dm-rate 400 \
  --posters 5 --channel-listeners 400 --post-rate 25 \
  --ramp-per-sec 300 --duration 30 --reset true
```

### 4. Compare Custom targeted routing vs Stock SignalR Redis backplane

```powershell
.\scripts\run-benchmarks.ps1
```

### 5. Run chaos test (kill `node2` mid-run and verify zero unresolved sequence gaps)

```powershell
.\scripts\chaos-test.ps1
```

Linux/macOS: `bash scripts/chaos-test.sh`

---

## Architecture Decision Records (ADRs)

### ADR 1: Custom Targeted Routing vs. Stock SignalR Redis Backplane

* **Decision:** Default to `ROUTING_MODE=Custom`, where each node subscribes only to `node:{nodeId}` and looks up recipient presence in Redis before publishing (delivering locally when on the same node). Keep `ROUTING_MODE=StockBackplane` (`AddStackExchangeRedis`) strictly as a switchable benchmark baseline.
* **Why:** SignalR's stock Redis backplane broadcasts user messages across backplane channels to every node, creating O(N_nodes) pub/sub fan-out and deserialization overhead even when the recipient is on the same node. Targeted routing eliminates cross-node noise for same-node DMs and sends cross-node DMs to exactly one subscriber.

### ADR 2: Channel Broadcast Batching (`ChannelBatcher`)

* **Decision:** Buffer accepted channel messages in a bounded `Channel<ChatMessageDto>` and flush one array per channel every 100 ms (`PeriodicTimer`) to `channel:{channelId}`, where each node invokes `Clients.Group(channelId).SendAsync("messages", batch)` once.
* **Why:** With 10K local listeners per node and 20–50 posts/sec, sending individual frames serializes and writes 200K–500K separate WebSocket frames/sec per node. Batching every 100 ms amortizes MessagePack serialization and socket write syscalls by 5–10x while keeping added latency bounded at <=100 ms.

### ADR 3: Ordering by Monotonic `seq`, Never Timestamps

* **Decision:** Every conversation's canonical order is an integer `seq` assigned atomically via Redis `INCR seq:{conversationId}` (seeded on cold start from PostgreSQL `MAX(seq)` via `SET NX`).
* **Why:** Wall clocks drift across nodes and machines, so timestamp ordering breaks replay and gap detection. Dense monotonic integers make gaps trivially detectable (`received 41 then 43 => missing 42`) and deterministic to recover.

### ADR 4: Redis Pub/Sub (At-Most-Once) + PostgreSQL Sequence Replay

* **Decision:** Accept that Redis pub/sub is at-most-once and pair it with asynchronous PostgreSQL persistence (`UNNEST` batch writer), client-side dedupe, gap detection, and `Resync` / `GET /conversations/{id}/messages?afterSeq=N`.
* **Why:** Avoiding durable message brokers (Kafka / Redis Streams) keeps hot-path latency minimal and operational footprint small. Any message dropped during a node crash or slow-consumer disconnect is already queued/persisted in PostgreSQL and recovered cleanly on reconnect.

### ADR 5: Selective Redis Features (No Redis Streams or Lua Rate Limiting in v1)

* **Decision:** Use Redis strictly for: (1) `presence:{userId}` with 30s TTL + 10s pipelined heartbeats, (2) targeted `node:{nodeId}` pub/sub, (3) `INCR seq:{conversationId}` with `SET NX` cold-start seeding, (4) `SET dedupe:... NX EX 600`, and (5) `channel:{channelId}` MessagePack batch pub/sub. Rate limiting stays in-process per node (`SendRateLimiter` + ASP.NET Core connect limiter).
* **Why:** Every Redis round trip on the hot path costs tail latency. Keeping rate limits local and avoiding Streams consumer-group bookkeeping keeps Redis CPU low; Streams or distributed rate limits are deferred until measurements prove a need.

---

## Latency Measurement & Clock Sync Limitation

* **Single-machine (`--same-process true`, default):** Sender and receiver share `Stopwatch.GetTimestamp()`, giving microsecond-accurate end-to-end latency with zero clock skew.
* **Multi-machine (`--same-process false`):** Sender embeds `DateTime.UtcNow.Ticks`. All load-generator instances **must** run `chrony`/NTP (configured by `deploy/aws/bootstrap-common.sh`); residual NTP skew (typically 0.5–2 ms within a single AWS AZ) directly affects cross-machine latency readings.

---

## Measured Results

> **Policy:** Only numbers backed by a committed CSV + `_summary.json` in `results/` may be claimed here. Run `.\scripts\run-benchmarks.ps1`, `.\scripts\chaos-test.ps1`, and your EC2 30K runs, commit the resulting `results/*.csv` and `results/*_summary.json` files, and populate the table below directly from those artifacts.

### Local 3-Node Docker Results (Windows 11 + Docker Desktop, 3 Gateways + Redis + PostgreSQL)

| Artifact (`results/`) | Mode | Conns | Scenario | Avg Del/sec | p50 (ms) | p95 (ms) | p99 (ms) | Unresolved Gaps |
| --- | --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |
| `20261201_104559_mixed_summary.json` | `Custom` (pre-fix) | 605 | `mixed` | 1,006.49 | 346.88 | 6,803.46 | 13,762.56 | — |
| `20261201_111630_mixed_summary.json` | `Custom` | 605 | `mixed` | 3,234.49 | 212.22 | 4,198.40 | 9,158.66 | — |
| `20261201_111742_mixed_summary.json` | `StockBackplane` | 605 | `mixed` | 3,034.79 | 214.66 | 3,469.31 | 9,928.70 | — |
| `20261201_112215_dm-only_summary.json` | `Custom` (pre-fix) | 200 | `dm-only` | 558.19 | 15.32 | 535.04 | 1,810.43 | — (`gapsDetected=0`) |
| `20261201_113125_dm-only_summary.json` | `Custom` (post-fix) | 200 | `dm-only` | 714.14 | 21.01 | 142.34 | 413.18 | — (`gapsDetected=0`) |
| `20261201_112310_dm-only_summary.json` | `StockBackplane` | 200 | `dm-only` | 746.43 | 12.99 | 65.98 | 177.28 | — (`gapsDetected=0`) |
| `20261201_111846_chaos_summary.json` | `Custom` (kill `node2`) | 205 → 137 | `chaos` | 1,916.68 | 63.17 | 114.62 | 212.86 | **0** (`7,165` recovered) |
| *EC2 30K run (`results/..._summary.json`)* | `Custom` | 30,000 | `mixed` | — | — | — | — | — |

---

## What Broke First & How It Was Fixed

1. **TestHost `PipeWriter.UnflushedBytes` crash on .NET 10 (`IntegrationTests`):** `Microsoft.AspNetCore.Mvc.Testing` 8.x threw `InvalidOperationException` under .NET 10's `System.Text.Json`. Fixed by aligning all projects and `Mvc.Testing` to `net10.0` / `10.0.*`.
2. **Hot-path allocations on Redis pub/sub & channel fan-out:** Per-message `string`/`RedisChannel` creation, `byte[]` copies on `ChannelMessageQueue`, and `Guid.ToString()` on group sends created avoidable Gen0 pressure. Fixed in Phase 8 by caching `RedisKey`/`RedisChannel`/group strings and deserializing MessagePack directly from `ReadOnlyMemory<byte>`.
3. **Load generator memory growth on long runs:** Storing every received `(convId, seq)` and `clientMsgId` in unbounded `ConcurrentDictionary`s scaled linearly with total messages received across 10K clients. Fixed in Phase 8 with an O(1)-memory contiguous high-water-mark tracker per conversation.
4. **Persist writer idle delay under bursts:** Waiting for a fixed 30 ms `PeriodicTimer` tick even when a full 500-message batch was already queued increased `persistWriteLagMs`. Fixed in Phase 8 using `NpgsqlDataSource` + a `SemaphoreSlim` burst wake-up signal.
5. **Docker build `NETSDK1064` (`MessagePackAnalyzer 3.1.12` not found):** `COPY src/ src/` in `Dockerfile` copied Windows `bin/` and `obj/` folders over the Linux `dotnet restore` output. Fixed by adding `.dockerignore` to exclude `**/bin/` and `**/obj/`.
6. **Concurrent EF Core migration race (`42P07: relation "conversations" already exists`):** `node1`, `node2`, and `node3` raced on `MigrateAsync()` when starting simultaneously against a fresh PostgreSQL container. Fixed by serializing `MigrateAsync()` with `pg_advisory_lock(8421001)`.
7. **PostgreSQL connection exhaustion (`53300: sorry, too many clients already`):** `postgres:16-alpine` defaulted to `max_connections=100` in `docker-compose.yml`, which was exhausted by 3 gateway nodes' pools + 32-way parallel `/dev/token` calls. Fixed by setting `max_connections=300` in `docker-compose.yml`.
8. **Cross-node `ChannelBatcher` reordering causing a `Resync` storm:** Unsynchronized 100 ms `ChannelBatcher` timers across 3 nodes delivered `seq=11` before `seq=10`, triggering hundreds of simultaneous `Resync` queries into PostgreSQL. Fixed with a 250 ms reorder window + single-flight `_resyncScheduled` guard in `VirtualClient.cs`.
9. **False DM gaps on alternating sends & channel replay cap accounting:** `SendDirectAsync` did not record its own `ack.Seq`, causing alternating DM senders to treat their own messages as gaps; and channel continuity checks counted intentionally capped (>100) history as loss. Fixed by recording self-sent DM `ack.Seq` and advancing the channel baseline to `page[0].Seq - 1` on replay.
10. **Head-of-line blocking in `RedisSubscriberHostedService`:** `nodeQueue.OnMessage(async msg => ...)` awaited `_localDelivery.SendDirectToUserAsync(...)` sequentially on the `ChannelMessageQueue` reader, stalling subsequent DMs on that node behind any slow SignalR send (1,810 ms p99). Fixed by dispatching `DispatchNodeEnvelopeAsync(envelope)` concurrently without blocking the queue callback, cutting `dm-only` p99 by 4.4x (`1,810.43 ms -> 413.18 ms`) and p95 by 3.8x (`535.04 ms -> 142.34 ms`).

---

## Cost-Aware AWS EC2 Deployment (~$1.00–$1.50/hr)

Single region, single AZ, single public subnet, private IPs between nodes, **no NAT Gateway, no ALB, no RDS**:

* 3x `c6i.xlarge` gateway nodes (`deploy/aws/bootstrap-common.sh` + `deploy/aws/run-gateway.sh`)
* 1x `c6i.xlarge` infra node running Redis + PostgreSQL in Docker (`deploy/aws/run-infra.sh`)
* 3x `c6i.large`/`c6i.xlarge` load generator nodes (`deploy/aws/run-loadgen.sh`)
* Follow **`deploy/aws/teardown-checklist.md`** immediately after capturing `results/` so no billable resources remain.
=======
# distributed-chat-gateway
>>>>>>> c9119932f7194e391bfb8ecb70609a317b8a8bbb
