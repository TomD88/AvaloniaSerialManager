# Architecture

How the application is put together, why it is split this way, and where the interesting
decisions live. For per-type details see [`components.md`](components.md); for build and
test recipes see [`development.md`](development.md).

## Goals and constraints

| Goal | Consequence |
| --- | --- |
| Never freeze the UI during serial I/O | All reads, writes and log writes happen off the UI thread; the UI only consumes batches. |
| Survive a device disappearing at any moment | Every close/dispose/read path tolerates `IOException` and treats modem lines as best effort. |
| Be usable on first contact with unknown hardware | A passive scanner infers framing and baud rate instead of requiring guesswork. |
| Stay dependency-free where it matters | The chart is a custom `Control`; no third-party chart package is pinned to a specific Avalonia version. |
| One obvious place per concern | MVVM with thin code-behind: services own behavior, view models own state, views own pixels. |

Stack: .NET 10, Avalonia 12.2.1, CommunityToolkit.Mvvm 8.4.2, System.IO.Ports 10.0.16.

## Layers

```mermaid
flowchart TB
    subgraph View["Views (XAML)"]
        MW[MainWindow]
        TV[TerminalView]
        SV[ScannerView]
        TC[ThroughputChart]
    end
    subgraph VM["ViewModels"]
        MVM[MainWindowViewModel]
        TVM[TerminalViewModel]
        SVM[ScannerViewModel]
    end
    subgraph Svc["Services"]
        SPS[SerialPortService]
        CAT[SerialPortCatalog]
        SCAN[PortActivityScanner]
        ANA[SerialDataAnalyzer]
        TL[ActivityTimeline]
        LOG[SessionLogWriter]
        SET[SettingsService]
        HEX[HexCodec]
    end
    subgraph Mod["Models"]
        ST[SerialPortSettings]
        TE[TerminalEntry]
        SR[ScanReport / BaudCandidate / DataProfile]
        TS[ThroughputSample]
    end
    SIO[(System.IO.Ports)]

    MW --> MVM
    TV --> TVM
    SV --> SVM
    TC --> TS

    MVM --> TVM
    MVM --> SVM
    MVM --> SPS
    MVM --> SET
    MVM --> LOG
    TVM --> SPS
    TVM --> TL
    TVM --> HEX
    SVM --> SCAN
    SCAN --> ANA
    SCAN --> TL

    SPS --> SIO
    SPS --> ST
    CAT --> ST
    SET --> ST
    TVM --> TE
    SCAN --> SR
```

Rules that keep the picture honest:

- Views bind to view models only; they never touch services.
- `MainWindowViewModel` is the composition root: it constructs services and injects them
  into child view models. There is no DI container — the graph has one root and a dozen
  nodes, so an explicit constructor is shorter than a container registration.
- Services are platform-agnostic and testable without Avalonia, except
  `SerialPortCatalog`, which reads Linux sysfs paths.

## Threading model

| Thread | Owns | Rules |
| --- | --- | --- |
| UI (dispatcher) | All view models, `ObservableCollection`, timers, bindings | Everything observable is mutated here. |
| Serial read loop (background task) | `SerialPort.BaseStream.ReadAsync` | Raises `BytesReceived` with a rented/owned buffer copy; never touches view models. |
| Serial write call | Caller thread, guarded by a `SemaphoreSlim` | Writes are serialized so two sends cannot interleave on the wire. |
| Log writer (background task) | `Channel<string>` consumer, `FileStream` | Best effort: failures are swallowed by design. |
| Scanner worker (`Task.Run`) | Its own `SerialPort`, its own timeline | Never runs while the terminal holds the port. |

`MainWindowViewModel` marshals serial events with `Dispatcher.UIThread.Post`; nothing on
the serial side calls into the UI directly. Timers (`DispatcherTimer`) all run on the UI
thread:

