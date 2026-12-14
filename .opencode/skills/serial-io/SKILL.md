---
name: serial-io
description: Work on the System.IO.Ports serial layer of Avalonia Serial Manager, test without hardware using Linux pseudo-terminals, and reason about baud detection, framing and port permissions.
---

# Serial I/O workflow

Use this skill when touching `SerialPortService`, `PortActivityScanner`,
`SerialDataAnalyzer`, `HexCodec`, settings related to the port, or anything that reads
or writes bytes.

## Hard rules

- Never touch UI collections from the serial read thread. The service emits raw
  `ReadOnlyMemory<byte>`; `TerminalViewModel` queues it and renders on a
  `DispatcherTimer`.
- One owner per port. The scanner cannot run while the terminal connection is open;
  the UI enforces `ScannerViewModel.IsConnectionOpen`.
- Treat unplug as normal: catch `IOException`, `ObjectDisposedException`,
  `InvalidOperationException` and `UnauthorizedAccessException` in I/O paths.
- Modem lines (DTR/RTS) may be unsupported; failures must not prevent opening the port.
- Logging is best effort and must never block or crash data flow.

## Permissions

Linux users usually need the `dialout` group:

```bash
sudo usermod -aG dialout "$USER"
# log out and back in, then verify:
groups | grep dialout
```

Map `UnauthorizedAccessException` to a friendly, actionable message (already done in
`SerialPortService.BuildOpenErrorMessage`).

## Test without hardware (Linux)

`SerialPort.GetPortNames()` does not list pseudo-terminals, but System.IO.Ports can
open `/dev/pts/N`. Use the helper script:

```bash
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern json --interval-ms 250
```

The first stdout line is the slave path (for example `/dev/pts/3`). Paste it into the
**Porta seriale** field (it is editable) and connect. Patterns: `json`, `csv`, `nmea`,
`at`, `binary`, plus `none` to stay silent; `--text "custom"` sends a custom line;
`--echo` prints bytes the app sends. Keep the script running while the app is connected.

The slave is opened in raw mode, so payloads and app writes are never CR/LF translated:
framing (CRLF, checksums) survives byte-for-byte.

To exercise TX without hardware, run it as a silent echo device — everything the app
writes is sent straight back, so it appears in the RX pane:

```bash
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern none --loopback --echo
```

To mix both behaviours (periodic telemetry plus replies to whatever the app sends):
`--pattern at --loopback`.

The script keeps the slave side open, so the pseudo-terminal survives app disconnect
and can be reused by the scanner. Writing is non-blocking: data produced before the app
connects is dropped when the kernel buffer is full.

### Pseudo-terminal from C# tests

`tests/AvaloniaSerialManager.Tests/PseudoTerminal.cs` wraps `posix_openpt`, `grantpt`,
`unlockpt` and `ptsname`, plus `poll`/`read`/`write`. Integration tests use it to:

1. open the slave path through `SerialPortService`;
2. write from the master side and assert RX;
3. write through the service and assert TX on the master;
4. run `PortActivityScanner.ScanActivityAsync` with a background feeder.

Guard such tests with `if (!PseudoTerminal.IsSupported) return;` (Linux only).

## Baud detection

`SerialDataAnalyzer.Analyze` produces a `DataProfile`:

- printable ratio, high-bit ratio, NUL ratio;
- line counts and line-ending style (CRLF, LF, CR, none);
- UTF-8 validity, max/average line length;
- text vs binary classification and protocol hints (JSON, NMEA, AT, generic text).

`SerialDataAnalyzer.Score` ranks profiles. `PortActivityScanner.AutoDetectBaudAsync`
probes candidate rates (1 s each by default), ranks them and computes confidence from
the best score and the gap to the second candidate. It is tuned for text protocols;
binary payloads may need manual selection.

Rules of thumb:

- Do not lower the beacon of correctness: printable text with consistent lines is a
  strong signal; random binary scoring high is a bug.
- Keep `ReadTimeoutMs` small (200 ms default) so the capture loop can honour
  cancellation and record idle samples.
- The scanner timeline records every 250 ms; force the final sample so the chart's
  right edge matches the capture duration.

## Activity timeline

`ActivityTimeline` accepts cumulative counters:

```csharp
timeline.Reset(rxTotal: 0, txTotal: 0);
timeline.Add(offset, rxTotal, txTotal);            // rate = delta / time
timeline.Add(offset, rxTotal, txTotal, force: true); // always record final point
```

- Terminal: capacity 120, minimum interval 0.9 s (1 s timer).
- Scanner: capacity 600, minimum interval 250 ms.
- Rates are bytes per second and never negative (counter resets yield 0).
- Replace the chart's sample list instead of mutating it: `Samples = timeline.Samples.ToArray()`.

## Manual smoke test

1. Start the pty simulator.
2. Run the app and connect to the printed path at the simulated baud.
3. Verify RX lines, send text/hex, watch the chart move.
4. Disconnect, open **Scanner porta**, run a capture and a baud detection.
5. Check that connection errors mention permissions/port-in-use clearly.
