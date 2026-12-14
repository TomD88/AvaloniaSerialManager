# AGENTS.md

Guidance for agents working on **Avalonia Serial Manager**.

## Project in one paragraph

Cross-platform desktop serial terminal and diagnostics tool. It connects to a serial
port (USB adapter, built-in UART or Linux pseudo-terminal), shows RX/TX traffic,
sends commands, plots live throughput, scans an unknown device to infer framing and
baud rate, and optionally logs the session to disk. Stack: .NET 10, Avalonia 12,
CommunityToolkit.Mvvm, System.IO.Ports. Tests: xUnit, with Linux pseudo-terminal
integration tests.

## Commands

```bash
# Build
dotnet build AvaloniaSerialManager/AvaloniaSerialManager.csproj

# Test (40+ tests; serial integration uses /dev/pts on Linux)
dotnet test

# Run
dotnet run --project AvaloniaSerialManager/AvaloniaSerialManager.csproj
```

The SDK is often installed in `~/.dotnet`. If `dotnet` is not on `PATH`, use:

```bash
export PATH="$HOME/.dotnet:$PATH"
DOTNET_ROOT="$HOME/.dotnet" ./AvaloniaSerialManager/bin/Debug/net10.0/AvaloniaSerialManager
```

`global.json` pins SDK `10.0.405` with `rollForward: latestFeature`. Do not downgrade
the target framework without checking the Avalonia version requirements.

VS Code is preconfigured in `.vscode`: `build` and `test` are the default build/test
tasks and F5 launches the app through `coreclr` with a `build` pre-launch task. Keep task
labels in sync if the commands above change.

## Documentation

User-facing documentation lives in `docs/` and must stay in sync with the code:

| File | Scope |
| --- | --- |
| `README.md` | Feature list, run/test instructions, troubleshooting |
| `docs/architecture.md` | Layers, threading, RX/TX pipelines, scanner, design decisions |
| `docs/components.md` | Per-type reference: services, models, view models, views, tests |
| `docs/development.md` | Build, test, debug, pty simulator, headless verification |

Update the relevant document whenever public behavior, commands or component contracts
change. Keep code, comments and documentation in English; UI strings stay Italian.

## Code exploration and token budget

- Use the `token-pilot` AST tools to explore symbols, signatures and file structure
  before falling back to a full `read`.
- Read a whole file only when you must edit large or unstructured blocks.

### Reporting token cost after an operation

Run `python3 .opencode/scripts/token-report.py` at the end of a work step and show its output
plus the `token-pilot` `session_analytics` figures. The script reads OpenCode's SQLite
database read-only (`~/.local/share/opencode/opencode.db`), reports the current turn, the
delta since the previous invocation and the savings attributed to `opencode-trim` through
its `opencode-trim-stats` RPC.

Attribution rules:

- `opencode-trim` numbers are exact (chars saved / 4) but only while the plugin instance
  was loaded with `tui.enabled`; after a hot config reload the counters can stay at zero
  until the background service is restarted.
- `token-pilot` exposes its own counters only through the MCP tools, never from the shell.
- DCP exposes no counters; quote the `compress` tool output when it actually runs.
- Never invent savings. If a counter reads zero, report zero and say why.

## Architecture and data flow

- `Services/SerialPortService` owns the `SerialPort`. One background read loop pushes
  `byte[]` chunks through `BytesReceived`. Connection state and errors are events too.
- `ViewModels/TerminalViewModel.HandleBytes` enqueues chunks into a
  `ConcurrentQueue<byte[]>`. A 75 ms `DispatcherTimer` drains the queue, decodes UTF-8
  incrementally, splits lines and updates the observable `Entries` collection.
- `MainWindowViewModel` wires service events to view models, persists settings, manages
  the auto-refresh timer and the log writer. Serial events are marshalled with
  `Dispatcher.UIThread.Post`.
- `ViewModels/ScannerViewModel` builds the current `SerialPortSettings` and delegates to
  `PortActivityScanner`. The scanner opens its own port and must not run while the
  terminal connection is open (`Scanner.IsConnectionOpen`).
- `Services/ActivityTimeline` converts cumulative byte counters into bounded,
  rate-per-second samples. The terminal samples every second (120 samples);
  the scanner samples every 250 ms during capture (and force-records the final point).