| Timer | Interval | Purpose |
| --- | --- | --- |
| Terminal flush | 75 ms | Drain queued byte chunks and update `Entries` in batches |
| Activity sample | 1 s | Append a throughput sample to the chart |
| Port refresh | 2 s | Re-enumerate ports, silently |
| Settings save | 500 ms | Debounce disk writes after a preference change |

## Receive path

```mermaid
sequenceDiagram
    participant Dev as Device
    participant SPS as SerialPortService
    participant MW as MainWindowViewModel
    participant TVM as TerminalViewModel
    participant Q as ConcurrentQueue
    participant UI as Entries (ListBox)

    Dev->>SPS: bytes
    SPS->>SPS: ReadLoopAsync (background)
    SPS-->>MW: BytesReceived(chunk)
    MW->>MW: Dispatcher.UIThread.Post
    MW->>TVM: HandleBytes(chunk)
    TVM->>Q: Enqueue
    Note over TVM: 75 ms flush timer (UI thread)
    TVM->>Q: TryDequeue all
    TVM->>TVM: UTF-8 decode + line split
    TVM->>UI: Entries.Add (bounded to 5000)
    TVM->>TVM: counters + timeline sample
```

Why queue and batch instead of updating per chunk: a chatty device at 115200 baud delivers
thousands of tiny reads per second. One collection change per read would starve the
dispatcher and make the chart stutter; batching keeps the UI at ~13 updates per second
regardless of incoming rate.

The decoder is a stateful `UTF8Encoding.GetDecoder()`, not `Encoding.UTF8.GetString`. A
three-byte character split across two reads is therefore reassembled, and partial
sequences are held until the rest arrives rather than rendered as `�`.

Line splitting is incremental through a `StringBuilder` (`_lineBuffer`) with a 16 KB cap
per line: an endless stream without newlines cannot grow memory without bound. A pending
CR followed by LF is folded into a single line break (`_skipNextLf`), so CRLF devices do
not produce blank lines.

## Transmit path

`TerminalViewModel.SendAsync` builds the payload (text → UTF-8 with the selected line
ending, or HEX → `HexCodec.Parse`), rejects empty input, awaits
`SerialPortService.WriteAsync`, then appends a local TX entry and updates counters. The
write is guarded by a semaphore in the service; the UI stays responsive because the await
never blocks the dispatcher.

Errors are reported through the same channel as everything else: an `AddSystem` entry in
the terminal plus `StatusMessage`, never an exception dialog.

## Connection lifecycle

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> Opening: Connetti
    Opening --> Connected: OpenAsync succeeds
    Opening --> Disconnected: SerialPortOpenException
    Connected --> Closing: Disconnetti
    Connected --> Disconnected: ErrorOccurred (device lost)
    Closing --> Disconnected: CloseAsync (tolerant)
```

`SerialPortService` owns exactly one `SerialPort` at a time. `OpenAsync` builds the port
from `SerialPortSettings`, arms DTR/RTS when the platform allows it, starts the read loop
and raises `StateChanged`. `CloseAsync` cancels the read loop, waits for it, closes the
port and swallows I/O faults — a device unplugged mid-close must not throw.

Open failures are translated into operator language by `BuildOpenErrorMessage`: busy
port, missing device, `UnauthorizedAccessException` (with the `dialout` hint), invalid
baud rate. The view model displays that message verbatim.

## Scanner pipeline

```mermaid
flowchart LR
    A[SerialPortSettings] --> B[CaptureAsync<br/>own port, passive read]
    B --> C[Byte buffer]
    B --> D[ActivityTimeline<br/>600 samples @ 250 ms]
    C --> E[SerialDataAnalyzer.Analyze]
    E --> F[DataProfile]
    F --> G[Score 0..1]
    G --> H[BaudCandidate ranking]
    H --> I[ScanReport<br/>suggested baud + confidence]
    D --> I
