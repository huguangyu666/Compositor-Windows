# Getting started

This guide builds the unpackaged Windows editor from source. It assumes a Windows checkout of
this repository and a PowerShell terminal.

## Requirements

- Windows 10 version 1809 or later. The projects target Windows 10.0.19041 and declare
  10.0.17763 as the minimum supported platform.
- .NET 9 SDK. A newer SDK can work when it can resolve the net9.0 targeting pack, but .NET 9 is
  the reference environment.
- An x64 machine for the verified build. The application project also declares an ARM64 runtime
  identifier, but ARM64 packaging is not part of the current verification baseline.
- Network access on the first build so NuGet can restore the Windows App SDK and SDK build tools.

The application uses WinUI 3 through Windows App SDK, is unpackaged, and requests a self-contained
Windows App SDK runtime. A separate MSIX installer is not required for a source build.

## Build the solution

From the repository root:

    dotnet restore Windows\Compositor.Windows.slnx
    dotnet build Windows\Compositor.Windows.slnx -p:Platform=x64

The solution contains the editor, core library, renderer helpers, tests, and MCP tool. Building
the solution is useful for compile coverage; the explicit application command below also selects
the runtime identifier used by the runnable output.

## Run the editor

Build the self-contained x64 application:

    dotnet build Windows\src\Compositor.App\Compositor.App.csproj -p:Platform=x64 -p:RuntimeIdentifier=win-x64

The executable is normally written to:

    Windows\src\Compositor.App\bin\x64\Debug\net9.0-windows10.0.19041.0\win-x64\Compositor.App.exe

Run it from PowerShell:

    & .\Windows\src\Compositor.App\bin\x64\Debug\net9.0-windows10.0.19041.0\win-x64\Compositor.App.exe

The app opens an untitled 1280 by 800 document with a white Background layer. Use File > Save As
to create a .comp folder. A .comp project is a directory, not a single compressed file.

## First workflow

1. Start the editor and choose File > Save As.
2. Pick a directory. The editor creates Untitled.comp unless the selected directory is already a
   project containing manifest.json.
3. Choose File > Import Image, or drag a PNG/JPEG file into the window.
4. Select the imported layer in the Layers panel. Use the Move tool to drag it. Hold Ctrl while
   dragging to scale it around its center.
5. Change visibility, opacity, or blend mode in the layer panel. Use Layer > Raise or Lower to
   change sibling order.
6. Choose File > Export PNG or Export JPEG to produce a flattened derivative.

The first save creates manifest.json and an images directory. The app writes layer PNGs before
replacing the manifest, so a watcher or external agent sees a complete package.

## Build the MCP server

    dotnet build Windows\tools\Compositor.Mcp\Compositor.Mcp.csproj

The executable is normally:

    Windows\tools\Compositor.Mcp\bin\Debug\net9.0-windows10.0.19041.0\Compositor.Mcp.exe

The server speaks newline-delimited JSON-RPC over standard input and output. It is intended to be
started by an MCP-capable client, not double-clicked. Console status is written to standard error;
protocol responses use standard output.

## Release-shaped build

The source project is currently an unpackaged developer build. A release build can be produced
with:

    dotnet publish Windows\src\Compositor.App\Compositor.App.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64 --self-contained true

This produces a runnable directory, but signing, installer creation, update delivery, and release
hosting are not defined by the Windows port yet. Treat the published directory as an engineering
artifact until a release pipeline is added.

## New project defaults

EditorDocument.Create creates:

- Canvas: 1280 by 800 pixels.
- Resolution: 72 PPI.
- Working color space: sRGB.
- One opaque white Background layer.
- Format version 11 on the first save.

The core library can create a different canvas size for tests or host integrations, but the UI's
New command uses the 1280 by 800 default.
