# YAAT

Yet Another ATC Trainer — an instructor/RPO desktop client for VATSIM air traffic control training. It connects to the public YAAT server, **YAAT1**, which simulates the aircraft and feeds them to [CRC](https://vnas.vatsim.net/crc) (the VATSIM radar client).

Instructors and RPOs use YAAT to create training rooms, load scenarios, issue ATC commands, control weather, and manage simulated traffic while students work the scopes in CRC. YAAT1 is open to VATSIM controllers and students: install the client and connect, with no server to set up.

## Features

- **Cross-platform** — runs natively on Windows, macOS, and Linux
- **Training rooms** — create or join isolated rooms; multiple concurrent sessions supported
- **Scenario management** — load predefined traffic scenarios with automatic aircraft spawning
- **Command input** — text-based ATC commands with autocomplete, macros, and compound syntax
- **Ground view** — SkiaSharp-rendered airport surface map with taxi routing and context menus
- **Radar** — instructor radar display with video maps, range rings, and STARS, ERAM or EuroScope data blocks
- **Weather** — load ATCTrainer-compatible wind/weather profiles; wind affects aircraft physics
- **Full nav data** — VNAS protobuf nav data, FAA CIFP procedures (SIDs, STARs, approaches), and aircraft performance specs downloaded automatically
- **CRC integration** — CRC clients, and Tower Cab 3D, connect to the same server and see all simulated traffic
- **Rewind** — scrub back through a session and replay from any point

## Download

Pre-built installers and portable archives are published on the [Releases page](https://github.com/leftos/yaat/releases/latest). No terminal, Git, or .NET SDK required.

| Platform | Installer (recommended) | Portable |
|----------|-------------------------|----------|
| Windows  | `YaatClient-<ver>-win-Setup.exe` — auto-updates in the background | `YaatClient-<ver>-win-Portable.zip` |
| Linux    | `YaatClient-<ver>-linux.AppImage` | (the AppImage is itself portable) |
| macOS (Apple Silicon) | `YaatClient-<ver>-osx-arm64-Setup.pkg` | `YaatClient-<ver>-osx-arm64-Portable.zip` |
| macOS (Intel) | `YaatClient-<ver>-osx-x64-Setup.pkg` | `YaatClient-<ver>-osx-x64-Portable.zip` |

macOS builds require macOS 14 (Sonoma) or newer. Pick the package matching your Mac — the installer refuses the wrong architecture.

Flight strips are also available in any browser at [yaat1.leftos.dev/vstrips/](https://yaat1.leftos.dev/vstrips/) (no install — just open the URL).

**Just want to point CRC at YAAT?** The standalone [`yaat-crc-config`](tools/yaat-crc-config/README.md) tool (~200 KB single binary, no install) adds the YAAT environments to CRC's `DevEnvironments.json` for students who only want to observe a YAAT session. Download it from the [`crc-config-v*` releases](https://github.com/leftos/yaat/releases/tag/crc-config-v0.1.2).

Installers keep themselves up to date automatically. Portable archives unzip to a folder containing the executable and its native dependencies — drop the folder on a USB stick or locked-down machine and run it from there. They don't auto-update; grab the next release when you want it. On Linux the AppImage runs without install, so it doubles as the portable form. Either one connects to YAAT1, which is selected on first launch.

**NVIDIA GPU acceleration** (optional): speech runs on the CPU out of the box. With an NVIDIA card (driver 580 or newer, Windows or Linux x64), Settings › Speech › Device downloads a GPU runtime (~1.1 GB) for the default speech model, and Settings › Speech › Acceleration downloads a CUDA 13 runtime (~534 MB) that speeds up the language model and Whisper. Both download on demand so the installer stays small; see [INSTALL.md](INSTALL.md#speech-model-and-nvidia-gpu-acceleration-optional).

See the [Installation Guide](INSTALL.md) for step-by-step instructions. Contributors and anyone hosting their own server: the same guide covers [Building from source](INSTALL.md#building-from-source).

## Documentation

| Document | Audience | Content |
|----------|----------|---------|
| **[Installation Guide](INSTALL.md)** | New users | Download and install YAAT (building from source is for contributors and self-hosting) |
| **[Getting Started](GETTING_STARTED.md)** | First-time users | First connection, identity setup, loading your first scenario |
| **[User Guide](USER_GUIDE.md)** | Active users | Interface, views, scenarios, weather, settings, and workflows |
| **[Solo Training Guide](SOLO_TRAINING.md)** | Student controllers | Single-student workflow, pilot readbacks, workload pacing, Session Report, and solo-mode command differences |
| **[Command Reference](COMMANDS.md)** | Active users | Complete command reference — every verb, alias, and example |
| **[ARTCC Customization Guide](ARTCC_CUSTOMIZATION.md)** | ARTCC facility staff | What a facility's vNAS maps and config drive in YAAT, and the facility data files you can contribute |
| **[Contributing](CONTRIBUTING.md)** | Developers | Development setup, code style, and formatting |

### Project governance

| Document | Audience | Content |
|----------|----------|---------|
| **[Maintainers](MAINTAINERS.md)** | Contributors, reviewers | Who maintains YAAT, how the maintainer set evolves, GitHub admin access |
| **[Governance](GOVERNANCE.md)** | Contributors, reviewers | Decision-making, release cadence, breaking-change policy |
| **[Security](SECURITY.md)** | Security researchers | How to report a vulnerability privately, response SLA, scope |
| **[Code of Conduct](CODE_OF_CONDUCT.md)** | Everyone | Contributor Covenant v2.1 |

## Project Structure

```
src/Yaat.Client/    Avalonia desktop app (instructor/RPO UI)
  Models/           Observable data models (aircraft, terminal entries)
  Services/         SignalR client, command scheme, macros, nav data
  ViewModels/       MVVM view models (main, ground, scope (the Radar), settings)
  Views/            Avalonia AXAML views, SkiaSharp canvases

src/Yaat.ControllerAi/  Controller AI core (references no other project)

src/Yaat.Sim/       Shared simulation library (no UI dependencies)
  Commands/         Command parsing, dispatch, approach/departure handlers
  Data/             Nav data, CIFP, airport ground layouts, video maps
  Phases/           Clearance-gated flight phases (tower, approach, ground, pattern)
  Scenarios/        Aircraft initialization and spawning

tests/              Unit tests
```

## Tech Stack

- [.NET 10](https://dotnet.microsoft.com/) / C# with nullable reference types
- [Avalonia UI 12](https://avaloniaui.net/) — cross-platform desktop framework (Fluent, with Dark, Light and Match system themes)
- [SkiaSharp](https://github.com/mono/SkiaSharp) — 2D rendering for the ground view and the Radar
- [CommunityToolkit.Mvvm](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/) — MVVM source generators
- [ASP.NET SignalR Client](https://learn.microsoft.com/en-us/aspnet/core/signalr/) — real-time server communication
- [Google.Protobuf](https://protobuf.dev/) — VNAS nav data deserialization
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) — on-device speech recognition; runs rasr-parakeet v2, the default speech model
- [LM-Kit.NET](https://lm-kit.com/products/lm-kit-net/) — on-device language-model inference and the optional Whisper speech engine

## Acknowledgements

YAAT's default speech recognition runs the rasr-parakeet v2 model on [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0). rasr-parakeet v2 is built with Llama and used under the Llama 3.2 Community License; it derives from NVIDIA's Parakeet TDT 0.6B v2 (CC-BY-4.0).

Command interpretation and the optional Whisper speech engine are powered by [LM-Kit.NET](https://lm-kit.com/products/lm-kit-net/) (Community Edition). LM-Kit handles GGUF model loading, GPU backend selection (CUDA / Vulkan / Metal), and grammar-constrained text generation. See `NOTICE` for every third-party library and model.

Airline telephony data is derived from [OpenFlights](https://openflights.org/data.html), licensed under ODbL 1.0. See `NOTICE` and `src/Yaat.Sim/Speech/Data/LICENSE-OPENFLIGHTS.txt`.

## Support

YAAT is free and always will be. If it's useful to you and you'd like to support its development, you can [buy the dev a coffee on Ko-fi](https://ko-fi.com/leftos) — entirely optional, and much appreciated.

## License

[MIT](LICENSE)
