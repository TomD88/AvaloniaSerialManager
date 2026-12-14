# Components

A reference for every type that carries behavior or state, grouped by layer. Read
[`architecture.md`](architecture.md) first for the flow; this document answers "where does
this live and what is its contract?".

## Composition root

`MainWindowViewModel` is the only place where services are constructed:

```text
MainWindowViewModel
├── SerialPortService        (one connection)
├── SettingsService          (load/save AppSettings)
├── SessionLogWriter?        (created per session)
├── TerminalViewModel(serial)
└── ScannerViewModel(scanner, settingsFactory)
```

`settingsFactory` is a `Func<SerialPortSettings?>` that the shell passes in, so the scanner
reads the *current* connection panel values without depending on the shell. Everything else
is constructor-injected, which is what makes the services testable without Avalonia.

## Services

| Type | Responsibility | Key surface |
| --- | --- | --- |
| `SerialPortService` | Owns the `SerialPort`, the read loop and the write lock | `OpenAsync`, `WriteAsync`, `CloseAsync`, `DisposeAsync`, `BytesReceived`, `StateChanged`, `ErrorOccurred` |
| `SerialPortCatalog` | Enumerates ports and resolves friendly names | `GetPorts()` |
| `PortActivityScanner` | Passive capture, single scan, baud scan | `ScanActivityAsync`, `AutoDetectBaudAsync`, `CaptureAsync` |
| `SerialDataAnalyzer` | Turns raw bytes into a `DataProfile` and scores candidates | `Analyze`, `Score`, `ToCandidate` |
| `ActivityTimeline` | Cumulative counters → bounded rate samples | `Add`, `Reset`, `Samples`, `Capacity` |
| `HexCodec` | HEX parse/format | `Parse`, `Format(byte[])`, `Format(ReadOnlySpan<byte>)` |
| `SessionLogWriter` | Async append of terminal entries to disk | `Enqueue`, `CompleteAsync`, `FilePath` |
| `SettingsService` | JSON persistence of `AppSettings` | `Load`, `Save`, `SettingsFilePath`, `LogsDirectory` |

### SerialPortService

```csharp
public enum SerialConnectionState { Disconnected, Connecting, Connected, Disconnecting }

public event Action<ReadOnlyMemory<byte>>? BytesReceived;
public event Action<SerialConnectionState>? StateChanged;
public event Action<string>? ErrorOccurred;

public SerialPortSettings? CurrentSettings { get; }
public bool IsOpen { get; }
public Task OpenAsync(SerialPortSettings settings, CancellationToken ct = default);
public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default);
public Task CloseAsync();
```

Invariants:

- Exactly one open port. A second `OpenAsync` while open is a no-op or an error, never a
  second socket.
- `BytesReceived` is raised from the read loop with a buffer the consumer may hold; the
  view model copies what it needs.
- The read loop ends on cancellation, on `IOException`, or on `InvalidOperationException`
  after the device disappears. All three are normalized into one `ErrorOccurred` + a
  transition to `Disconnected`.
- `CloseAsync` is idempotent and swallows I/O faults: closing a port whose device vanished
  must not throw.
- Open failures are translated by `BuildOpenErrorMessage` into operator language: busy
  port, `UnauthorizedAccessException` (with the `dialout` hint), unsupported baud rate,
  missing device. The original exception is preserved as `SerialPortOpenException` inner.

### SerialPortCatalog

Returns `SerialPortInfo` records sorted with a natural comparer (`COM9` before `COM10`).
On Linux it maps `/dev/ttyUSB*`/`/dev/ttyACM*` to `/dev/serial/by-id` entries, producing
labels such as `CP2102 USB to UART Bridge Controller (ttyUSB0)`. Enumeration is defensive:
a device unplugged mid-scan produces an `IOException` that is ignored, and a missing
`/dev/serial` falls back to plain port names. Pseudo-terminals are intentionally not
listed — the UI keeps a free-text port field for them.

