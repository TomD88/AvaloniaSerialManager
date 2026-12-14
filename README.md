# Avalonia Serial Manager

A cross-platform serial terminal and diagnostics tool for .NET 10 and Avalonia 12.
It is meant to be useful in two situations: everyday work on a device you already know,
and the first ten minutes with a device you know nothing about.

![Avalonia Serial Manager](AvaloniaSerialManager.PNG)

## Features

### Terminal

- Text and HEX rendering of incoming data, switchable at runtime.
- Incremental UTF-8 decoding: multi-byte characters split across reads are reassembled
  instead of turning into replacement characters.
- Timestamps, pause, auto-scroll and a bounded buffer (5,000 lines, 16 KB per line).
- RX/TX byte counters with human-readable units.

### Transmission

- Text or HEX payloads, so you can send `AT\r\n` or `01 03 00 00 00 0A C5 CD`.
- Selectable line ending (CRLF, LF, CR, none), with an explicit "no line ending" mode for
  binary protocols.
- Optional clear-after-send for interactive command/response work.
- Writes are serialized and never block the UI thread.

### Live throughput chart

- RX and TX rate in bytes per second, sampled once per second over a 120-sample window.
- Automatic axis scaling (1/2/5 × 10ⁿ), theme-aware colors, TX line hidden when idle.
- Can be hidden from the toolbar; the preference is persisted.

### Port scanner

- Passive capture: it reads the device without writing a single byte.
- Classifies the traffic (text vs binary, printable ratio, NUL bytes, line framing,
  line ending) and hints at known protocols (JSON, NMEA 0183, AT commands, CSV).
- Heuristic baud-rate detection: the same port is sampled at 300…230400 baud and the
  candidates are ranked by text plausibility, line structure, UTF-8 validity and the
  absence of NUL bytes.
- Shows the winning baud rate with a confidence score and applies it with one click.
- The captured window is also plotted, idle gaps included, so you can spot bursts.

### Port management

- Automatic port list refresh every 2 seconds, silent and non-destructive: it never
  overwrites a port you typed by hand.
- Friendly USB names on Linux, resolved from `/dev/serial/by-id` (VID/PID,
  manufacturer, product).
- Manual port entry, which is the only way to open pseudo-terminals such as
  `/dev/pts/3` (they do not appear in `SerialPort.GetPortNames()`).
- Actionable errors for busy ports, missing devices and permission problems instead of
  raw exception text.

### Session logging

- Optional log file per connection, written on a background channel so disk I/O never
  touches the UI thread.
- One line per entry with ISO-8601 timestamp, direction and optional HEX marker:

  ```text
  2026-12-14T21:03:11.482+01:00 [RX] {"temp":21.5,"hum":48}
  ```

- A failed log write never breaks the connection.

### Settings and themes

- Preferences persisted as JSON in the platform application-data directory, written
  atomically (temporary file + move) and forgiving on parse errors.
- Light and dark themes, switchable at runtime; every color is a dynamic resource, so
  custom themes are a resource-dictionary edit away.
- Window-independent state: the last port, baud rate, framing, view mode, chart
  visibility and log preference are restored on start.

## Requirements

- .NET SDK 10 — the repository pins `10.0.405` in `global.json`.
- Windows 10+, Linux or macOS.
- On Linux, access to the device (usually membership in `dialout`):

  ```bash
  sudo usermod -aG dialout "$USER"   # then log out and back in
  ```

## Run it

```bash
git clone https://github.com/TomD88/AvaloniaSerialManager.git
cd AvaloniaSerialManager
dotnet run --project AvaloniaSerialManager/AvaloniaSerialManager.csproj
```

If the SDK lives outside the default location (for example `~/.dotnet`), the app host
needs to know where the runtime is:

```bash
DOTNET_ROOT="$HOME/.dotnet" dotnet run --project AvaloniaSerialManager/AvaloniaSerialManager.csproj
```

Standalone build:

```bash
dotnet publish AvaloniaSerialManager/AvaloniaSerialManager.csproj \
  -c Release -r linux-x64 --self-contained
```

Then open the port, press **Connetti** and start typing. **Analizza** opens the scanner,
which works on a port that is *not* currently connected.

## Try it without hardware

The repository ships a pseudo-terminal simulator that behaves like a device emitting
data on a serial line. It prints the pty path on its first line of stdout:

