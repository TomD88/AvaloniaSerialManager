---
name: avalonia-desktop
description: Build, run, test and visually verify the Avalonia Serial Manager desktop app, including headless PNG screenshots of real windows and theme checks.
---

# Avalonia desktop workflow

Use this skill when changing XAML, styles, view models or controls in this repository.

## Build, test, run

```bash
export PATH="$HOME/.dotnet:$PATH"   # if dotnet is not installed system-wide
dotnet build AvaloniaSerialManager/AvaloniaSerialManager.csproj
dotnet test
dotnet run --project AvaloniaSerialManager/AvaloniaSerialManager.csproj
```

Running the compiled binary directly needs the runtime location:

```bash
DOTNET_ROOT="$HOME/.dotnet" ./AvaloniaSerialManager/bin/Debug/net10.0/AvaloniaSerialManager
```

The app runs on the user's desktop session (`DISPLAY=:1`, `WAYLAND_DISPLAY=wayland-1`
in the current environment). Do not kill it with `pkill -f <path>`: the pattern also
matches the shell running the command. Use `ps -eo pid,args | grep '[/]AvaloniaSerialManager$'`
to find it.

## Verify a UI change without manual clicking

Create a throwaway harness under `/tmp/opencode`:

```bash
mkdir -p /tmp/opencode/ShotApp
```

`ShotApp.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="/absolute/path/to/AvaloniaSerialManager/AvaloniaSerialManager.csproj" />
    <PackageReference Include="Avalonia.Headless" Version="12.2.1" />
    <PackageReference Include="Avalonia.Skia" Version="12.2.1" />
  </ItemGroup>
</Project>
```

`Program.cs` skeleton:

```csharp
AppBuilder.Configure<AvaloniaSerialManager.App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

var vm = new MainWindowViewModel();
// populate vm with representative state if needed
var window = new MainWindow { DataContext = vm };
window.Show();
Dispatcher.UIThread.RunJobs();
window.CaptureRenderedFrame()!.Save("/tmp/opencode/shot-light.png");

vm.ToggleThemeCommand.Execute(null);
Dispatcher.UIThread.RunJobs();
window.CaptureRenderedFrame()!.Save("/tmp/opencode/shot-dark.png");

vm.Dispose();
Environment.Exit(0);
```

Notes:

- Reference `AvaloniaSerialManager.ViewModels` and `AvaloniaSerialManager.Views`.
- Set `vm.AutoRefreshPorts = false` and insert fake `SerialPortInfo` entries to keep
  screenshots deterministic.
- If you set `Terminal.IsConnected = true`, the view model resets chart samples;
  assign `vm.Terminal.Samples` afterwards.
- `DispatcherTimer` does not tick without a running dispatcher loop. Drive private
  samplers via reflection only in the harness, never in production code.
- The window can be resized (`window.Height = 1100`) to capture long pages.
- Read the PNG back and inspect it; do not assume XAML is correct because it compiles.

## XAML checklist

- `x:DataType` on every view and `DataTemplate`.
- New theme brushes in both `Light` and `Dark` dictionaries in `App.axaml`.
- Prefer `{DynamicResource}` for theme-aware values.
- Prefer `Classes="..."` styles in `Styles/AppStyles.axaml` over inline styling.
- Use `PlaceholderText` (not `Watermark`) in Avalonia 12.
- Bind commands with `{Binding SomeCommand}`; async commands are generated with
  `ExecuteAsync`.