### PortActivityScanner

```csharp
Task<ScanReport> ScanActivityAsync(SerialPortSettings settings, TimeSpan duration,
                                   IProgress<ScanProgress>?, CancellationToken);
Task<ScanReport> AutoDetectBaudAsync(SerialPortSettings baseSettings,
                                     IReadOnlyList<int> candidateBaudRates,
                                     TimeSpan durationPerCandidate,
                                     IProgress<ScanProgress>?, CancellationToken);
```

`CaptureAsync` is the primitive: open a private `SerialPort`, read into a `MemoryStream`
until the duration elapses, record a `ThroughputSample` at least every 250 ms (idle gaps
included, forced final sample), then return bytes, chunk count, elapsed time and timeline.
Nothing is ever written to the port.

The baud scan de-duplicates candidates, appends the currently configured rate, sorts them
ascending, captures each one for `durationPerCandidate`, analyses the bytes, and returns a
`ScanReport` whose `Candidates` are ordered by `Score`. A suggestion requires
`Score > 0.15`; confidence is `score × 0.55 + gap × 0.45` where `gap` is the normalized
distance from the runner-up.

### SerialDataAnalyzer

`Analyze(ReadOnlySpan<byte>)` → `DataProfile`:

| Field group | Contents |
| --- | --- |
| Volume | `TotalBytes` |
| Character classes | `PrintableRatio`, `HighBitRatio`, `NullRatio` |
| Line structure | `LineCount`, `CrLfCount`, `LoneCrCount`, `LoneLfCount`, `MaxLineLength`, `AverageLineLength`, `LineEnding` |
| Encoding | `IsValidUtf8` (strict UTF-8 probe) |
| Interpretation | `DataKind` (text/binary/none), `ProtocolHint` (JSON, NMEA, AT, CSV, unknown) |
| Previews | `SampleText`, `SampleHex` |

Scoring is a fixed linear combination, tuned for text protocols:
printable 0.50, line count (capped at 10) 0.20, valid UTF-8 0.10, any line ending 0.10,
fewer than 1% NUL bytes 0.10.

### ActivityTimeline

Ring buffer of `ThroughputSample(Offset, RxBytesPerSecond, TxBytesPerSecond)` fed with
*cumulative* counters:

```csharp
timeline.Add(elapsed, totalRx, totalTx);
timeline.Add(elapsed, totalRx, totalTx, force: true); // final point, bypasses the interval
```

Samples are only emitted when at least `minimumInterval` has elapsed since the previous
one; the rate is `Δbytes / Δtime`. `Samples` is a list that the caller copies into an
immutable array, so one property change equals one repaint.

### HexCodec

`Parse("01 03 00 0A")` accepts spaces, commas, `0x` prefixes and `\x` escapes and throws
`FormatException` with the offending token. `Format` renders lowercase, space-separated
byte pairs; the RX hex dump groups 16 bytes per line.

### SessionLogWriter

One `Channel<string>` (unbounded, single reader), one background `FileStream` in
`FileMode.Append` with `FileShare.ReadWrite` and auto-flush. Format per line:
`yyyy-MM-ddTHH:mm:ss.fffzzz [RX|TX|--] [HEX] text`. `CompleteAsync` completes the channel,
awaits the writer and is safe to call twice.

### SettingsService

Paths:

| Property | Linux |
| --- | --- |
| `AppDataDirectory` | `~/.config/AvaloniaSerialManager` |
| `SettingsFilePath` | `~/.config/AvaloniaSerialManager/settings.json` |
| `LogsDirectory` | `~/.config/AvaloniaSerialManager/logs` |

JSON is written with `WriteIndented`, enum names as strings, comments and trailing commas
tolerated on read. Saves are atomic (`settings.json.tmp` + `File.Move(overwrite: true)`).
Both `Load` and `Save` swallow exceptions: preferences are never allowed to crash the app.