- `Controls/ThroughputChart` is a dependency-free custom `Control`. It draws grid,
  axis labels, RX area/line and optional TX line directly with `DrawingContext`.
  It repaints when the immutable `Samples` list is replaced.

## Conventions

- MVVM only. Code-behind is limited to view concerns (auto-scroll, initialization).
  Put logic in view models or services.
- Observable state uses `[ObservableProperty]`; commands use `[RelayCommand]`.
  Derived properties need `[NotifyPropertyChangedFor(nameof(...))]`.
- Compiled bindings are enabled by default (`AvaloniaUseCompiledBindingsByDefault`).
  Every view and data template needs `x:DataType`; use `x:CompileBindings="False"`
  only for intentionally untyped templates (for example enum display templates).
- UI strings are Italian; code, comments and documentation are English.
- Use file-scoped namespaces, nullable enabled, collection expressions (`[]`), records
  for immutable models and `sealed` classes by default.
- Theme resources live in `App.axaml` under both `Light` and `Dark` dictionaries.
  Always add new brushes to both dictionaries and reference them with
  `{DynamicResource ...}` so theme switching works at runtime.
- Do not block the UI thread on serial I/O. All reads/writes are async; closing a port
  must tolerate devices that disappeared.

## Serial port rules

- `System.IO.Ports` on Linux can open `/dev/pts/N`, but `SerialPort.GetPortNames()`
  does not list pseudo-terminals. Keep the manual port field editable.
- Permissions: the user normally needs membership in `dialout` (Linux). Surface a
  clear hint on `UnauthorizedAccessException` instead of only the raw exception.
- DTR/RTS may throw `PlatformNotSupportedException` (or `IOException` on unusual
  drivers). Treat modem-line failures as non-fatal.
- A device can be unplugged at any time: `Close`, `Dispose` and the read loop must
  swallow the resulting I/O errors; raise `ErrorOccurred` once and disconnect.
- Auto-refresh should stay silent and must not change a manually typed port.
- Logging is best effort: a failed log write must never break serial communication or
  crash the app.

## Chart rules

- Do not add a third-party chart package unless it explicitly supports the pinned
  Avalonia version. The custom control exists on purpose.
- Keep chart data immutable per update (`Samples = timeline.Samples.ToArray()`) so a
  single property change triggers a repaint.
- Rates are bytes per second; axes are auto-scaled to 1/2/5 × 10^n. Hide the TX line
  when TX is all zero, and show a "no traffic" placeholder when everything is zero.
- At most 240 points are rendered; subsample larger lists.

## Avalonia 12 pitfalls

- Compiled bindings are on by default; missing `x:DataType` breaks the build.
- `TextBox.Watermark` is now `PlaceholderText`.
- `Window.SystemDecorations` is now `WindowDecorations`.
- `GotFocusEventArgs` is now `FocusChangedEventArgs`.
- `Avalonia.Diagnostics` was removed; use `LogToTrace()`.
- Use `.WithInterFont()` in the `AppBuilder`.
- Use `Dispatcher.UIThread.Post` for events coming from serial threads.

## Testing and verification

- Run `dotnet test` before finishing. The pseudo-terminal tests are skipped implicitly
  on non-Linux platforms.
- For UI changes, render the real window headlessly and inspect the PNG. Recipe:
  reference the app project, add `Avalonia.Headless` + `Avalonia.Skia`, call
  `UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })`,
  show the window, `Dispatcher.UIThread.RunJobs()`, then `CaptureRenderedFrame()!.Save(path)`.
  Check both light and dark themes.
- Headless has no running dispatcher loop: `DispatcherTimer` ticks do not fire. Drive
  view-model samplers explicitly (reflection in a throwaway harness) or test the
  underlying service instead.
- End-to-end serial checks without hardware: allocate a pseudo-terminal (see
  `.opencode/skills/serial-io`), open it through the view model and feed bytes from the
  master side. Do not run the scanner while the terminal holds the port.
- Do not leave test artifacts or the headless harness in the repository; use
  `/tmp/opencode`.

## Definition of done

1. `dotnet build` has zero warnings.
2. `dotnet test` passes.
3. UI changes verified visually in light and dark themes.
4. New behavior is covered by a unit test or a pseudo-terminal integration test.
5. README/AGENTS updated when public behavior or commands change.