```

Capture is deliberately passive: the scanner opens its own port, reads for the requested
duration and writes nothing, so it cannot perturb a device in an unknown state. It records
idle gaps too, which is how the chart shows "bursts" instead of a flat line.

Single-port scan and baud scan share the same capture primitive. The baud scan repeats it
per candidate and ranks results with `SerialDataAnalyzer.Score`:

```text
score = printableRatio × 0.50
      + min(lineCount, 10)/10 × 0.20
      + (validUtf8 ? 0.10 : 0)
      + (hasLineEnding ? 0.10 : 0)
      + (nullRatio < 1% ? 0.10 : 0)
```

Confidence combines quality with separation from the runner-up, so a high score that is
matched by another candidate is reported as uncertain:

```text
confidence = clamp(score × 0.55 + gap × 0.45, 0, 1)   where gap = (best − second) / best
```

A baud rate is suggested only when the best candidate scored above 0.15; otherwise the
report says so explicitly instead of inventing an answer.

## Activity timeline and chart

`ActivityTimeline` converts cumulative byte counters into rate samples:

- `Add(elapsed, totalRx, totalTx)` records B/s only when at least `minimumInterval`
  elapsed (0.9 s for the terminal, 250 ms for the scanner), plus a forced final point.
- Capacity is a hard ring: 120 samples for the terminal (≈2 minutes), 600 for a scan.
- Samples are immutable value objects; the view model replaces the whole array so a single
  property change triggers exactly one repaint.

`ThroughputChart` is a custom `Control` (~250 lines) that draws grid, axis labels, RX
area/line and optional TX line with `DrawingContext`. Axes auto-scale to 1/2/5 × 10ⁿ; the
TX line is skipped when all TX samples are zero; a "no traffic" placeholder covers the
empty case; at most 240 points are rendered (subsampled if necessary).

Why not a chart library: none of the popular packages supported the pinned Avalonia 12
API, and a live chart of two series does not justify the dependency. The custom control
has no allocation on the render path beyond the sample array.

## Settings and logging

`SettingsService` maps `AppSettings` to
`<ApplicationData>/AvaloniaSerialManager/settings.json` (`~/.config` on Linux). Writes go
to `settings.json.tmp` and are moved over the original, so a crash mid-write cannot leave
truncated JSON. Load failures return defaults rather than throwing; preferences are never
worth a crash.

`SessionLogWriter` is a `Channel<string>` with one reader and asynchronous append
(`FileMode.Append`, `FileShare.ReadWrite`, auto-flush). Entries are formatted as
`timestamp [RX|TX|SYS] [HEX] text`. `CompleteAsync` closes the channel and waits for the
pending lines, so disconnecting does not lose the tail of the session.

## Error handling principles

1. **One bad device, one message.** An I/O failure raises `ErrorOccurred` once, disconnects
   and reports in the terminal; it does not retry in a loop.
2. **Modem lines are optional.** `DtrEnable`/`RtsEnable` may throw
   `PlatformNotSupportedException` or `IOException` on unusual drivers; both are ignored.
3. **Logging cannot break communication.** Every log operation is fire-and-forget.
4. **Scanning cannot steal the port.** The scanner is disabled while a connection is open
   (`Scanner.IsConnectionOpen`).
5. **Startup must never fail on settings.** Corrupt or unreadable JSON degrades to
   defaults.

## Deliberate omissions

- No plugin system, no scripting, no macro engine: the tool stays a terminal plus
  diagnostics.
- No multi-port dashboard: one connection at a time keeps the chart, counters and status
  unambiguous.
- No telemetry, no network access of any kind.

## Where to extend

| Want to… | Start here |
| --- | --- |
| Support another protocol hint | `SerialDataAnalyzer.Analyze` (profile fields) and `ScanReport` display in `ScannerView.axaml` |
| Add a chart series | `ActivityTimeline` + `ThroughputChart` (add a property + draw pass) |
| Add a preference | `AppSettings`, `TerminalViewModel.ApplyPreferences`, `MainWindowViewModel.ScheduleSave` |
| Change framing options | `SerialPortSettings`, then the connection panel bindings |
| Add another transport (TCP, BLE) | Implement the `SerialPortService` surface (`OpenAsync`/`WriteAsync`/`CloseAsync` + events) and inject it where the service is constructed |