## Models

| Type | Purpose |
| --- | --- |
| `SerialPortSettings` | Mutable-factory description of a connection: port, baud, data bits, stop bits, parity, handshake, DTR/RTS, timeouts. `Validate()` produces operator-facing messages; `Clone()` for scanner probes; `Describe()` for the status line. |
| `SerialPortInfo` | Display record for the port picker (name + friendly description). |
| `TerminalEntry` | Immutable console line: timestamp, direction, text, hex flag, display-ready `TimeText`, `ToLogLine()`. |
| `LineEndingOption` | Selector item: display name + the actual character sequence (`\r\n`, `\n`, `\r`, empty). |
| `DataProfile` | Statistics of a captured block plus `SampleText`/`SampleHex` previews. |
| `BaudCandidate` | One row of the baud table: rate, bytes, score, printable ratio, line count, preview, formatted display strings. |
| `ScanReport` | Full scan result: port, timing, volume, profile, suggested rate, confidence, candidates, timeline, and the display helpers used by the view (`ActivityLevel`, `DataRateText`, …). |
| `ScanProgress` | `(Percent, Message)` pushed while scanning. |
| `ThroughputSample` | `(Offset, RxBytesPerSecond, TxBytesPerSecond)` with `MaxRate`. |

Records are immutable and used directly by bindings, so no converters are needed for
display formatting. UI strings in models are Italian, like the rest of the interface.

## View models

### MainWindowViewModel

Shell and composition root (`IDisposable`; disposes the serial service and timers).

- **State:** connection panel (`PortName`, `PortDescription`, `BaudRateText`, `DataBits`,
  `Parity`, `StopBits`, `Handshake`, `DtrEnable`, `RtsEnable`), `AutoRefreshPorts`,
  `StatusMessage`, `LogToFile`, `LogFilePath`, `ThemeName`, `ConnectionState`.
- **Derived:** `IsConnected`, `IsBusy`, `IsNotBusy`, `CanEditConnection`, `IsConnectedState`,
  `ConnectionStatusText`, `ConnectionButtonText`, `ThemeButtonText`, `Ports`, `PortNames`.
- **Commands:** `ToggleConnectionCommand`, `RefreshPortsCommand`, `ToggleThemeCommand`,
  `OpenLogFolderCommand`.
- **Children:** `Terminal`, `Scanner`.
- **Responsibilities:** wires serial events to the terminal on the UI thread, runs the 2 s
  port refresh (skipped while connected or typing), debounces settings saves by 500 ms,
  starts/stops `SessionLogWriter`, applies the selected theme variant, and blocks scanning
  while connected.

Connection flow: `TryCreateSettings` validates the panel and produces a
`SerialPortSettings`; on failure it writes the message to the terminal and returns. On
success it opens the port, optionally starts logging, reports `Connesso: …` and schedules a
settings save. Both `SerialPortOpenException` and unexpected exceptions become a status
message plus a terminal entry.

### TerminalViewModel

Owns the console buffer and the transmit path.

- **Buffer:** `Entries` (capped at `MaxEntries = 5000`), `MaxLineLength = 16 KB`.
- **View state:** `IsHexView`, `ShowTimestamps`, `AutoScroll`, `IsPaused`, `ShowChart`,
  `Samples`, `RxRateText`, `TxRateText`, `RxBytesText`, `TxBytesText`, `StatusMessage`.
- **Send state:** `SendText`, `IsHexSend`, `SelectedLineEnding`, `LineEndings`,
  `IsTextLineEndingEnabled`, `ClearAfterSend`.
- **Commands:** `SendCommand`, `ClearTerminalCommand`.
- **Inbound API:** `HandleBytes(ReadOnlyMemory<byte>)` (thread-safe enqueue),
  `AddSystem(string)`, `Clear()`, `Flush()`, `ApplyPreferences(AppSettings)`.