```bash
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern json
# /dev/pts/3
```

Paste that path into the port field and connect. Useful patterns:

| Pattern | Emits |
| --- | --- |
| `json` | Sensor-like JSON lines |
| `nmea` | NMEA 0183 sentences with valid checksums |
| `at` | AT command traffic |
| `csv` | CSV rows |
| `none` | Nothing periodic — combine with `--loopback` for a pure echo device |

To see your own transmissions come back, use a loopback device:

```bash
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern none --loopback --echo
```

On systems without `python3`'s `pty` module, `socat` does the same job:

```bash
socat -d -d pty,raw,echo=0,link=/tmp/ttyV0 pty,raw,echo=0,link=/tmp/ttyV1
```

Details and failure modes: [`docs/development.md`](docs/development.md).

## Tests

```bash
dotnet test
```

42 tests cover the analyser, HEX codec, activity timeline, settings persistence, the
serial service and the view wiring. On Linux the serial and scanner tests run against a
real pseudo-terminal, so RX, TX, framing and baud ranking are exercised without hardware;
the view tests use Avalonia's headless platform.

## Visual Studio Code

The repository ships a ready-to-use `.vscode` folder:

| File | Contents |
| --- | --- |
| `tasks.json` | `build` (default), `build solution`, `test` (default), `run`, `clean` |
| `launch.json` | `Avalonia Serial Manager` (F5, builds first) and a no-build variant |
| `settings.json` | Solution selection, hidden `bin`/`obj`, `DOTNET_ROOT` for the terminal |
| `extensions.json` | Recommends C# Dev Kit, C# and the Avalonia extension |

Open the folder (not the `.slnx` file) and press <kbd>F5</kbd>. If VS Code is installed as
a Flatpak, two overrides are needed once and a restart is required afterwards:

```bash
# expose a .NET SDK installed in ~/.dotnet
flatpak override --user --env=PATH=$HOME/.dotnet:/app/bin:/usr/bin com.visualstudio.code

# Flatpak grants only fallback-x11 by default, so a Wayland session leaves DISPLAY unset
# and Avalonia fails with "XOpenDisplay failed"
flatpak override --user --socket=x11 com.visualstudio.code
```

## Documentation

| Document | What it explains |
| --- | --- |
| [`docs/architecture.md`](docs/architecture.md) | Layers, threading model, RX/TX pipelines, scanner, design decisions |
| [`docs/components.md`](docs/components.md) | Every service, view model, model and control: responsibility and key API |
| [`docs/development.md`](docs/development.md) | Build, test, debug, headless verification, pseudo-terminal recipes |
| [`AGENTS.md`](AGENTS.md) | Conventions and invariants for contributors and coding agents |

## Repository layout

```text
AvaloniaSerialManager/
  Models/        settings, terminal entries, scan report, activity samples
  Services/      serial I/O, port catalog, analyser, scanner, timeline, logging, settings
  ViewModels/    shell, terminal and scanner view models (CommunityToolkit.Mvvm)
  Views/         window and user controls (code-behind: view concerns only)
  Controls/      ThroughputChart, a dependency-free custom control
  Styles/        shared control styles
  App.axaml      light and dark theme resources
tests/
  AvaloniaSerialManager.Tests/   xUnit + pseudo-terminal + headless view tests
docs/            architecture, components, development
.opencode/skills/  agent skills and helper scripts (pty simulator, headless capture)
```

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `Apertura di /dev/ttyUSB0 non riuscita. Permessi insufficienti.` | User not in `dialout`: `sudo usermod -aG dialout "$USER"`, then log out. |
| `Porta occupata` | Another program (or a previous crashed instance) holds the port. On Linux a pty can stay exclusively locked until the file descriptor is gone. |
| The port is missing from the list | Pseudo-terminals are not enumerated; type the path manually. On Linux check `/dev/serial/by-id`. |
| Garbled characters | Wrong baud rate, parity or data bits. Run **Analizza** on an idle port to get a suggestion. |
| Nothing arrives but the status says connected | The device may need DTR/RTS asserted; check the handshake and flow-control settings. |
| `XOpenDisplay failed` when launching from VS Code | Flatpak sandbox without X11 access — see the overrides above. |
| `You must install .NET to run this application` | SDK installed outside the default path: set `DOTNET_ROOT` (see [Run it](#run-it)). |

## License

MIT.
