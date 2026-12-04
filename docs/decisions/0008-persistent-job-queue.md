# ADR 0008: Persistent job queue

## Context
M3 makes scanning recoverable: work must survive restarts, be cancellable, and show live
progress — without introducing external services or violating the offline/no-daemon rules.

## Decision
- **SQLite is the source of truth.** `background_job` rows persist before execution; an
  in-process unbounded channel (System.Threading.Channels, already in the BCL) feeds a single
  consumer loop. No hosted-services framework; the App starts/stops `ScanJobService` on
  startup/exit.
- **Single process, single consumer.** Jobs run strictly sequentially in queue order.
- **Recovery at StartAsync:** jobs found `Running` are marked `Failed` with "Interrupted by
  application shutdown" (their process is gone; nobody can observe them). `Queued` jobs are
  re-fed automatically — scans are read-only and idempotent, so resuming is safe by design.
- **Cancellation:** queued jobs finish as `Cancelled` immediately; running jobs cancel
  cooperatively through the scanner token and land in `Cancelled` with partial progress kept.
- **Progress is persisted** (`files_processed` / `files_total`) at the scanner's throttled
  cadence (every 128 files), so state lives in the database rather than in UI memory.
- **Audit linkage:** completed/failed scan jobs reference their `scan_generation` row;
  cancelled scans link nothing (they prove nothing).
- **Shutdown:** StopAsync cancels the current job and waits up to 5 s for it to persist its
  terminal state before the process exits.

## Alternatives considered
In-memory only queue (lost on restart — violates recovery goal); OS Task Scheduler (external
state, harder to audit); full Generic Host + BackgroundService infrastructure (unnecessary for
one sequential consumer today).

## Consequences
Restarting mid-scan never corrupts anything: the interrupted job is honestly reported Failed
and can simply be re-run from the Library page. Adding new job kinds later (thumbnails,
hashing) means adding enum values plus a processor branch behind the same loop.

## Revisit conditions
If parallelism becomes necessary (e.g., thumbnail fan-out), introduce per-kind worker pools
behind the same repository; revisit auto-resume if users object to queued scans starting on
launch.