- **Pipeline:** 75 ms `DispatcherTimer` drains the queue, feeds the stateful UTF-8 decoder,
  splits lines (folding CR+LF), enforces the 16 KB line cap, appends `TerminalEntry`
  records and trims the oldest ones beyond 5,000. Pause simply stops draining; data is
  still queued.
- **Sampling:** a 1 s timer appends to a 120-slot `ActivityTimeline` and publishes a new
  `Samples` array plus the formatted rate strings.
- **Events:** `EntryAdded` lets the shell forward entries to the log writer.

### ScannerViewModel

- **State:** `Report`, `Candidates`, `IsScanning`, `ScanSeconds` (`3…30`, default 5),
  `AutoDetectBaud`, `IsConnectionOpen`, `ProgressPercent`, `StatusMessage`.
- **Derived:** `CanStartScan` (`!IsScanning && !IsConnectionOpen`), `HasReport`,
  `CanApplySuggestion`, `IsManualDurationEnabled`.
- **Commands:** `ScanCommand`, `CancelScanCommand`, `ApplySuggestionCommand`.
- **Behavior:** builds the settings through `settingsFactory`, runs the scan with a
  `CancellationToken`, marshals progress to the UI thread, and on "apply" pushes the
  suggested baud rate back into the shell.

## Views and controls

| View | Notes |
| --- | --- |
| `MainWindow` | Header with connection panel and status pill, `TabControl` with terminal and scanner, footer with theme/log buttons. Binds exclusively to `MainWindowViewModel`; code-behind only calls `InitializeComponent`. |
| `TerminalView` | Toolbar (timestamps, HEX RX, chart, auto-scroll, pause, counters, clear), `ListBox` console, send row. Code-behind subscribes to `Entries.CollectionChanged` to scroll the last item into view when `AutoScroll` is on. |
| `ScannerView` | Port summary, duration selector, progress bar, report grid (profile, activity, suggestions) and baud candidate table with an "apply" button. |
| `ThroughputChart` | Custom `Control`. Styled properties `Samples`, `RxBrush`, `TxBrush`, `GridBrush`, `LabelBrush`; `Render` draws padding, grid, labels, RX area + line, optional TX line. Node-bounds-aware: only redraws when `Samples` is replaced. |

The chart's constants are worth knowing when changing the look: `LeftPadding = 50`,
`TopPadding = 6`, `RightPadding = 10`, `BottomPadding = 18`, `MaxRenderedPoints = 240`.

## Tests

| File | Covers |
| --- | --- |
| `SerialPortServiceTests.cs` | Open/close, RX, TX, device disappearing, error mapping, scanner capture — on a real Linux pty |
| `PseudoTerminal.cs` | Helper that allocates `openpty`, exposes the slave path and the master handle |
| `SerialDataAnalyzerTests.cs` | Profile fields, protocol hints, UTF-8 validity, scoring |
| `ActivityTimelineTests.cs` | Rate math, interval suppression, ring capacity, forced final sample |
| `HexCodecTests.cs` | Parsing variants, invalid input, formatting |
| `SettingsAndSettingsServiceTests.cs` | Round-trip, corrupt JSON fallback, atomic save |
| `TerminalViewTests.cs` | Headless `TerminalView` + view model: adding entries must not throw (regression for a null `x:Name` field) |

The view tests use `HeadlessUnitTestSession.StartNew(typeof(Program))` from
`Avalonia.Headless` and dispatch every UI interaction to the test dispatcher, which is the
supported way to exercise Avalonia controls without a display.

## Dependencies between layers

| From → To | Allowed |
| --- | --- |
| Views → ViewModels | yes (bindings only) |
| Views → Models | yes (typed `DataTemplate`, value formatting) |
| Views → Services | no |
| ViewModels → Services | yes |
| ViewModels → Models | yes |
| Services → ViewModels / Views | no |
| Services → Models | yes |
| Models → anything | no (records and enums only) |
