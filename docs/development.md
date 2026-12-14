# Development

Build, test, debug and verify the app. For the design itself see
[`architecture.md`](architecture.md).

## Prerequisites

- .NET SDK 10. `global.json` pins `10.0.405` with `rollForward: latestFeature`.
- Linux: `dialout` group membership for real devices; a pseudo-terminal is enough for
  tests and demos.
- Optional but handy: VS Code with C# Dev Kit, `socat`, `python3`.

If the SDK lives in `~/.dotnet` and is not on `PATH`:

```bash
export PATH="$HOME/.dotnet:$PATH"
export DOTNET_ROOT="$HOME/.dotnet"     # only needed by the app host / F5
```

## Build

```bash
dotnet build AvaloniaSerialManager/AvaloniaSerialManager.csproj   # app only
dotnet build AvaloniaSerialManager.slnx                           # app + tests
```

The build is expected to be warning-free. Treat a new warning as a defect: the project
uses nullable reference types and compiled bindings precisely so the compiler can help.

## Test

```bash
dotnet test
```

- Suite: 42 tests (analyser, HEX codec, timeline, settings, serial service, scanner, views).
- Linux serial tests allocate a real pseudo-terminal (`openpty`), so RX, TX, framing and
  baud ranking are exercised without hardware. They are skipped implicitly elsewhere.
- View tests run on `Avalonia.Headless`; they need `UseHeadless` but no display.

Filter a single area while iterating:

```bash
dotnet test --filter "FullyQualifiedName~TerminalViewTests"
```

## Run

```bash
dotnet run --project AvaloniaSerialManager/AvaloniaSerialManager.csproj
```

