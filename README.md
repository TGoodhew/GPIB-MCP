# GPIB-MCP

An [MCP](https://modelcontextprotocol.io) (Model Context Protocol) server that
connects Claude — or any MCP client — directly to your test-and-measurement
instruments over **GPIB, USB-TMC, LXI/TCPIP, and serial**, using the **NI-VISA**
and **NI-488.2** .NET libraries.

It speaks JSON-RPC 2.0 over stdio (default) or Streamable HTTP, and exposes a set of
tools the model can call to discover instruments and exchange SCPI / IEEE-488.2 commands with them.

| | |
|---|---|
| **Language / runtime** | C#, .NET Framework 4.7.2 |
| **Platform** | `x86` — see [Why x86?](#why-x86) |
| **Primary path** | NI-VISA (`Ivi.Visa` + `NationalInstruments.Visa`) — works across every bus |
| **Native path** | NI-488.2 (`NationalInstruments.NI4882`) — address GPIB board/primary/secondary directly |
| **Transports** | JSON-RPC 2.0 over newline-delimited stdio (default) or Streamable HTTP |
| **License** | [MIT](LICENSE) |

---

## Contents

- [Features](#features)
- [Prerequisites](#prerequisites)
- [Install](#install)
  - [1. Clone the repository](#1-clone-the-repository)
  - [2. Point the project at your NI assemblies](#2-point-the-project-at-your-ni-assemblies)
  - [3. Build](#3-build)
  - [4. Verify the build](#4-verify-the-build)
- [Configure an MCP client](#configure-an-mcp-client)
  - [Claude Desktop](#claude-desktop)
  - [VS Code, Cursor, Windsurf](#vs-code-cursor-windsurf)
  - [Other MCP clients](#other-mcp-clients)
- [Usage](#usage)
  - [Tool reference](#tool-reference)
  - [Free-running instruments and read termination](#free-running-instruments-and-read-termination)
  - [Typical workflow](#typical-workflow)
  - [Error reporting](#error-reporting)
  - [Discovery and bus extenders (HP 37204A)](#discovery-and-bus-extenders-hp-37204a)
  - [Instrument command database](#instrument-command-database)
  - [Screen capture (plot & print)](#screen-capture-plot--print)
  - [Waiting for operations to complete (SRQ)](#waiting-for-operations-to-complete-srq)
  - [Manual test from a terminal](#manual-test-from-a-terminal)
- [Logging](#logging)
- [MCP transports (stdio & HTTP)](#mcp-transports-stdio--http)
- [Your own manual library](#your-own-manual-library)
- [Protocol revisions](#protocol-revisions)
- [Long-running calls: progress and tasks](#long-running-calls-progress-and-tasks)
- [Structured results](#structured-results)
- [GPIB backends](#gpib-backends)
- [Why x86?](#why-x86)
- [Project layout](#project-layout)
- [Troubleshooting](#troubleshooting)
- [Extending](#extending)
- [License](#license)

---

## Features

- **Auto-discovery** of every connected VISA resource (GPIB, USB-TMC, TCPIP/LXI, serial).
- **Message-based I/O**: query (write + read), write-only, read, and device-clear.
- **Cached sessions** — an instrument stays open, addressed, and configured across
  multiple tool calls until you explicitly close it.
- **Native NI-488.2 path** to address a GPIB instrument by board / primary / secondary
  without needing a VISA resource alias.
- **User-extensible instrument command database** — tell Claude which model sits at an
  address and it looks up the command reference, confirms identity, and drives it.
- **Screen capture — plot or print** — grab an instrument's actual screen (graticule, trace,
  markers, annotation) as an HP-GL **plot** (vector plotter emulation) or an HP **PCL print**
  (raster printer hardcopy), and show it inline in the chat — in full colour in Claude Desktop, or as an SVG
  in other clients — with a PNG saved to disk.
  Rendering is a standalone, reusable [`Hpgl.Rendering`](src/Hpgl.Rendering/) library (HP-GL/2 **and**
  PCL).
- **SRQ-based operation completion** — wait for an operation to *truly* finish via the bus
  service-request event (data-driven from the model's `statusModel`), instead of guessing with
  a fixed timeout.
- **Reads your own manuals** — point `GPIB_MCP_MANUALS` at a folder of instrument manuals and the server
  can search them when the command database falls short, returning the passage with the file and page to
  cite. PDFs work with nothing else installed, and [ManualForge](#working-alongside-manualforge) adds its OCR text when it's there.
- **Measurements come back as data, not prose** — the query, sweep and setting tools declare an
  `outputSchema` and return `structuredContent`, so a reading arrives as a number and a unit (the unit
  taken from the database's audited tokens, never guessed off the wire).
- **Progress and task handles for the slow calls** — a capture or a sweep reports its milestones as
  `notifications/progress`, and a client that supports the `io.modelcontextprotocol/tasks` extension can
  take a task handle and poll instead of blocking for 7–24 s.
- **Single, self-contained executable** — no external MCP SDK dependency; protocol
  handling is implemented directly so it runs cleanly on .NET Framework. It implements MCP
  **2026-07-28** and still speaks `2025-06-18`, `2025-03-26` and `2024-11-05`, deciding per
  request which revision to answer in — so a modern client gets the modern shape without
  anything changing for the clients you already use.

## Prerequisites

You need the following installed on a **Windows** machine:

1. **NI-VISA** runtime, including the **VISA.NET** components
   (provides `Ivi.Visa.dll` and `NationalInstruments.Visa.dll`).
   Download: <https://www.ni.com/en/support/downloads/drivers/download.ni-visa.html>
2. **NI-488.2** driver, including its **.NET** support
   (provides `NationalInstruments.NI4882.dll` and `NationalInstruments.Common.dll`).
   Download: <https://www.ni.com/en/support/downloads/drivers/download.ni-488-2.html>
3. A way to build a .NET Framework 4.7.2 project, **either**:
   - **Visual Studio 2019+** with the *.NET desktop development* workload, **or**
   - the **.NET SDK** (`dotnet` CLI) — the project pulls in
     `Microsoft.NETFramework.ReferenceAssemblies` so the SDK can target net472
     without a full Visual Studio install.

> The NI drivers must be installed regardless of how you build, because the server
> calls into the live NI runtime to talk to hardware.

## Install

### Install with Setup — recommended

If you just want to *run* the server (not develop it), download **`GpibMcp-Setup-<version>.exe`** from the
[latest release](https://github.com/TGoodhew/GPIB-MCP/releases/latest) and run it. It installs for you alone,
into `%LOCALAPPDATA%\Programs\GpibMcp`, so Windows doesn't ask for administrator rights.

**First, install NI's drivers:** [NI-VISA](https://www.ni.com/en/support/downloads/drivers/download.ni-visa.html)
and [NI-488.2](https://www.ni.com/en/support/downloads/drivers/download.ni-488-2.html), each **with .NET
support**. Setup doesn't install them. They need administrator rights and usually a restart, they come under
NI's licence, and the right NI-488.2 depends on your GPIB interface. Setup checks for them before it installs
anything. If one is missing, or **older than the version this release was built against**, it stops, names what
to install, and offers to open NI's download pages. Having NI installed isn't always enough: the server binds
to the NI version it was built with, or a newer one.

From 1.3.3 the installer, its uninstaller and GPIB MCP's own programs are signed by **The Schnauzer Group
LLC**. Windows may still say "Windows protected your PC" while the certificate builds its reputation with
SmartScreen. Check the publisher it shows, then choose **More info** and **Run anyway**.

Setup asks:

1. **Connect GPIB MCP to the AI apps on this PC.** On by default. It registers the server, as `gpib`, with each
   app it finds: Claude Desktop (including the Microsoft Store build), Claude Code, VS Code, VS Code Insiders,
   Visual Studio, Cursor, Windsurf, Gemini CLI, OpenAI Codex CLI, LM Studio and Continue. It changes only that one
   entry in each app's settings, and copies a settings file aside (`*.before-gpib-mcp.bak`) before it first changes
   it. If Claude Desktop already runs GPIB MCP as an extension (`.mcpb`), it's left alone, because two servers
   would contend for the GPIB bus. Restart each app afterwards to pick it up.
2. **Your manuals: which folder holds your instrument manuals.** See
   [Your own manual library](#your-own-manual-library). If ManualForge is installed, its library is filled in,
   so the two search the same manuals and GPIB MCP can use ManualForge's index. Otherwise the box starts empty.
   **Leave it blank if you don't keep a folder of manuals:** GPIB MCP works without one, it just can't look up
   a command its database doesn't have.

A silent install takes the same answers on the command line. Leave out `/MANUALS` to use ManualForge's
library if it's installed, or no folder if it isn't:

```powershell
GpibMcp-Setup-<version>.exe /VERYSILENT /TASKS="mcp" /MANUALS="D:\Manuals"
```

**Upgrading** is running a newer Setup. It stops any running server first, names the app that started each
one, and the apps start the new one when they next need it.

**Uninstalling** (Settings → Apps → GPIB MCP) undoes what Setup did. It takes out the registrations it made, and
puts back any `gpib` entry it replaced. It removes the `GPIB_MCP_MANUALS` variable if it set it. It asks before
deleting `%LOCALAPPDATA%\GpibMcp`, which holds your instrument database edits, which instrument is at which
address, logs and past captures. Saved capture images in `Pictures\GpibMcp Captures` are never touched.

The installed program does both jobs itself, so you can run them from a terminal:

```powershell
& "$env:LOCALAPPDATA\Programs\GpibMcp\GpibMcp.exe" check                  # are NI's drivers here, and new enough?
& "$env:LOCALAPPDATA\Programs\GpibMcp\GpibMcp.exe" setup mcp --list       # where is it registered?
& "$env:LOCALAPPDATA\Programs\GpibMcp\GpibMcp.exe" setup mcp              # register again (e.g. after installing an app)
& "$env:LOCALAPPDATA\Programs\GpibMcp\GpibMcp.exe" setup mcp --remove     # undo it
```

#### Other ways to install

A PowerShell script downloads the latest release zip and unzips it to the same folder. It can register with
VS Code, Cursor and Windsurf. It doesn't check for NI and it doesn't uninstall.

```powershell
irm https://raw.githubusercontent.com/TGoodhew/GPIB-MCP/main/packaging/Install-GpibMcp.ps1 | iex
```

Or download `GpibMcp-<version>-win-x86.zip` from the
[Releases](https://github.com/TGoodhew/GPIB-MCP/releases) page, unzip it yourself, and configure your client
(see [Configure an MCP client](#configure-an-mcp-client)). Claude Desktop users can instead open
`GpibMcp-<version>.mcpb` from the same page.

To **build from source** instead, follow the steps below.

### 1. Clone the repository

```bash
git clone https://github.com/TGoodhew/GPIB-MCP.git
cd GPIB-MCP
```

### 2. Point the project at your NI assemblies

The project references four NI driver assemblies by path. Because NI installs them
to versioned folders that differ between machines and driver releases, **verify the
`HintPath` for each reference** in
[`src/GpibMcp.NiVisa/GpibMcp.NiVisa.csproj`](src/GpibMcp.NiVisa/GpibMcp.NiVisa.csproj) and adjust if
needed. `NationalInstruments.Visa`, whose folder changes with every NI-VISA release, is found automatically.

| Reference | Typical location |
|-----------|------------------|
| `Ivi.Visa` | `C:\Program Files (x86)\IVI Foundation\VISA\Microsoft.NET\Framework32\v4.0.30319\VISA.NET Shared Components <ver>\Ivi.Visa.dll` |
| `NationalInstruments.Visa` | `C:\Program Files (x86)\IVI Foundation\VISA\Microsoft.NET\Framework32\v4.0.30319\NI VISA.NET <ver>\NationalInstruments.Visa.dll` — **found automatically**, whatever `<ver>` is installed; if NI VISA.NET lives elsewhere, build with `-p:NiVisaNetDir=<folder holding the "NI VISA.NET x.y" folders>` |
| `NationalInstruments.Common` | `C:\Program Files (x86)\National Instruments\Measurement Studio\DotNET\v4.0\AnyCPU\NationalInstruments.Common <ver>\NationalInstruments.Common.dll` |
| `NationalInstruments.NI4882` | `C:\Program Files (x86)\National Instruments\MeasurementStudioVS2012\DotNET\Assemblies\Current\NationalInstruments.NI4882.dll` |

To find the exact paths on your machine (PowerShell):

```powershell
Get-ChildItem "C:\Program Files (x86)\IVI Foundation\VISA\Microsoft.NET" -Recurse `
  -Include Ivi.Visa.dll, NationalInstruments.Visa.dll | Select-Object FullName
Get-ChildItem "C:\Program Files (x86)\National Instruments" -Recurse `
  -Include NationalInstruments.NI4882.dll, NationalInstruments.Common.dll | Select-Object FullName
```

> These assemblies are typically also registered in the GAC, so in many cases the
> build resolves them even if a `HintPath` is slightly off — but setting the paths
> correctly is the reliable option.

### 3. Build

Build the **solution** (not just the exe project): the GPIB backend (`GpibMcp.NiVisa`) is a separate
assembly that the solution build deploys next to the server exe, so the exe can load it at runtime.

With the **.NET SDK**:

```bash
dotnet build GPIB-MCP.sln -c Release -p:Platform=x86
```

Or with **MSBuild** (from a *Developer Command Prompt* / *Developer PowerShell*):

```powershell
msbuild GPIB-MCP.sln /p:Configuration=Release /p:Platform=x86
```

The resulting executable is:

```
src\GpibMcp\bin\x86\Release\net472\GpibMcp.exe
```

…with `GpibMcp.Core.dll` and `GpibMcp.NiVisa.dll` (the default NI backend) deployed alongside it.

### 4. Verify the build

A clean build should report **0 warnings, 0 errors**.

**Run the unit tests** (no hardware required — they exercise the protocol layer,
tool handlers, and helpers against an in-memory fake instrument manager):

```bash
dotnet test tests/GpibMcp.Tests/GpibMcp.Tests.csproj -c Release
```

All tests should pass. The suite runs in a 32-bit host (configured via
`tests/GpibMcp.Tests/test.runsettings`) to match the x86 server assembly.

Then confirm the server actually starts and speaks the protocol by driving it
directly — again, no instruments or MCP client required.

**a. Confirm the executable was produced:**

```powershell
Test-Path src\GpibMcp\bin\x86\Release\net472\GpibMcp.exe   # -> True
```

**b. Run a protocol smoke test** (PowerShell). This sends `initialize` and `tools/list`
and prints the server's responses; `2>$null` discards the stderr log so you see only the
JSON-RPC traffic on stdout:

```powershell
$exe = "src\GpibMcp\bin\x86\Release\net472\GpibMcp.exe"
@(
  '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}'
  '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
) -join "`n" | & $exe 2>$null
```

Expected: two JSON lines — an `initialize` result advertising `serverInfo`, followed by
a `tools/list` result listing the available tools (see the [Tool reference](#tool-reference)).
If you get those, the build is good.

**c. Exercise real hardware** (optional, requires connected instruments) — list resources
and read an instrument's identity:

```powershell
$exe = "src\GpibMcp\bin\x86\Release\net472\GpibMcp.exe"
@(
  '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}'
  '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"visa_list_resources","arguments":{}}}'
) -join "`n" | & $exe 2>$null
```

To see the server's internal trace while testing, raise the log level (see [Logging](#logging)):

```powershell
$env:GPIB_MCP_LOG_LEVEL = "Debug"   # then re-run; logs appear on stderr
```

## Configure an MCP client

### Claude Desktop

**One-click (recommended):** download **`GpibMcp-<version>.mcpb`** from the
[Releases](https://github.com/TGoodhew/GPIB-MCP/releases) page and open it in Claude Desktop — *Settings →
Extensions* (or drag it onto the window). It's a Claude Desktop Extension ([MCP Bundle](https://github.com/modelcontextprotocol/mcpb))
that bundles the server and installs in one click, no config-file editing. NI-VISA / NI-488.2 must still be
installed (#67).

**Manual:** add a `gpib` server entry to Claude Desktop's `claude_desktop_config.json`. Use the
**absolute path** to `GpibMcp.exe` on your machine, with **escaped backslashes**:

```json
{
  "mcpServers": {
    "gpib": {
      "command": "C:\\path\\to\\GPIB-MCP\\src\\GpibMcp\\bin\\x86\\Release\\net472\\GpibMcp.exe",
      "env": { "GPIB_MCP_LOG_LEVEL": "Info" }
    }
  }
}
```

If the file already has content (e.g. a `preferences` block), **merge** the `mcpServers`
key into the existing JSON rather than replacing the file.

#### Where the config file lives

The location depends on **how Claude Desktop was installed** — this matters on Windows:

| Install type | Config path |
|--------------|-------------|
| **Standard installer** (downloaded `.exe`) | `%APPDATA%\Claude\claude_desktop_config.json` |
| **Microsoft Store / MSIX package** (current builds) | `%LOCALAPPDATA%\Claude-Data\<package>\claude_desktop_config.json` |
| **Microsoft Store / MSIX package** (older builds) | `%LOCALAPPDATA%\Packages\<package>\LocalCache\Roaming\Claude\claude_desktop_config.json` |

`<package>` is the Store package's family name: `Claude_pzs8sxrjxfjjc` (lower case under `Claude-Data`) or
`AnthropicPBC.Claude_fnn82j28hfe8t`. Setting `CLAUDE_USER_DATA_DIR` overrides the folder.

The Store/MSIX build does *not* read the standard `%APPDATA%\Claude` path, so editing
that file has no effect. When a current Store build updates, it moves its data to
`%LOCALAPPDATA%\Claude-Data\<package>` and leaves a `.user-data-left.<package>` marker in the old
`LocalCache\Roaming\Claude` folder. From then on it no longer reads the config left there. Anthropic
doesn't document any of this ([anthropics/claude-code#26073](https://github.com/anthropics/claude-code/issues/26073),
[#175](https://github.com/TGoodhew/GPIB-MCP/issues/175)).

The installer and `GpibMcp.exe setup mcp` find the right file themselves. They use the running Claude
Desktop's `--user-data-dir`, then `CLAUDE_USER_DATA_DIR`, then `Claude-Data` (if it exists or the marker
says the data moved), then the old folder. If an earlier version registered GPIB MCP in the old file,
installing again moves it. Find the real path for the packaged build by hand with:

```powershell
# The folder Claude Desktop is actually using is its --user-data-dir:
(Get-CimInstance Win32_Process -Filter "Name='claude.exe'").CommandLine |
    Select-String -Pattern '--user-data-dir=(?:"([^"]+)"|(\S+))' | Select-Object -First 1 |
    ForEach-Object { $g = $_.Matches[0].Groups; if ($g[1].Success) { $g[1].Value } else { $g[2].Value } }

# Otherwise: Claude-Data if it exists, else the package's LocalCache
Get-ChildItem "$env:LOCALAPPDATA\Claude-Data\*claude_*\claude_desktop_config.json",
    "$env:LOCALAPPDATA\Packages\*Claude_*\LocalCache\Roaming\Claude\claude_desktop_config.json" -ErrorAction SilentlyContinue
```

If you are unsure which build you have, check for a running process: a packaged install
runs from `C:\Program Files\WindowsApps\Claude_...` (or `AnthropicPBC.Claude_...`).

#### Apply the change

Claude Desktop only re-reads the config on a **full restart**: quit it from the system
tray (right-click → Quit — closing the window is not enough), then relaunch. The `gpib`
tools then appear and you can ask things like
*"List my instruments, then identify the one at GPIB0::9."*

### VS Code, Cursor, Windsurf

All three run the same local stdio `GpibMcp.exe`. Easiest is to let the installer wire them up (it writes
the correct absolute path and backs up any existing config first):

```powershell
iwr https://raw.githubusercontent.com/TGoodhew/GPIB-MCP/main/packaging/Install-GpibMcp.ps1 -OutFile Install-GpibMcp.ps1
./Install-GpibMcp.ps1 -Client all        # or: vscode | cursor | windsurf
```

To configure manually, point each client's MCP config at your `GpibMcp.exe`. **Note:** VS Code and Cursor do
**not** expand `${env:…}` environment variables in `command`, so use a literal path (VS Code also accepts the
predefined `${userHome}`):

- **VS Code** — user `mcp.json` (Command Palette → *MCP: Open User Configuration*) or workspace `.vscode/mcp.json`:
  ```json
  { "servers": { "gpib": { "type": "stdio", "command": "${userHome}\\AppData\\Local\\Programs\\GpibMcp\\GpibMcp.exe", "args": [] } } }
  ```
- **Cursor** — `~/.cursor/mcp.json` (use your real absolute path):
  ```json
  { "mcpServers": { "gpib": { "command": "C:\\Users\\<you>\\AppData\\Local\\Programs\\GpibMcp\\GpibMcp.exe", "args": [] } } }
  ```
- **Windsurf** — `%USERPROFILE%\.codeium\windsurf\mcp_config.json` (same `mcpServers` shape as Cursor).

### Other MCP clients

Any client that launches a stdio MCP server works the same way: run
`GpibMcp.exe` as the server command. The server reads JSON-RPC requests on stdin and
writes responses on stdout (one JSON object per line); all diagnostics go to stderr.

## Usage

The server is **self-describing**: the `initialize` response carries an `instructions` summary the
client loads up front, and the `gpib_overview` tool returns a detailed, structured rundown on demand.
So you can simply ask *"What can the GPIB tool do?"* and get an accurate answer (capability areas,
example asks, and the live tool/model/command counts) rather than a guess assembled from individual
tool blurbs.

### Tool reference

| Tool | Required args | Optional args | Purpose |
|------|---------------|---------------|---------|
| `gpib_overview` | — | — | Describe what the server can do in detail — capability areas, example asks, and the full tool list. Answers *"what can the GPIB tool do?"* |
| `visa_list_resources` | — | `filter` | Discover connected VISA resources |
| `gpib_batch` | `steps` | `sweep`, `on_error`, `preview`, `confirm`, `time_budget_s` | Run a whole multi-step / swept measurement in **one call**: a compact `sweep` (`var`, `from`/`to`/`step`\|`count`) + ordered per-point ops (`set`/`write`/`query`+`as`/`complete`/`wait`, with `{{var}}`/`{{capture}}` interpolation across instruments). The server runs every point and returns one table `{ran, columns, rows, errors}` plus a ready-to-show `summary` line and markdown `table`. Collapses a ~200-call sweep into a single call. `preview:true` reports the plan size without touching the bus; a **large** plan (> ~50 GPIB ops) returns `needs_confirm` with a preview and runs nothing until re-called with `confirm:true`. A batch runs for at most `time_budget_s` (default 25 s, max 55 s), so it returns before the client gives up on the call (about 30 s on Claude Desktop, 60 s over a link to a computer). If it stops early, it returns the completed rows plus a `stopped` block whose `continue_sweep` runs exactly the remaining points |
| `visa_query` | `resource`, `command` | `timeout_ms`, `read_bytes` | Write a command and read the response (e.g. `*IDN?`) |
| `visa_write` | `resource`, `command` | `timeout_ms` | Write a command with no response (e.g. `*RST`, `OUTP ON`) |
| `visa_write_raw` | `resource`, `data` | `chunk_bytes`, `settle_ms`, `timeout_ms`, `debug` | Write **raw bytes verbatim** (no terminator, no encoding) — `data` is base64. For control-byte-bearing payloads a text boundary would strip (HP-GL with ETX `0x03` label terminators, binary PCL). Pair with `instrument_capture_screen`'s `return_hpgl_base64` to forward a captured plot/print to a plotter/printer byte-for-byte. The send is **paced in bounded chunks** server-side (default 256 B; `timeout_ms` is **per-chunk**) so a large plot doesn't overrun/time out a slow plotter/printer |
| `visa_query_binary` | `resource`, `command` | `timeout_ms`, `first_reply_timeout_ms`, `time_budget_s`, `block_format` (`ieee488.2`\|`raw`), `save_path`, `save_dir` | Query whose reply is **binary** (e.g. `:HCOP:SDUM:DATA? GIF`): read as bytes, never text. The header is parsed and exactly the declared length is read over as many reads as it takes, with nothing left on the instrument. A few stray bytes after the block, such as the `0;` a Rigol DS1000Z adds after its screen image, are discarded and noted in the command history; more than that is reported as a wrong declared length. Nothing is read after the instrument ends its message. An instrument that rejects the query never answers, so a read that doesn't start in time fails quickly with the instrument's own error if its model is assigned, and the whole call stops at `time_budget_s` (25 s by default, 55 at most). The bytes are saved to a file, and the result gives the path, byte count, type from the first bytes (GIF/PNG/BMP/JPEG/WMF/EMF), SHA-256 and first bytes. An image also comes back as PNG content, saved beside the original, and Claude Desktop shows it in the screen view. `visa_query` points here when a reply is binary |
| `visa_read` | `resource` | `timeout_ms`, `read_bytes` | Read a pending response |
| `visa_identify` | `resource` | `read_bytes` | Convenience `*IDN?` query |
| `visa_clear` | `resource` | — | IEEE 488.2 device clear (clears I/O buffers). **Caution:** on HP 8560-series analyzers a device clear also **presets** the instrument. On a LAN (`TCPIP`) instrument whose clear fails, the server closes the link and opens a new one, and says so |
| `visa_list_open` | — | — | List sessions this server holds open |
| `visa_close` | `resource` | `return_to_local` | Close a held-open session. By default it first returns the instrument to local, so its front panel works again (`return_to_local:false` leaves it in remote) |
| `visa_local` | `resource` | `close_session` | Return an instrument to **local** control so its front panel works again: GPIB Go To Local, or the LAN (VXI-11/HiSLIP) or USB-TMC equivalent. Not a device clear, so its settings are untouched. Says so plainly if the interface has no remote/local control (e.g. serial) |
| `visa_command_history` | `resource` | `max` | Show the recent command chain sent to / received from an instrument |
| `visa_last_error` | — | `resource` | Return the exact, verbatim details (codes + text) of the most recent GPIB/VISA failure |
| `visa_serial_poll` | `resource` | — | Serial-poll the instrument; return the status byte (decimal + hex) and the named bits set |
| `visa_wait_srq` | `resource` | `timeout_ms` | Block until the instrument asserts SRQ, or the backstop timeout expires |
| `instrument_wait_complete` | `resource`, `operation` | `timeout_ms`, `status_model`, `confirm` | The **WAIT** step of the arm → wait → read contract: wait for an operation to truly complete via SRQ (data-driven; no fixed-timeout guess) before reading. If the model's `statusModel` is missing, pass `status_model` to define-and-persist it (proposes first; writes on `confirm=true`, then waits) |
| `gpib488_query` | `primary_address`, `command` | `board`, `secondary_address` | Native NI-488.2 query by board / primary / secondary |
| `instrument_list_models` | — | — | List models in the command database ("what instruments do you know about?") |
| `instrument_reference` | `model` | `command`, `search`, `category` | Browse a model's commands, or (with `command=`) get a read/write **recipe**: `read.send` is the exact query string; `write` gives the template + whether to append a suffix token (→ use `resolve_setting`) or send a bare number. Model-level output also carries a `triggering` **arm → wait → read** contract for swept/triggered measurements |
| `resolve_setting` | `model`, `command`, `value` | `unit` | Map a human value+unit (e.g. 1 GHz) to the exact wire string to send, converting to a token the box accepts (→ `FR 1000 MZ`); see [unit tokens](docs/instrument-unit-tokens.md) |
| `instrument_identify` | `resource` | `read_bytes` | Query identity and match against the database |
| `set_termination` | — (`model` or `resource`) | `read_terminator`, `write_terminator`, `max_read_bytes`, `confirm` | Set a model's read/write terminators and an optional bounded read for free-running instruments (persists on `confirm=true`) |
| `assign_instrument` | `resource`, `model` | `confirm`, `verify` | Record that a model sits at a resource (persists on `confirm=true`) |
| `list_assignments` | — | — | List recorded resource→model assignments |
| `unassign_instrument` | `resource` | `confirm` | Remove an assignment (on `confirm=true`) |
| `instrument_db_save` | `definition` | `confirm` | Add/update a model definition (on `confirm=true`) |
| `instrument_db_refresh` | `model` | `confirm` | Reset a model's user copy to the bundled definition, backing up to `*.bak` (on `confirm=true`) |
| `instrument_capture_screen` | `resource` | `model`, `format` (`plot`\|`print`; `image`\|`file` for SCPI dumps), `invert`, `width`, `height`, `background`, `return_hpgl`, `return_hpgl_base64`, `inline_svg`, `fidelity` (`high`\|`low`), `save_dir`, `save_path`, `debug`, `timeout_ms` | Capture the instrument's screen — HP-GL `plot` (vector), PCL `print` (raster), or a direct SCPI image dump (`scpi_block` boxes, e.g. the E4406A's GIF); in Claude Desktop the screen view shows it in full colour under the call, otherwise it returns an SVG to show inline; it saves a PNG to Pictures (and the instrument's own file beside it). For SCPI dumps, `format:image` returns just the PNG and `format:file` only saves; `invert` sets an inverted background where the profile supports it, putting the instrument's setting back after. `return_hpgl_base64` returns the verbatim plot/print bytes (base64) to forward to a plotter/printer via `visa_write_raw` |

Argument notes:

- `resource` — a VISA resource string such as `GPIB0::5::INSTR`,
  `TCPIP0::192.168.1.50::INSTR`, `USB0::0x0699::0x0408::C012345::INSTR`, or `ASRL1::INSTR`.
- `command` — sent verbatim; the assigned model's write terminator (default newline) is appended if you omit one.
- `timeout_ms` — I/O timeout in milliseconds (default `5000`).
- `read_bytes` — optional bounded read: read at most this many bytes instead of reading to the
  terminator/EOI. Leave it unset for normal reads; use it only to stop a **free-running** instrument
  (one that streams output continuously) from timing out — see
  [Free-running instruments and read termination](#free-running-instruments-and-read-termination).
- `board` — GPIB controller index (default `0`).
- `secondary_address` — `0` means "no secondary address" (the default).

### Free-running instruments and read termination

Each model's database record carries a `termination` block (`{ "write": "\n", "read": "\n" }`),
and the server applies it automatically to every query/read once the resource is assigned a model
(`assign_instrument`): writes use the model's write terminator, and reads stop on the model's read
terminator. An unassigned resource falls back to VISA's default (read until EOI).

Some instruments run **free**, streaming readings continuously and never asserting a normal
end-of-response. A plain read then blocks until the timeout. Two complementary levers fix this:

1. **Read terminator** — the primary lever. If the instrument delimits each reading with a known
   character, set it with `set_termination` so reads return at that delimiter.
2. **Bounded read (`max_read_bytes` / `read_bytes`)** — the backstop for instruments with no usable
   terminator. The read returns as soon as that many bytes have arrived (and keeps whatever partial
   data was received if the instrument falls silent first). Use it per-call via the `read_bytes`
   argument, or persist a per-model default with `set_termination max_read_bytes=…` so identity and
   queries for that instrument are always bounded.

`set_termination` proposes the change first and only writes (a minimal user-database override) when
called again with `confirm=true`, like the other database writers.

### Typical workflow

1. `visa_list_resources` → see what is connected.
2. `visa_identify` (or `visa_query` with `*IDN?`) → confirm which instrument is which.
3. `visa_write` / `visa_query` → configure and measure.
4. `visa_close` → release the instrument when finished, and give its front panel back (or `visa_local` to unlock the front panel and keep the session).

Sessions are cached, so steps 2–3 reuse the same open connection automatically.

### Error reporting

When a GPIB/VISA operation fails, the tool result is an `isError` message that explains what
happened rather than a bare exception string. It names the failing operation, the resource, and
the command, decodes the **VISA status** to a readable name + meaning (e.g. `VI_ERROR_TMO —
Timeout: the instrument did not respond…`, `VI_ERROR_NLISTENERS — nothing acknowledged at this
address…`), and appends the **recent command chain** sent to that instrument so the cause is
visible. The server keeps a bounded per-resource history (default 20 entries, override with the
`GPIB_MCP_HISTORY_DEPTH` environment variable); fetch it any time with `visa_command_history`.
A call that failed is marked there with its outcome, e.g. `<failed: VI_ERROR_TMO>`, so it doesn't read
as one still waiting for its answer.

That friendly summary is the first-level response. When you want the **exact** error — the raw
numeric VISA status code (hex + decimal), the decoded name, the underlying driver exception text,
the timestamp, and the command chain — ask for it (e.g. *"tell me the exact error codes and
text"*) and the model fetches it via `visa_last_error`:

```
GPIB/VISA error detail
  Operation  : Query
  Resource   : GPIB0::29::INSTR
  Command    : *IDN?
  VISA status: VI_ERROR_TMO  (0xBFFF0015 / -1073807339)
  Meaning    : Timeout - the instrument did not respond in time. …
  Exception  : Ivi.Visa.IOTimeoutException: …
  Time       : 2026-06-19 21:46:50

Recent command chain for GPIB0::29::INSTR (-> sent / <- received):
  21:46:33.258  -> "*IDN?\n"
```

### Discovery and bus extenders (HP 37204A)

`visa_list_resources` performs **bus-level presence detection** — it does not query
instruments. An address appears because a listener acknowledges on the bus, not because
it answered `*IDN?`. (Use `visa_identify` to actually read an instrument's identity.)

This matters with **HPIB bus extenders such as the HP 37204A**, which acknowledge *every*
GPIB address whether or not an instrument is connected. Discovery then reports a
"phantom-full" bus that cannot be trusted.

The server detects this: when the number of GPIB resources reaches the phantom threshold
(default **15**; a physical GPIB segment supports at most ~15 devices), `visa_list_resources`
appends a warning instructing the assistant to ask you (1) whether a bus extender is in use
and (2) which GPIB addresses are actually in use — then to verify each with `visa_identify`.
Non-GPIB resources (USB / TCPIP / serial) are unaffected.

Tune or disable the threshold with the `GPIB_MCP_PHANTOM_GPIB_THRESHOLD` environment
variable (set it very high to suppress the warning).

### Instrument command database

The server ships with a **user-extensible database of instrument command references**, so
you can tell Claude *"an 8563E is at GPIB 18"* and it can look up what that instrument
understands, confirm its identity, and drive it — instead of you supplying raw commands.

It comes prepopulated with **188 instrument models** (HP/Agilent, Keithley, Tektronix, Rigol,
Rohde & Schwarz, Datron), each carrying its full documented command set — see the
[catalog](data/instruments/README.md). Each model is one JSON file describing its identity
query, command mnemonics, parameters, units, and examples (see
[`data/instruments/`](data/instruments/)). Sibling models that share a manual's command set
(e.g. the 5350A/5351A/5352A, or the Rigol DP800 line) each get their own definition so they
can be assigned and identified individually.

**Ask what's known:**
> *"Please tell me what GPIB instruments you know about."* → `instrument_list_models`

**A worked example** — *"Get the current frequency of my 3325A and set the center
frequency of my 8563E to that, with a span of 100 MHz":*

1. `assign_instrument` (resource `GPIB0::7::INSTR`, model `3325A`) and
   (`GPIB0::18::INSTR`, `8563E`) — Claude confirms with you, then persists on `confirm=true`.
2. `instrument_reference` for each model → Claude learns `FR?` reads the 3325A frequency and
   `CF`/`SP` set the 8563E center frequency and span.
3. `visa_query GPIB0::7::INSTR "FR?"` → reads the frequency.
4. `visa_write GPIB0::18::INSTR "CF <freq>;SP 100MHZ"` → sets it.

#### Where it lives

| Item | Location | Override |
|------|----------|----------|
| Bundled defaults | `<exe dir>\data\instruments\*.json` (ships with the build) | — |
| User database | `%LOCALAPPDATA%\GpibMcp\instruments` | `GPIB_MCP_INSTRUMENT_DB` |
| Assignments | `%LOCALAPPDATA%\GpibMcp\bindings.json` | `GPIB_MCP_BINDINGS` |

On first run the bundled defaults are **copied into the user database** (never overwriting
your edits), giving you an editable, prepopulated database. User definitions override
bundled ones with the same model name — but **per top-level block**, not whole-file: a user
copy that predates a bundled improvement (say it has no `statusModel` yet) still inherits that
new block from the bundled default, while your own blocks keep winning. So shipped *additions*
reach an existing user copy automatically, with no hand-merging. A shipped *change to a value
you already override* is not auto-merged (that would mix old and new fields); pull it in
deliberately with `instrument_db_refresh <model>`, which backs your copy up to `<file>.bak` and
restores the bundled definition.

#### Extending the database

You own the database and can grow it. Two ways to add a model:

- **Ask Claude:** *"Add a definition for my <instrument>…"* → `instrument_db_save` writes a
  `<model>.json` into the user database directory (confirming before it writes).
- **By hand:** drop a `<model>.json` into the user database directory, following the shape of
  any file in [`data/instruments/`](data/instruments/).

New or changed definitions are picked up the next time the server starts.

#### Correcting it — making the database reflect reality

The bundled definitions come from manuals, which can differ from the instrument actually on
your bench (firmware revisions, options, OCR slips, or a model the manual only partly covers).
Keep the database honest:

- **Verify identity automatically.** `assign_instrument` sends the model's identity query and
  checks the response; if it *doesn't* match, it tells Claude so before anything is saved —
  surfacing a wrong model/address or a bad `matchRegex`.
- **Instruments with no identity query.** Many legacy HP-IB units (e.g. the listen-only 8657B)
  cannot report what they are. Mark these with `"identity": { "supported": false, "description":
  "…" }`. The server then reports identity as unavailable and **skips verification with a clear
  note** instead of guessing or timing out, rather than leaving the block silently absent.
- **Instruments that reject `*IDN?`.** On an unassigned resource, `instrument_identify` tries
  `*IDN?` first, since most instruments answer it. A pre-488.2 instrument (e.g. an 8563E, which
  answers `ID?`) logs an error for it, and that error stays on its display and sets its status
  byte's error bit. Give the model an `"errorQuery"` in its identity block (`"ERR?"` on the 8560
  family). Once its own ID command has identified it, the tool reads the error queue until it's
  empty and says what it cleared. Add `"clearStatusQuery"` if the status byte's error bit stays
  latched afterwards (`"STB?"` on the 8560 family).
- **Override, don't edit the bundled file.** A `<model>.json` in your **user** directory
  overrides the bundled one of the same name. Fix a wrong command, add a missing one, or
  correct an identity pattern there (or via `instrument_db_save`) and your version wins —
  bundled defaults stay intact and your correction survives upgrades. New blocks added to a
  bundled definition still flow through to your copy (per-block merge, above); to discard your
  override and take a corrected bundled definition wholesale, use `instrument_db_refresh`.
- **Confirm-before-write everywhere.** `assign_instrument`, `unassign_instrument`, and
  `instrument_db_save` all report what they *would* do first and only persist when called
  again with `confirm: true`, so nothing changes on disk without your go-ahead.

> Partial / missing by design: a few instruments whose programming guide isn't in the manual
> library (e.g. N9320A, DSA800, full E4436B/E4406A) are intentionally absent or partial rather
> than guessed. Add the relevant programming guide and ask Claude to extract it, or author the
> JSON yourself.

### Screen capture (plot & print)

For instruments that can hardcopy their screen (e.g. the **HP 8563E** spectrum analyzer),
`instrument_capture_screen` grabs the **actual screen** — graticule, trace, markers, and
annotation. Ask Claude:

> *"Capture the screen of the analyzer at GPIB0::18 and show it to me."*

The tool supports **three** capture methods, selected by the model's profile:

- **`plot`** (default, HP-GL boxes) — an HP-GL **plotter** dump (vector). The server plays an HP 7470A:
  it sends the model's `plotCommand`, answers the instrument's `OS` status handshake, and collects the
  HP-GL, which [`Hpgl.Rendering`](src/Hpgl.Rendering/) renders to a PNG **and** a compact vector **SVG**.
- **`print`** (HP-GL boxes) — an HP **PCL** raster **printer** dump (the format the instrument would
  send to a ThinkJet/PaintJet/LaserJet). The server sends the model's `printCommand`, reads the raster
  stream, and [`PclRenderer`](src/Hpgl.Rendering/PclRenderer.cs) decodes it (all PCL 5 compression
  methods — unencoded, run-length, TIFF PackBits, delta-row, adaptive — plus embedded HP-GL/2) to a PNG.
  Bench-verified on a real 8563E (regression fixture `Test/test-print.pcl`).
- **SCPI image** (`method: "scpi_block"`, modern boxes like Rigol scopes) — the instrument returns the
  screen *directly as an image*. The server queries the model's `dumpCommand` (e.g. `:DISP:DATA?`),
  strips the IEEE 488.2 `#<n><len>` block header ([`Ieee4882Block`](src/GpibMcp.Core/Instruments/Ieee4882Block.cs)),
  and saves the screenshot. A full-colour screenshot is too large to paste verbatim as an inline
  artifact (base64 stalls the model above a few KB), so [`ScreenImage`](src/Hpgl.Rendering/ScreenImage.cs)
  shows a small **black & white** inline preview — 1-bit compresses like the PCL print, so a useful-size
  thumbnail (~360 px) fits the safe paste budget — while saving the **full-resolution, full-colour** PNG
  to disk (the result tells the user where). Bench-verified on a real Rigol DS1104Z (`:DISP:DATA?` →
  800×480 BMP).

**Which format (HP-GL boxes)?** Say *"**show** the screen"* → plot. Say *"**capture** the screen"* (or
leave it ambiguous) and, if the model can print, Claude asks **plot** vs **print** before capturing.
Pass `format="plot"`/`"print"` to be explicit. SCPI-image boxes have one path (no `format`).

- The model is taken from the resource's [assignment](#instrument-command-database), or pass `model=`.
- Only models with a `capture` profile in the database are supported. HP-GL: `{ "method": "hpgl",
  "plotCommand": "...", "printCommand": "...", "preRoll": "...", "postRoll": "..." }` (omit
  `printCommand` for plot-only). SCPI image: `{ "method": "scpi_block", "dumpCommand": ":DISP:DATA?" }`.
  VNA record-loop (8720/8753): `{ "method": "outpplot", "dumpCommand": "OUTPPLOT" }` — the dump command is
  sent once and the instrument streams its whole plot as many EOI-bounded HP-GL records (its IP/SC scale
  header first, then geometry), read until the bus goes quiet. The native header gives the correct
  landscape aspect and text, exactly as KE5FX does. `dumpCommand` is **required** for this method: which
  query streams the records is the instrument's business, so the server asks the profile rather than
  assuming one family's vocabulary.
- **Capture timing is per model, if it needs to be.** The read timings default to values measured on an
  8563E (against the KE5FX reference), which suit HP-GL boxes generally. A model that streams its hardcopy
  more slowly, pauses longer mid-plot, or produces a legitimately tiny one can override them in its own
  profile — `perReadTimeoutMs`, `inactivityTimeoutMs`, `minPlotBytes` — instead of the server being retuned
  around whichever instrument happens to be on the bench. Omit them to keep the defaults. A SCPI image dump
  takes `timeoutMs` (the limit on the dump) and `firstReplyTimeoutMs` (how long the model may take to start
  sending it, after which the command counts as rejected). Drivers round that up to a step: over a
  GPIB-ENET/1000, 3000 waits about 4 s and 5000 about 17 s, so time the dump before choosing one.
- **A failed binary read recovers the instrument.** The rest of the reply is discarded and the model's
  `identity.errorQuery`, if it has one, is read into the error. A model marked `"deviceClearSafe": true` is
  device-cleared as well. That is off by default, because of the preset described next.
- **Your settings are preserved.** The capture does *not* device-clear the instrument afterward — on
  HP 8560-series analyzers a device clear also presets the box, which would wipe your setup on every
  capture. The 8563E profile's `preRoll` takes a single sweep for a clean plot and its `postRoll`
  (`CONTS;`) resumes continuous sweeping, so the display isn't left frozen.
- `return_hpgl=true` also returns the raw source as **text** (HP-GL/2 for a plot, PCL for a print); `background`,
  `width`, `height` tune the image. **`return_hpgl_base64=true`** returns the same source as **base64** — the
  exact bytes, control characters and all (HP-GL ETX `0x03` label terminators, binary PCL). Feed that to
  `visa_write_raw` to forward the plot/print to a plotter/printer **byte-for-byte** (e.g. an 8563E screen to a
  7090A plotter at addr 6). A text round-trip would strip those control bytes and run the labels together.
- Every capture is also **saved to a PNG file** — by default in your **Pictures** folder
  (`…\Pictures\GpibMcp Captures`). Say *"…and store it in `C:\path\to\folder`"* to choose where
  (`save_dir`), or pass `save_path` for a full filename. The saved path is reported in the result.
- **Forwarding a plot/print is by *reference*, not by re-sending the bytes (#79).** Every plot/print capture
  also retains its exact forwardable bytes server-side under `%LOCALAPPDATA%\GpibMcp\captures\` (overridable via
  `GPIB_MCP_CAPTURES_DIR`, pruned to the most recent 50) and returns that path as a small **handle**. To send it
  to a plotter/printer, `visa_write_raw` takes that handle as **`path=`** (mutually exclusive with `data=`):
  the server reads the file and streams it verbatim — so the plot/print **never round-trips through the model**
  as tens of KB of base64, which was the dominant multi-minute forwarding delay. This carries a binary **PCL**
  print byte-for-byte too — NUL (`0x00`), ESC framing and 8-bit raster intact — which a text boundary can't
  (#71). `return_hpgl_base64` is still there for the rare bytes-needed case, but isn't how you drive a device.
- **Print a capture to a Windows printer (#83/#85).** `print_capture_to_windows` sends a capture handle (a `.hpgl`
  plot or `.pcl` print) to a printer the PC already knows about — a local/network print queue. Call it with
  `list=true` (or no `path`) to enumerate the installed printers and the default, then pass `path=<handle>` and
  `printer=<name>` (omit `printer` for the default). Two modes:
  - **`mode="render"` (default, any printer).** The server renders the capture itself — clean, **landscape**,
    **fit-to-page**, our fonts — and prints it through the Windows **GDI driver** (`PrintDocument`), which scales
    for the device. Works on **any** printer (laser, inkjet, even *Microsoft Print to PDF*) regardless of its page
    language (#85).
  - **`mode="raw"` (native fidelity, PCL printers only).** Spools the captured bytes verbatim via Windows **RAW**
    (`winspool`) so the printer's own interpreter renders them. Use only for a `format="print"` **PCL** capture to a
    PCL-capable printer; a non-PCL / host-based (GDI-only) queue prints blank or garbled — retry with `mode="render"`.

  The bytes go disk → printer, never through the model. To send to a plotter/printer **on the GPIB bus** instead,
  use `visa_write_raw(path=…)`.
- **Read-glitch robust.** A plot streams in timeout-bounded chunks, and a byte occasionally dropped at a
  chunk seam (the NI driver / a GPIB bus extender) shortens one trace coordinate — e.g. `995` → `95` —
  which would otherwise draw a stray pen excursion to the page edge. Two defences (#79): the capture reads
  in **fewer, larger chunks** to minimise seams, and a **repair pass** restores any single corrupted trace
  X from its neighbours (a trace's X is a strictly increasing regular grid, so an out-of-order point is
  unambiguous) — keeping the genuine amplitude sample — before the image is rendered **and** before the
  bytes are handed back, so a plot forwarded to a real plotter is clean too. Graticule lines and amplitude
  peaks are never touched. A **PCL print** capture has the matching defence (#82): each raster row declares
  an exact byte count (`ESC*b<n>W`), so a dropped byte leaves one row short and a printer reads the next
  row's escape as raster data — then prints the following `*b<n>W…` as **literal text** on the page. A
  re-framing pass restores every row to its declared length (zero-padding a short row, trimming a long one)
  so the forwarded/rendered bytes stay aligned. The verbatim `debug:true` dump keeps the *unrepaired*
  capture for diagnosis.

#### Showing it inline in the chat

**In Claude Desktop (MCP Apps, #157).** Desktop draws [MCP Apps](https://modelcontextprotocol.io/extensions/apps/overview)
views, and declares it when it connects. `instrument_capture_screen` and `visa_query_binary` name a view,
`ui://gpib-mcp/screen-view`, which Desktop draws under the tool call: the screen in **full colour**, its saved
path, and a **Save PNG…** button for the full-size file. The view is one self-contained HTML page served by
the server; the MCP Apps client library is built in ([`Views/vendor`](src/GpibMcp.Core/Mcp/Views/vendor/)), so it
needs no internet access. The image normally reaches the view in the tool result; when Desktop doesn't pass it
on, the view fetches the saved PNG through `screen_view_image`, a tool only views can call (hidden from the
model, listed only to clients with views, and serving only images this server saved or that sit in the
capture folder). The result then tells Claude the user can already see the screen, so there is no SVG to
make or paste. An image attached to a result is kept under 90 KB, because Desktop moves a result over about
150,000 characters out of the conversation, where the view can't get it; saved files are always full size.

**Without views.** A client that doesn't declare MCP Apps gets the earlier approach, built for Claude Desktop before it drew views. Desktop does **not** render MCP tool-result *image* blocks inline in the conversation — a
[known client limitation](https://github.com/anthropics/claude-ai-mcp/issues/238) (the image is
visible to the model and, at best, buried inside the expandable tool-call block). It **does**,
however, render **artifacts** inline. So the tool returns the capture as an SVG and asks Claude to
paste it verbatim into an `image/svg+xml` artifact — which appears inline. The spec-correct PNG image
block is still included (for the model's vision and for clients that do render it), and the PNG is
always saved to disk regardless.

The SVG is built to be small so the model re-emits it as an artifact quickly (#23): strokes are
coalesced into one `<path>` per pen colour and a long trace is sub-pixel-simplified — a real 8563E
capture drops from ~21 KB to ~7 KB with no visible change. The root is a pure `viewBox` (no fixed
size) so the artifact scales to fit its panel instead of clipping.

- **`fidelity`** (plot only) picks the inline label rendering: **`high`** = the exact HP single-stroke plotter
  font (most faithful to a real 7475/7440/7550; ~7 KB); **`low`** = simple text labels (~4 KB, renders
  noticeably faster — only the label font differs, the trace/graticule are identical). The PNG is
  always the exact stroke font. On the first capture the tool asks the user which they prefer and
  Claude then passes their choice on every capture; say *"use low-fidelity captures"* to switch.
- `inline_svg=false` falls back to the image-block + saved-file behaviour only.
- Preview the look by opening [`Test/test.svg`](Test/test.svg) in a browser.

> The capture/render technique is derived from the HP7470A Plotter Emulator (`7470.cpp`) by
> John Miles, KE5FX — <http://www.ke5fx.com/>.

### Waiting for operations to complete (SRQ)

A fixed timeout is a poor proxy for "done" — it reads half-complete sweeps or pads every point with
slack. GPIB instruments instead assert **SRQ** (service request) when an operation finishes, and the
server can wait on that bus event:

> *"Take a sweep on the analyzer at GPIB0::18 and wait until it's actually complete."*

`instrument_wait_complete(resource, operation)` is **data-driven** by the model's `statusModel` in the
database (so SRQ masks are never hardcoded). It resolves the assigned model, pre-clears any stale
status, arms the operation's SRQ mask, starts the operation, and confirms completion by **polling the
latched status byte** until the expected (or error) bit appears — then clears the mask. It returns the
instant the operation truly completes, with the timeout only as a backstop. (Polling the latched status
byte is the reliable read — the bits stay set until read — and avoids the race where an SRQ event can
clear the cause before a separate poll reads it; `visa_wait_srq` remains available as a pure event
primitive.) Three explicit states, no silent guessing:

- model declares `srqSupported: false` → the tool **refuses** (no timed fallback);
- `statusModel`/operation missing → it **asks** you for the definitions, rather than guessing.
  Supply them back as `instrument_wait_complete`'s `status_model` argument to **define-and-persist
  in one step**: the tool proposes the save first, writes it to the model's user-DB record on
  `confirm=true` (merged over any existing `statusModel`), and then proceeds with the wait — the
  same confirm-to-save shape as `assign_instrument`. (Editing the model via `instrument_db_save`
  works too.)
- complete → it runs the SRQ flow above.

The 8563E ships with `sweepComplete` and `sweepAndPeak` operations; the lower-level
`visa_serial_poll` and `visa_wait_srq` tools are available standalone for debugging.

The `statusModel` is **self-describing** so the waiter never guesses, and it is the **only** place
instrument-specific completion knowledge lives — the waiter ([`CompletionWaiter`](src/Srq.Completion/CompletionWaiter.cs))
contains no per-device logic, so adding a new SRQ instrument is pure data (see below).

#### The two completion strategies

The waiter picks a strategy from the model, never from the device identity:

- **SRQ-edge** — used when the model names a `requestServiceBit` (the GPIB request-service bit, `0x40`).
  The waiter takes these steps in order:
  1. Disarm and drain stale status.
  2. Send the operation's `prepare` commands (e.g. `SNGLS;`).
  3. Arm `expectBit|errorBit`. **Never** the request-service bit: arming that self-fires.
  4. Drain the request that arming raises, then start the operation (`arm`, e.g. `TS;`).
  5. Treat the **first** request-service after that as completion, and classify it by the error bit.

  Most robust; the 8563E uses it. What was found on a real 8563E:
  - **Read-back layout:** the 8560 RQS mask and the read-back status byte share one layout (Programming
    Guide Table 7-266), where `0x40` is request-service, *not* an error. A naïve "poll the expect bit"
    model misread every successful sweep as an error.
  - **Status bits latch as events:** every command that completes sets command-complete, so arming over
    one already set requests service at once. The poll that reports a request clears the whole byte.
    That is why mode commands go in `prepare`, not `arm`.
  - **Fast operations:** a 50 ms sweep can finish before the first poll, so the waiter can't wait to see
    the instrument busy first (#142).
  - **Pre-existing errors:** an error already queued before the operation started (e.g. from an `*IDN?`
    the instrument rejected) is reported as such, not as the operation's.
- **direct-bit** — used when there is no `requestServiceBit`. The waiter arms the mask and polls the
  `expectBit` (or error bit) directly. Use this when request-service is unavailable or unreliable — the
  3325 uses it, because its require-service bit only asserts in the unit's physical *Enhancements* mode
  (a front-panel switch). Safe here because its `stop` bit clears on a serial poll and isn't a standing
  idle condition. (`requestServiceBit` is deliberately **not** defaulted to `0x40`: that would force
  SRQ-edge onto instruments like the 3325 where `0x40` never asserts, turning a working completion into
  a timeout. It is an explicit per-instrument opt-in.)

#### Adding a new SRQ instrument (no code changes)

Add a `statusModel` block to the instrument's `data/instruments/<model>.json`:

| field | meaning |
|---|---|
| `srqSupported` | `false` → the tool refuses (no timed fallback). |
| `enableMask.setCommand` / `clearCommand` | arm/clear the SRQ mask, with a `{mask}` placeholder (e.g. `"RQS {mask}"`, `"ESTB {mask}"`). |
| `serialPoll.clearsRqs` | whether a serial poll clears RQS. |
| `errorBit` | name (in `bits`) of the failure bit (e.g. `error`, `fail`). |
| `requestServiceBit` | name of the GPIB request-service bit (usually `64`/`0x40`) → enables the robust **SRQ-edge** flow. Omit to use **direct-bit**. |
| `bits` | named status-byte bits → decimal weights, **as read back by a serial poll** (this is what the waiter decodes). |
| `operations.<name>` | `{ [prepare,] arm, expectBit[, restore] }`:<br>• `prepare`: mode commands sent before the mask is armed (e.g. `SNGLS;`).<br>• `arm`: the commands that start the operation (e.g. `TS;`).<br>• `expectBit`: the bit that signals completion.<br>• `restore`: optional commands to restore the instrument afterwards. |

When a bundled `statusModel` changes, list the values it replaces under a top-level
`"supersedes": { "statusModel": [ … ] }`. User copies seeded from an older build hold an old value until
someone refreshes them; a copy that still exactly matches a listed value takes the new bundled block on
load. A user's own edits match none of them, so they keep winning.

Then verify on real hardware with [`SrqHwHarness`](tools/SrqHwHarness/) (and its `raw`/`probe` mode to
characterise the status byte first) — the same code path the server uses. The 8563E (SRQ-edge) and the
3325 (direct-bit) are worked examples that share the entire implementation, differing only in JSON.

The completion state machine is a **standalone library**,
[`src/Srq.Completion/`](src/Srq.Completion/) — decoupled from VISA and the MCP server via
`IStatusChannel`, so it can be exercised headlessly. Three ways to run it:

- **`CompletionWaiterTests`** drive the real waiter against `SimulatedInstrument` (a virtual-clock
  8560 model) — deterministic regression coverage of the timing/race-sensitive logic.
- **[`SrqHarness`](tools/SrqHarness/)** is a console app that runs the headline scenarios (incl. the
  5 s sweep, a stale-bit case, an uncal error, and a timeout) against the simulator and prints a
  **live trace** of every command and status poll, so the pattern can be watched end-to-end without
  hardware. Run it with `dotnet run --project tools/SrqHarness` (exit code 0 = all scenarios passed).
- **[`SrqHwHarness`](tools/SrqHwHarness/)** drives the **same waiter against a real instrument over
  NI-VISA**, with no Claude Desktop and no MCP/stdio layer in the path. It reuses the production
  `VisaInstrumentManager`, the bundled+user instrument database (for the `statusModel`), and the same
  `IStatusChannel` adapter the server uses — so a green run here means `instrument_wait_complete` will
  behave identically. It must build/run **x86** (NI VISA.NET is 32-bit). Examples:

  ```powershell
  # discover the bus first
  dotnet run --project tools/SrqHwHarness -- --list

  # confirm a real 8563E sweep completes (dial in a slow 5 s sweep so timing is observable)
  dotnet run --project tools/SrqHwHarness -- GPIB0::18::INSTR sweepComplete --setup "CF 300MHZ;SP 100MHZ;ST 5S;"

  # 3325 stop-sweep completion
  dotnet run --project tools/SrqHwHarness -- GPIB0::10::INSTR sweepComplete --model 3325A
  ```

  The model is resolved from the saved assignment (like the server), or overridden with `--model`.
  Exit code: `0`=Completed, `2`=InstrumentError (e.g. the uncal `0x50` case), `3`=TimedOut, `4`=Refused/NeedsDefinition.

### Manual test from a terminal

You can drive the server directly without an MCP client by piping JSON-RPC frames
(one per line) into it. PowerShell:

```powershell
$exe = "src\GpibMcp\bin\x86\Release\net472\GpibMcp.exe"
@(
  '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}'
  '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"visa_list_resources","arguments":{}}}'
) -join "`n" | & $exe
```

You should see an `initialize` result followed by a list of discovered resources.

## Logging

All diagnostics are written to **stderr** (stdout is reserved exclusively for MCP
JSON-RPC traffic). Each line is timestamped (UTC) and tagged with a severity level:

```
2026-06-19T19:42:10.847Z [gpib-mcp] INFO: initialize from client 'audit-test' (protocol 2025-06-18)
```

Set the minimum level with the `GPIB_MCP_LOG_LEVEL` environment variable. Valid values,
from least to most verbose: `Error`, `Warn`, `Info` (default), `Debug`.

| Level | What it shows |
|-------|---------------|
| `Error` | Fatal/unhandled failures only |
| `Warn` | + recoverable problems (failed tool calls, dispose errors) |
| `Info` | + lifecycle (startup, client connect, sessions opened/closed) |
| `Debug` | + every JSON-RPC frame in/out and every raw instrument read/write |

`Debug` is the level to use when troubleshooting instrument communication — it logs the
exact bytes sent to and received from each instrument (with control characters escaped).

When configured in an MCP client, set it alongside the command, e.g. for Claude Desktop:

```json
{
  "mcpServers": {
    "gpib": {
      "command": "C:\\path\\to\\GPIB-MCP\\src\\GpibMcp\\bin\\x86\\Release\\net472\\GpibMcp.exe",
      "env": { "GPIB_MCP_LOG_LEVEL": "Debug" }
    }
  }
}
```

### Diagnostic logs

Three best-effort logs are appended under `%LOCALAPPDATA%\GpibMcp\` for after-the-fact inspection,
**independent of `GPIB_MCP_LOG_LEVEL`** (they are always written, not gated by the stderr log level):

- **`tool-calls.log`** — one audit line per MCP tool call: timestamp, status (`ok`/`ERR`), elapsed ms, tool
  name, and a compact digest of the arguments. The always-on record of *what was called*, so a whole turn can
  be reconstructed afterwards — e.g. to count single-op calls versus one `gpib_batch`, and to total the
  non-batched time against a batched run. Overridable with `GPIB_MCP_TOOL_CALL_LOG`.
- **`batch-timing.log`** — per `gpib_batch` run: a per-op-type breakdown (`write`/`query`/`set`/`complete`/`wait`
  counts, total/mean/max ms, and each op type's share of the wall-clock), hotspot first — so a slow sweep shows
  where the time actually went (typically the SRQ completion wait, an unavoidable instrument cost) (#58).
  Overridable with `GPIB_MCP_BATCH_TIMING_LOG`.
- **`capture-timing.log`** — per screen-capture: instrument warm-up vs. streaming vs. tail, and every read (#53).
  Overridable with `GPIB_MCP_CAPTURE_TIMING_LOG`.

Opt-in raw dumps: passing `debug:true` to `instrument_capture_screen` or `visa_write_raw` (e.g. when you say
"capture/send … **with debug**") writes the **verbatim** HP-GL/PCL bytes to `%LOCALAPPDATA%\GpibMcp\debug\`
(override `GPIB_MCP_DEBUG_DIR`) so the exact stream can be inspected to diagnose plot/render glitches.

Retained captures: every plot/print capture also keeps its forwardable bytes under `%LOCALAPPDATA%\GpibMcp\captures\`
(override `GPIB_MCP_CAPTURES_DIR`, pruned to the most recent 50) so a plot can be forwarded to a plotter
**by reference** via `visa_write_raw(path=…)` — see the screen-capture section (#79).

## MCP transports (stdio & HTTP)

The MCP wire is also pluggable. The transport-agnostic core (`McpDispatcher`) turns a JSON-RPC message into
a response and knows nothing about how bytes move; each transport is its own module implementing
`IMcpTransport` (`GpibMcp.Stdio`, `GpibMcp.Http`). The exe picks one at runtime via `GPIB_MCP_TRANSPORT`:

| `GPIB_MCP_TRANSPORT` | Transport |
|----------------------|-----------|
| *(unset)* / `stdio` | newline-delimited JSON-RPC on stdin/stdout (default — what desktop clients launch) |
| `http` | **Streamable HTTP** — an HttpListener `/mcp` endpoint for clients that can't spawn a local child |

The **HTTP** transport (#68) is for Microsoft Copilot (#88) and ChatGPT (#92), which connect to a URL rather
than launching a process. Configuration:

| Variable | Default | Purpose |
|---|---|---|
| `GPIB_MCP_HTTP_HOST` | `127.0.0.1` | bind address (keep loopback unless tunnelling) |
| `GPIB_MCP_HTTP_PORT` | `3001` | listen port (`/mcp`) |
| `GPIB_MCP_HTTP_TOKEN` | *(none)* | if set, every request must send `Authorization: Bearer <token>` |

**Authentication is a static bearer token, deliberately** (issue #114). MCP's OAuth authorization spec is
optional, and it is the wrong size for this: becoming a resource server means an authorization server, a JWT
stack, and a *stable* public hostname — OAuth binds a token to the server's canonical URI, so a tunnel name
that changes on every restart breaks it. One bench, one bus, a tunnel opened deliberately, one shared secret.
The consequence, stated plainly: **ChatGPT's connector cannot drive this**, because its UI expects OAuth
discovery. Copilot can. If you need real identity, expiry and revocation, put authentication at the edge
(Cloudflare Access or similar) rather than waiting for OAuth here.

Two rules follow from what is behind the endpoint — physical control of your instruments:

- The server **refuses to start** if it is bound to a non-loopback address with no token. A warning is not a
  control, and the remedy is one environment variable.
- Binding loopback is *not* protection once you tunnel the port. The tunnel is what makes it public, and the
  server cannot see that — so set a token whenever you tunnel.

`POST /mcp` carries one JSON-RPC message or a batch and returns the response as `application/json` (202 when
the POST held only notifications). `GET` and `DELETE` both return **405**: the standalone SSE stream became
`subscriptions/listen`, and session teardown no longer exists in the protocol — this server never minted a
session id, so there was never anything to tear down. `Mcp-Session-Id` and `Last-Event-ID` are ignored.

The **request-metadata headers** (`Mcp-Method`, `Mcp-Name`, `MCP-Protocol-Version`) are validated against the
body: they exist so an intermediary can route without parsing JSON, which only holds if the two agree, so a
disagreement is rejected with `400` and `HeaderMismatch` (-32020). Enforcement is two-speed, like the rest of
the 2026-07-28 work — a request declaring that revision **must** carry them; a 2025-06-18 client, which is
every HTTP client today, never sent them and isn't asked to start. A header that *is* present must be true
either way. `Mcp-Name` is decoded from the `=?base64?…?=` sentinel before comparison.

For a request on that revision, protocol errors also map onto **HTTP status codes**: an unknown method is
`404` and an unsupported protocol version is `400` — with the JSON-RPC error still in the body, which is what
distinguishes a modern server saying "I don't have that method" from a legacy server that doesn't host this
endpoint at all. A tool that *fails* is still `200`: the request was served. Older clients keep the
`200`-with-a-JSON-RPC-error shape they were written against.
Security: it binds loopback and rejects any request carrying a non-loopback `Origin` (DNS-rebinding guard).
Worth knowing exactly what that means for a tunnel: a **server-side** caller — which is how the cloud
connectors reach you — sends no `Origin` and passes, while a **browser-based** MCP client on the tunnel's own
domain would send one and be rejected. That is the correct default and the reason the guard exists; browser
clients are unsupported by construction, and the fix if one is ever needed is an explicit origin allow-list,
not a looser guard. Since the server
must run next to the GPIB hardware, reaching it from a cloud assistant means **tunnelling** it (dev tunnel /
ngrok) — set `GPIB_MCP_HTTP_TOKEN` (and ideally your tunnel's own auth) when you do. Requests are serialized,
so the single-threaded instrument access is preserved regardless of transport.

```powershell
# Serve over HTTP on localhost:3001 with a bearer token:
$env:GPIB_MCP_TRANSPORT = "http"; $env:GPIB_MCP_HTTP_TOKEN = "<secret>"; .\GpibMcp.exe
```

## Your own manual library

Point the server at a folder of instrument manuals and it can read them when the command database falls
short (issue #120):

```powershell
$env:GPIB_MCP_MANUALS = "C:\Users\me\Documents\Manuals"
```

That registers one tool, **`manual_search`**, which returns the matching **passages with the file and page
they came from** — not an answer. Deriving "the command is `CF`" from a page of prose is the model's job,
done in front of you, with the quoted text visible. A server that synthesised commands out of manuals would
be guessing with far more confidence than the evidence supports, and the thing on the other end of a wrong
guess is your hardware.

Resolution order is unchanged: **`instrument_reference` first** (instant, structured, already carries the
audited unit tokens), then the manuals, then whatever the client can do on its own. When a manual yields a
command the database lacks, the result says to offer `instrument_db_save` — so the catalogue grows from your
own documents, and the next lookup is instant.

In **Claude Desktop** this is an extension setting rather than an environment variable: the `.mcpb` bundle
declares *Instrument manual folder*, and Desktop asks for it at install (Settings → Extensions). Leave it
empty and the server logs one warning and doesn't register the tool — the other tools are unaffected.

| Variable | Purpose |
|---|---|
| `GPIB_MCP_MANUALS` | folder of manuals (searched recursively). Unset = the tool isn't registered at all |
| `GPIB_MCP_PDFTOTEXT` | full path to `pdftotext`, if it isn't on `PATH`. Optional: PDFs are read without it |
| `GPIB_MCP_MANUAL_CACHE` | where extracted text is cached (default `%LOCALAPPDATA%\GpibMcp\manual-text`) |

**Reading PDFs.** .NET Framework can't, and bundling a PDF engine into a server whose whole shape is "no
external dependencies" is a poor trade for a feature that's off by default. So there are three routes, tried
in order: the file is already `.txt`/`.md`; a sidecar `<name>.txt` sits beside the PDF; **`pdftotext`** (Poppler/xpdf)
if it's on `PATH`; otherwise the **built-in reader** ([PdfPig](https://github.com/UglyToad/PdfPig)), which installs with
the server. Both keep a command table's columns. A scan with no text layer has nothing to read: the result says
*which* file it was and how to fix it, because a manual that can't be extracted must never look like a manual with
no match. Extracted text is cached, keyed by path, size and modification time. A search spends at most 15 s opening
manuals, because a dozen read for the first time can take a minute, and any it didn't reach are listed the same way.

**How it finds the right manual.** By filename first — a library is hundreds of large PDFs and extracting
them all would take minutes and return noise. Pass `model=` and it reads only that instrument's manuals.
Two behaviours worth knowing, both found by running it against a real 570-PDF library:

- **Series manuals count.** An 8563E's programming manual is often filed as `8560E Programming Guide.pdf`. A
  human would reach for it, so the search does too — at a much lower rank, and the result is flagged
  `familyMatchOnly` so the substitution gets stated rather than hidden.
- **If nothing is named for the model, nothing is searched.** It reports that, and lists the closest names it
  does have. Reading whichever files happened to be smallest would produce "searched 12 files, no match",
  which reads as *your library doesn't have this* when the truth is *I never opened the right file*.

### Working alongside ManualForge

[ManualForge](https://github.com/TGoodhew/ManualForge) OCRs scanned manuals that have no text layer and builds
a full-text index over every page of a library. **It is entirely optional.** Manual lookup works exactly as
described above without it.

A filename can't name a topic. Ask for *crystal oscillator troubleshooting* with no model, and filenames find
a book about analogue circuit design, while the service manuals that cover it go unopened. When ManualForge
has indexed the same folder (`_Originals\manualforge-index.db` exists) and `manualforge` is on `PATH`, this
server detects that and asks the index which manuals to open (issue #134):

| | without ManualForge | with it |
|---|---|---|
| Candidate files chosen by | filename and model | content across every page, then filename |
| Finds a topic no filename mentions | no | yes |
| Files opened per search | up to 12 | up to 12 |
| Pages only OCR could read | not found | found, and marked as OCR |
| Scanned manuals | unreadable | readable once it has OCRed them |

It is consulted only where reading the manuals can't do the job alone. It helps choose them when **no model** is
given, or when a model's own manuals number **more than the 12** a search opens. And when the manuals that were read
leave a search short of `max_results`, its pages fill the rest: some hold text only ManualForge's OCR recovered, which
no PDF reader can see, such as the syntax diagrams in the 54845A's programmer's guide. Those are short snippets, marked
`source: "manualforge"` (and `ocr: true` when they came from OCR), and its `read_manual_page` tool gives the whole page.
A search the manuals answer in full never starts the process. Either way it keeps to **that model's** manuals: a
content hit in another instrument's manual doesn't displace them.

The index is asked through ManualForge's command line (`manualforge search … --files-only` or `--json`), the same way
`pdftotext` is used, so no SQLite driver or other new dependency comes with it. A warm query costs ~150 ms.
If anything fails (the tool exits with an error, takes longer than 20 s, or names files that are no longer in
the library), the search falls back to filenames silently and logs a warning. When the index was used, the
result says so (`candidatesBy: "content"`). When no page matched either, the result says the index was asked.

Manuals that are scanned images with no text layer can't be searched by either tool until something adds
one. Running ManualForge over the library does that, so those manuals start extracting here like any other
file, with no configuration.

The two point at the same folder through parallel variables, `GPIB_MCP_MANUALS` and `MANUALFORGE_LIBRARY`,
and are registered as separate MCP servers. Prefer `manual_search` when you know the instrument model, and
ManualForge's `library_search` when you don't.

| Variable | Purpose |
|---|---|
| `GPIB_MCP_MANUALFORGE` | full path to `manualforge.exe` if it isn't on `PATH`, or `off` to never consult the index |

## Protocol revisions

The server implements MCP **2026-07-28** and speaks **`2026-07-28`, `2025-06-18`, `2025-03-26` and
`2024-11-05`**. Negotiation is honest in both directions: a revision joins that list when the code implements
it, and a request naming anything else — including a real revision we haven't reviewed, like `2025-11-25` — is
refused with `UnsupportedProtocolVersionError` carrying the list, so the client can pick one and retry.

Which revision a request is answered in is decided per request. A request declaring its own revision decides
for itself; one that declares none falls back to whatever `initialize` agreed. The legacy handshake still
answers `2025-06-18` by default when the client names nothing, because using `initialize` at all predates the
revision that removed it.

> **On MRTR.** 2026-07-28 replaces server-initiated requests with Multi Round-Trip Requests, and this server
> implements none of it — deliberately. Every server obligation there is conditional on choosing to return an
> `InputRequiredResult` ("servers **MAY** respond…"), and this server initiates no sampling, elicitation or
> roots requests, so it never returns one. Every result it produces is `resultType: "complete"`.

The **stateless shape** (SEP-2575) drops the handshake and has every request carry its own context in `_meta`:

| `_meta` key | Effect |
|---|---|
| `io.modelcontextprotocol/protocolVersion` | the revision this request is written in |
| `io.modelcontextprotocol/clientCapabilities` | what the client supports, including `extensions` (e.g. tasks) |
| `io.modelcontextprotocol/clientInfo` | who the client is — logged per request |
| `io.modelcontextprotocol/logLevel` | recorded only; see below |
| `progressToken` | opts this call into `notifications/progress` |

Every **result** carries `_meta.io.modelcontextprotocol/serverInfo` naming the server that produced it —
without a handshake a client would otherwise never learn it. A tool call needs no `initialize` first.

**`server/discover`** is implemented (2026-07-28 makes it a MUST) and answers without a handshake: the
protocol versions the server actually speaks, its capabilities, its identity, and the same `instructions`
`initialize` returns — one request instead of probing. On stdio it doubles as the backward-compatibility
probe, so it is served whatever revision the caller is on.

A request that declares **2026-07-28 or later** also gets the fields that revision adds: `resultType`
(`"complete"` on an ordinary result; a task handle stays `"task"`), and on `tools/list` the `ttlMs` /
`cacheScope` caching hints. Older clients get none of them — they gain nothing from fields they don't
implement and may schema-validate strictly, so sending them would be risk without meaning.

**`tools/list` is cacheable and stably ordered.** The registry is built once at start-up and cannot change
without a restart — which is what `listChanged: false` already says — so the list is offered with a one-hour
TTL and `cacheScope: "private"`, and the descriptors always come back in the same order. That order is what
lets a model's prompt cache hit; a regression test pins it.

This is additive. `initialize`, `notifications/initialized` and `ping` all keep working, because every client
shipped for today — Claude Desktop, the `.mcpb` bundle, the Copilot and ChatGPT connectors — speaks
2025-06-18, and a server has to serve both revisions for the whole deprecation window.

**`subscriptions/listen`** — the long-lived change-notification stream that replaced the HTTP GET endpoint —
is answered rather than refused, but it agrees to nothing and closes cleanly. There is genuinely nothing here
to subscribe to: the tool list is fixed at start-up (`listChanged: false`) and the server exposes no resources
or prompts. The acknowledgement's `notifications` field is the subset the server agreed to honour, so it comes
back empty, and the empty result that follows is the spec's graceful closure — the difference between "ended
cleanly" and a dropped connection. The stream worth having here is `notifications/progress` during a long
capture, and that one is request-scoped, so it rides its own request's response (see
[above](#long-running-calls-progress-and-tasks)).

On the deprecated **Logging** feature the server is already on the right side of the migration: it emits no
`notifications/message` at all and never has. Every diagnostic goes to stderr (or the
[log files](#diagnostic-logs)), which is exactly what the spec recommends instead. A request may state a
`logLevel`; it is recorded and nothing is emitted in response to it.

## Long-running calls: progress and tasks

Two of these tools are genuinely slow — a screen capture takes ~7 s to plot and ~24 s to print, and a
`gpib_batch` sweep runs as long as the sweep does. Rather than leave the client staring at nothing, the server
supports both ways MCP has of saying "still working" (issue #112):

**Progress notifications** — send a `_meta.progressToken` with a `tools/call` and the server emits
`notifications/progress` at each milestone (`Asking 8563E for a plot hardcopy` → `Read 41830 bytes of HP-GL in
7204 ms` → `Rendering` → `Saving` → `Capture complete`; a sweep reports each point as `point n of N`). This
works on **stdio** only: the HTTP transport answers a POST with exactly one response and offers no
server→client stream, so progress there has nowhere to go until `subscriptions/listen` lands (#111).

**Tasks** (`io.modelcontextprotocol/tasks`, SEP-2663) — instead of blocking, the server can answer a slow call
immediately with a task handle the client polls:

```jsonc
// tools/call →
{ "resultType": "task", "taskId": "task-0001-b1fe4adb", "status": "working",
  "createdAt": "…", "lastUpdatedAt": "…", "ttlMs": 600000, "pollIntervalMs": 1000 }
// tasks/get { "taskId": "…" } → status working | completed | failed | cancelled,
// with the original result inlined once it is completed.
```

`tasks/get`, `tasks/cancel` and `tasks/update` are all served. Two rules keep this safe for existing clients:

- **Both sides must opt in.** A task handle is only ever returned to a client that declared the extension —
  either in `initialize` capabilities (`capabilities.extensions`) or in the request's own `_meta`
  (`io.modelcontextprotocol/clientCapabilities`), which is how MCP 2026-07-28 negotiates without a handshake.
  Every client that has not opted in — Claude Desktop today included — gets exactly the blocking call it
  always got.
- **Only slow tools qualify.** `instrument_capture_screen` and `gpib_batch` are marked long-running; every
  other tool answers synchronously either way.

Returning a handle does not make the hardware any more parallel: tasks run on one worker thread and take the
same lock a foreground call does, so the GPIB bus still sees one operation at a time. What changes is that
`tasks/get` is answerable *while* a capture is on the bus — the poll never queues behind it. Cancellation is
cooperative, as the extension allows: a task still queued is cancelled before it touches the bus, but one
already mid-capture runs to completion, because a blocking GPIB read cannot be interrupted.

## Structured results

Four tools return their result twice: once as the text a human reads in the transcript, and once as
`structuredContent` — a JSON object matching the `outputSchema` the tool declares in `tools/list` (issue
#113). The model reads named fields instead of parsing a measurement back out of a sentence:

```jsonc
// resolve_setting(model:"8657B", command:"FR", value:1, unit:"GHz")
{
  "content": [{ "type": "text", "text": "Send: FR 1000 MZ\n(resolved 1 GHz -> 1000 MZ …)" }],
  "structuredContent": {
    "ok": true, "send": "FR 1000 MZ", "model": "8657B", "command": "frequency", "mnemonic": "FR",
    "requested": { "value": 1, "unit": "GHz" },
    "resolved":  { "formatted": "1000 MZ", "value": 1000, "token": "MZ", "unit": "MHz" }
  }
}
```

| Tool | What comes back as data |
|---|---|
| `visa_query` | `resource`, `command`, `response`, plus `value` when the reply is a single number and `unit` when the model's tokens are audited |
| `gpib_batch` | the whole run envelope — `ran`, `columns`, `rows` (numbers stay numbers), `summary`, `table`, `errors` |
| `resolve_setting` | `send` (the exact wire string) and the requested → resolved value/token/unit |
| `instrument_reference` | the model reference, or a command's read/write recipe, marked with `ok` |

Two things are worth knowing. **The unit is not guessed from the wire** — a bare `1.5E+9` says nothing about
hertz, so the unit comes from the audited unit tokens in the command database (#46) and is simply absent when
the command was never audited. **Every path fills `ok`**, including the tools' own refusals ("unknown model",
"batch rejected"), so a caller checks one field rather than matching on prose. The text block is always there
too — nothing is taken away from a client that ignores structured content.

## GPIB backends

Wire-level I/O sits behind a single abstraction, **`IGpibTransport`**, so the adapter is pluggable.
The default backend is **NI-VISA / NI-488.2** (`GpibMcp.NiVisa`), selected unless you say otherwise:

| `GPIB_MCP_BACKEND` | Backend |
|--------------------|---------|
| *(unset)* / `nivisa` | NI-VISA + NI-488.2 (default) |
| `prologix`, `ar488` | reserved — abstraction is in place; backends are a follow-up |

The NI dependency lives **only** in `GpibMcp.NiVisa`, which the server loads at runtime — so
`GpibMcp.Core` and the exe build and run without NI-VISA installed when another backend is selected.
Adding a Prologix/AR488 (or any) adapter means implementing `IGpibTransport` in its own project, with
no changes to the tools, the instrument database, or the MCP plumbing — see
[docs/adding-a-gpib-backend.md](docs/adding-a-gpib-backend.md).

## Why x86?

NI's VISA.NET assemblies are commonly installed under a 32-bit
(`Framework32`) folder only. To bind against them, the server is configured to
build and run as a **32-bit (x86)** process (`<PlatformTarget>x86</PlatformTarget>`
in the project file). If your installation provides 64-bit VISA.NET assemblies and
you prefer a 64-bit build, update the `HintPath`s to the 64-bit assemblies and
change the platform accordingly.

## Project layout

```
GPIB-MCP.sln
LICENSE
README.md
.editorconfig                      shared code-style settings
src/GpibMcp/                       the server EXE - composition root (picks a transport)
  GpibMcp.csproj                   net472 / x86; references Core + both transport modules, no NI
  Program.cs                       build dispatcher + select transport (GPIB_MCP_TRANSPORT)
src/GpibMcp.Stdio/                 stdio transport module (default) - IMcpTransport
src/GpibMcp.Http/                  Streamable HTTP transport module (#68) - IMcpTransport
src/GpibMcp.Core/                  backend-neutral core (no driver dependency; builds without NI)
  Diagnostics/
    Log.cs                         leveled stderr logger (GPIB_MCP_LOG_LEVEL)
  Mcp/
    McpDispatcher.cs               transport-agnostic JSON-RPC 2.0 dispatch (initialize / tools / tasks / ping)
    IMcpDispatcher.cs              the dispatch seam (message -> response)
    IMcpTransport.cs               the transport seam (stdio / HTTP are separate modules)
    RequestContext.cs              per-request _meta context: version, capabilities, identity (#106)
    IMcpMessageSink.cs             the outbound seam - server->client notifications (#112)
    ToolCallContext.cs             per-call progress reporting + cancellation flag (#112)
    ToolOutput.cs                  content blocks + the structuredContent payload (#113)
    McpTool.cs                     tool + registry + error types (incl. outputSchema)
    Tasks/                         io.modelcontextprotocol/tasks extension (#112)
      ServerTask.cs                one task's state + its CreateTaskResult / tasks/get shapes
      TaskStore.cs                 the live tasks, TTL-bounded
      TaskRunner.cs                single worker thread - keeps the GPIB bus serial
  Manuals/                         the user's own manual folder (#120)
    ManualLibrary.cs               which files in it match a question (filename-first)
    ManualForgeIndex.cs            ManualForge's full-text index, when installed (#134)
    ManualText.cs                  text extraction (sidecar / pdftotext / built-in) + on-disk cache
    BuiltInPdfText.cs              the built-in PDF reader, which keeps a table's columns
    ManualSearch.cs                passage search with page-numbered citations
  Setup/                           what the installer drives: GpibMcp.exe check / setup mcp
    NiCheck.cs                     are the NI drivers this build needs here, and new enough?
    McpClients.cs                  each AI app's MCP settings, and how to add/remove one entry
    McpRegistrations.cs            the record that lets uninstalling undo exactly what was added
    SetupCommands.cs               the command line those run behind
  Instruments/
    IInstrumentManager.cs          tool-facing instrument abstraction (enables testing)
    InstrumentManager.cs           backend-neutral manager (history, errors, capture, the bus lock)
    IGpibTransport.cs              the wire-level backend seam + capabilities + GpibStatus (#22)
    TransportFactory.cs            selects/loads the backend by GPIB_MCP_BACKEND (NI default)
    IoSpec.cs                      per-call I/O behaviour (terminators + bounded read)
    CommandText.cs                 shared command-termination + log helpers
    CommandHistory.cs              bounded per-resource command/response trace
    InstrumentDefinition.cs        instrument command-reference data model
    InstrumentDatabase.cs          loads/indexes model definitions
    AssignmentStore.cs             persistent resource->model assignments
    InstrumentPaths.cs             DB/bindings paths + install-time prepopulation
    ScreenCapture.cs               HP-GL plot handshake + PCL print-stream capture
    Ieee4882Block.cs               strips the #<n><len> header off a SCPI binary block (#10)
  Tools/
    ToolArgs.cs                    shared JSON-Schema + argument helpers
    MeasurementValue.cs            reply -> number, and its unit from the audited DB tokens (#113)
    ManualTools.cs                 manual_search over the user's own manual folder (#120)
    InstrumentIo.cs                resolves a model's IoSpec (terminators + bounded read)
    InstrumentTools.cs             VISA / native-GPIB + serial-poll / wait-SRQ tools
    DatabaseTools.cs               command-database + assignment + set_termination tools
    CaptureTools.cs                screen-capture + wait-complete tools
src/GpibMcp.NiVisa/                the default GPIB backend - the ONLY project that references NI
  NiVisaTransport.cs               NI-VISA / NI-488.2 IGpibTransport (loaded at runtime)
  VisaErrorInfo.cs                 VISA status decoding for friendly/exact errors
src/Hpgl.Rendering/                standalone HP-GL/2 + PCL + image -> Bitmap/PNG/SVG (no GPIB deps)
  HpglParser.cs / HpglRenderer.cs  HP-GL/2 plot: parse + render pipeline (auto-fit, fills, arcs, labels)
  PclRasterDecoder.cs / PclRenderer.cs  PCL print: raster decode (all compression methods) -> Bitmap/PNG/SVG
  ScreenImage.cs                   SCPI image dump: normalize to PNG + bounded inline thumbnail (#10)
  StrokeFont.cs                    single-stroke vector font (generated from the KE5FX vchar table, #31)
src/Srq.Completion/                headless SRQ completion state machine (no VISA/MCP deps)
  CompletionWaiter.cs              SRQ-edge / direct-bit waiter
  StatusModel.cs / IStatusChannel.cs  data model + transport abstraction
data/instruments/*.json            bundled instrument command database (188 models)
  README.md                        auto-generated catalog (tools/gen_instrument_catalog.py)
packaging/GpibMcp.iss              the installer (Inno Setup), built by packaging/Build-Installer.ps1
tools/HpglViewer/                  WinForms HP-GL viewer (side-by-side vs hp2xx reference)
tools/SrqHarness/                  console SRQ scenarios against a simulated 8560
tools/SrqHwHarness/                run the real waiter against live hardware over NI-VISA
tools/CaptureHarness/              capture a real plot/print over NI-VISA -> raw bytes + PNG (fixtures)
tests/GpibMcp.Tests/               xUnit tests (protocol, tools, db, capture, SRQ, helpers)
tests/Hpgl.Rendering.Tests/        xUnit tests (renderer geometry, fonts, golden regression)
```

## Troubleshooting

| Symptom | Likely cause / fix |
|---------|--------------------|
| Build error: *metadata file `Ivi.Visa.dll` could not be found* | A `HintPath` in `GpibMcp.csproj` does not match your machine — update it (see [Install step 2](#2-point-the-project-at-your-ni-assemblies)). |
| `visa_list_resources` returns nothing | No instruments powered/connected, or NI-VISA not installed. Confirm devices appear in **NI MAX** (Measurement & Automation Explorer). |
| `visa_list_resources` lists *every* GPIB address | An HPIB bus extender (e.g. HP 37204A) is ACKing all addresses; the server flags this. See [Discovery and bus extenders](#discovery-and-bus-extenders-hp-37204a). |
| `BadImageFormatException` at runtime | A bitness mismatch — ensure the build is `x86` and matches your installed NI runtime (see [Why x86?](#why-x86)). |
| A query times out | Instrument needs a different terminator or longer timeout; raise `timeout_ms`, and check the instrument's programming manual for the expected line ending. |
| The server exits as soon as a client starts it, with *Could not start the GPIB backend* in the client's MCP log | NI-VISA or NI-488.2 is missing, or older than the version this build was compiled against. Run `GpibMcp.exe check`, which names what to install or update. |
| Tools never appear in Claude Desktop | Check the `command` path in `claude_desktop_config.json` is absolute and backslash-escaped, then fully restart Claude Desktop. |

## Extending

Ideas for follow-on work (see the [issue tracker](https://github.com/TGoodhew/GPIB-MCP/issues)):

- Binary block reads (`visa_read_bytes`) for waveform transfers.
- A GPIB transport abstraction to enable non-NI backends (Prologix / AR488) (#22).
- A cross-platform raster backend for `Hpgl.Rendering` (drop the `System.Drawing`/net472
  coupling) (#9), and SCPI-native screen dump where available (#10).
- Instrument-specific helper tools (e.g. measurement presets).
- A configurable default line terminator.

## License

Released under the [MIT License](LICENSE).
