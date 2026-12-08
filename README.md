# FolderMover

A small Windows tray app that watches folders and moves new files into other folders by their extension —
for example every `.pdf` that lands in Downloads goes to Documents\PDFs.

## Get the app

Download `FolderMover.exe` from the [latest release](../../releases/latest). It's one file and needs nothing
installed. Put it somewhere permanent and run it. Windows may show a SmartScreen warning because the file isn't
code-signed: choose **More info → Run anyway**.

## Use it

- **Add** a rule: the folder to watch, the extensions (`pdf, docx, jpg`), and where they go.
- Files are moved as soon as they arrive, and every few seconds the folders are checked again.
- Closing the window keeps it running in the tray (you can turn that off). Right-click the tray icon to
  move files now, pause watching, check for updates or exit.
- **Start with Windows** starts it in the tray when you sign in.

## Use the same settings on another PC

Click **Export / Import ▾ → Export settings to a file…** and save the file (a USB stick, OneDrive, email…).
On the other PC, choose **Export / Import ▾ → Import settings from a file…** and pick it. You can replace that
PC's rules and options, or just add the rules it doesn't have yet.

Folders inside your user folder (Downloads, Documents, …) follow you even if your Windows user name differs
between the PCs. If a watched folder doesn't exist on the new PC (another drive, say), the import tells you which
rules to edit. Your previous settings are kept in `%APPDATA%\FolderMover\settings.before-import.json`.

## Updates

From version 1.1.0 on, FolderMover updates itself. A little after it starts (and once a day), it checks GitHub
for a newer release; if there is one, a note pops up by the clock. Click the note, or **Update to …** in the tray
menu, and it swaps in the new version and restarts in the tray. **Check for updates** checks right away.
If FolderMover is in a folder that needs administrator rights, such as Program Files, Windows asks for
permission once per update.

## Build

```bash
dotnet publish src/FolderMover.csproj -c Release -o out
```

Tests: `dotnet run --project tests/EngineTests.csproj`. Every push builds the exe and runs the tests on GitHub
Actions; a new `<Version>` in `src/FolderMover.csproj` pushed to `main` is published as a release.