In VS Code press <kbd>F5</kbd> (the `build` task runs first) or use the no-build launch
configuration when the binary is already current. Flatpak sandboxes need two one-time
overrides — see [the README](../README.md#visual-studio-code).

## Debugging notes

- Avalonia has no live XAML hot reload on this stack: restart after view edits.
- `DispatcherTimer` ticks are the usual suspect when "nothing happens". In a headless
  harness they do not fire at all — drive the view model method directly or test the
  service.
- If the window opens but the terminal never updates, check that
  `MainWindowViewModel` raised the event on the UI thread (`Dispatcher.UIThread.Post`).

## Simulating a device

The simulator creates a pty and streams data into it. It prints the device path on the
first line of stdout; everything else goes to stderr.

```bash
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern json
# /dev/pts/3     <-- paste into the Port field
```

| Option | Meaning |
| --- | --- |
| `--pattern json\|csv\|nmea\|at\|binary\|none` | Built-in device behaviour |
| `--text "temp=21.5;hum=48"` | Emit this exact line instead of a pattern |
| `--interval-ms 250` | Delay between messages (default 250) |
| `--duration 30` | Stop after N seconds (default: until Ctrl+C) |
| `--echo` | Print what the app writes to stderr |
| `--loopback` | Send what the app writes back to the app |

Recipes:

```bash
# pure echo device: connect, send "HELLO", see it come back
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern none --loopback --echo

# slow AT device, useful for the scanner's activity chart
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern at --interval-ms 2000 --loopback

# fixed-size binary frame every 100 ms
python3 .opencode/skills/serial-io/scripts/pty_simulator.py --pattern binary --interval-ms 100
```

Without Python's `pty` module (or on Windows with com0com), `socat` creates a pair:

```bash
socat -d -d pty,raw,echo=0,link=/tmp/ttyV0 pty,raw,echo=0,link=/tmp/ttyV1
```

### Why the simulator sets raw mode

`pty.openpty` leaves the slave in canonical mode, where the kernel translates `\r\n` into
`\r\r\n` and applies echo. The simulator calls `tty.setraw(slave)` right after creating the
pair so the application sees exactly the bytes it wrote: framing, checksums and binary
payloads stay intact.

### Failure modes worth knowing

| Symptom | Explanation |
| --- | --- |
| `Device or resource busy` on a pty that "nobody uses" | `System.IO.Ports` sets `TIOCEXCL`; the flag survives a crashed process, so the pty stays locked until the kernel recycles it. Start a new pty. |
| `GetPortNames()` does not list the pty | Expected: pseudo-terminals are not enumerable. Type the path by hand. |
| Garbled data in the app | The simulator is in canonical mode (patched versions) or the wrong baud rate is selected. |
| Scanner cannot open the port | The terminal already holds it. Disconnect first — the scanner is a separate, exclusive reader. |

## Headless visual verification

For UI changes, render the real window and look at the PNG. Use `/tmp/opencode` so no
harness leaks into the repository.

```csharp
// /tmp/opencode/ShotApp/Program.cs
AppBuilder.Configure<AvaloniaSerialManager.App>()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .UseSkia()
    .SetupWithoutStarting();

var vm = new MainWindowViewModel();
var window = new MainWindow { DataContext = vm };
window.Show();
Dispatcher.UIThread.RunJobs();
window.CaptureRenderedFrame()!.Save("/tmp/opencode/shot-light.png");

Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
Dispatcher.UIThread.RunJobs();
window.CaptureRenderedFrame()!.Save("/tmp/opencode/shot-dark.png");
```

Project file:

```xml
<ItemGroup>
  <PackageReference Include="Avalonia.Headless" Version="12.2.1" />
  <PackageReference Include="Avalonia.Skia" Version="12.2.1" />
  <ProjectReference Include="…/AvaloniaSerialManager/AvaloniaSerialManager.csproj" />
</ItemGroup>
```

Check both themes: the app defines every brush twice, and a missing key shows up as a
transparent or black element only in one variant.

A screenshot proves layout, not behaviour. Add entries through the view model (or run the
pty simulator and connect) before trusting a "looks fine" verdict — a view that renders
perfectly can still throw on its first `CollectionChanged`.

## Adding a test

Pseudo-terminal integration test skeleton:

```csharp
using var pty = new PseudoTerminal();          // slave path + master handle
var service = new SerialPortService();
var settings = new SerialPortSettings { PortName = pty.SlavePath, BaudRate = 115200 };

await service.OpenAsync(settings);
pty.WriteFromMaster("hello\r\n"u8.ToArray());
// assert on the BytesReceived payload or on the view model entries
await service.CloseAsync();
```

For anything UI-related, prefer `HeadlessUnitTestSession` (see `TerminalViewTests.cs`) over
constructing controls on an arbitrary thread.

## Publishing

```bash
dotnet publish AvaloniaSerialManager/AvaloniaSerialManager.csproj -c Release -r linux-x64 --self-contained
dotnet publish AvaloniaSerialManager/AvaloniaSerialManager.csproj -c Release -r win-x64   --self-contained
dotnet publish AvaloniaSerialManager/AvaloniaSerialManager.csproj -c Release -r osx-arm64 --self-contained
```

The framework-dependent build is smaller but requires the runtime on the target machine;
in that case `DOTNET_ROOT` must point at the runtime when it is not installed system-wide.

## Conventions

- MVVM only. Code-behind handles view concerns (auto-scroll, initialization) and nothing
  else.
- `[ObservableProperty]` for state, `[RelayCommand]` for actions,
  `[NotifyPropertyChangedFor]` for derived values.
- Compiled bindings are on by default: every view and data template needs `x:DataType`.
- Never declare `InitializeComponent` by hand — the XAML compiler generates the field
  assignment, and a hand-written replacement leaves every `x:Name` field null.
- UI strings are Italian; code, comments and documentation are English.
- Theme brushes live in `App.axaml` under both `Light` and `Dark` and are consumed with
  `{DynamicResource …}`.
- No blocking serial I/O on the UI thread, ever.
- Tests and harnesses must not leave artifacts in the repository.
