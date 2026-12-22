# Web Archives for Windows

A native Windows app for reading offline **ZIM archives**, the format used to package whole websites
(Wikipedia, Wiktionary, Stack Exchange and more) so you can read them with no internet connection.

This is the Windows version of my GTK4 app [WebArchive](https://github.com/mhhemati0/WebArchive),
rebuilt with WinUI 3 so it looks and behaves like a normal Windows app.

## Features

- **Read ZIM archives** in tabs, with page zoom, dark article mode, find in page and print.
- **Full-text search** inside an archive, using libzim's built-in index.
- **Bookmarks and history** for every archive, in a Reading panel you can open over the page, with a table of contents.
- **Kiwix library browser**: search the public [Kiwix](https://library.kiwix.org) catalog, filter by language and category,
  and download archives. Downloads can be paused and resumed.
- **Picks up where you left off**: reopens your tabs and your reading position.
- **No server needed**: archives are read directly from the file, with no `kiwix-serve` running in the background.

## Why

I wanted the offline reading experience I built on Linux on my Windows PC too, without running a local server
and with a proper native interface.

## Install

Get it from the Microsoft Store, or download the zip from the Releases page and run `WebArchive.exe`.
Archives are downloaded from inside the app or opened from any folder you choose in Settings.

## Build from source

You need Windows 10 (1809 or newer) or Windows 11, Visual Studio 2022 with the C++ and .NET desktop workloads,
the .NET 10 SDK, CMake and Git.

```powershell
# once, and again whenever native\zim_bridge.cpp changes: build the libzim bridge
powershell -ExecutionPolicy Bypass -File .\scripts\setup-native.ps1

# run the app
winapp run
```

`dotnet build src -c Release -p:Platform=x64` works too. vcpkg must live in a path without spaces
(the script uses `C:\vcpkg`).

To make release builds:

```powershell
.\scripts\publish.ps1              # self-contained build and zip in dist\
.\scripts\publish.ps1 -Installer   # also an installer (needs Inno Setup 6)
.\scripts\package-store.ps1        # Microsoft Store package (.msix); add -Test to install a signed test copy
```

## How it's built

The UI is C# and WinUI 3 (Windows App SDK). Articles are shown in WebView2 and served from the archive by a
request handler. A small C++ library, `ZimBridge.dll` (in `native\`), wraps libzim and Xapian, and the app calls it
through P/Invoke. Settings, bookmarks and history are stored as JSON in `%LOCALAPPDATA%\WebArchive`.

```
src/      app code: Pages, Dialogs, Core (archives, downloads, state), UI helpers
native/   the libzim bridge and its build files
scripts/  build, publish and packaging scripts
store/    Microsoft Store manifest and logos
```

## License

GPL-3.0-or-later, see `LICENSE`. Copyright (C) 2026 MH Hemati. libzim and Xapian are GPL-2.0-or-later;
other bundled components are listed in `THIRD-PARTY.md`. Privacy: see `PRIVACY.md`.
