# Opus Explorer

A file manager for Windows with two panes, tabs, movable toolbars and a job queue. It follows the way of working of Directory Opus 12, written from scratch in C#.

**Beta.** It is in daily use, but so far only on one Windows 11 computer. It moves and deletes files, so please have a backup, and report what does not work.

![Two panes with thumbnails and details](docs/main.png)

## Highlights

### Copying you can follow
- One bar for the current file and one for the whole job, both with percentage, plus speed graph and remaining time.
- Further jobs wait in a queue. Move them up, start them at once or cancel them.
- Pause, or skip only the current file.
- Files are copied under a temporary name and renamed when they are complete. A cancelled copy leaves no half files, and an existing file stays intact until its replacement is finished.

![Progress window with queue](docs/jobs.png)

### Archives are folders
Open ZIP, 7z, RAR and many other archives like a folder. Copy out, search, view and drag files into other programs. ZIP and 7z can also be changed: add, delete, rename, or edit a file inside and have it put back.

### A sleeping NAS does not block anything
Every folder is read in the background. When a network drive does not respond, the program offers to send a Wake-on-LAN packet, waits for the computer and opens the folder by itself.

### Opens the folders of other programs
"Show in folder", Win+E and a double-click on the empty desktop come here instead of Windows Explorer. This is switched on at first, see [Good to know](#good-to-know).

## Everything it does

**Looking around**
- Two panes, stacked or side by side, each with folder tree, tabs, history and favourites
- Several windows, with drag and drop between them and to and from other programs
- Tabs that can be locked, tab groups
- Details, list, icons, tiles and thumbnails, also of videos; sorting and grouping; saved formats for folders
- Folders of pictures and videos open as thumbnails by themselves
- Phones and cameras connected by USB: browse with thumbnails, view, copy, move, rename and delete
- Viewer for pictures, text, PDF and everything Windows has a preview for
- Flat view, quick filter, folder sizes, network computers

**Working with files**
- Copy, move, rename, bulk rename with preview, shortcuts
- Undo for copying, moving, renaming and new folders
- Find by name, contents, size and date, also with And/Or/Not and inside archives; results can be used like a folder
- Find duplicates by contents
- Collections: lists of files from different places
- Administrator rights only for the one action that needs them, the program itself runs without

**Making it yours**
- Toolbars can be moved to all four sides and edited with the right mouse button, with your own program and folder buttons
- Hotkeys, colours and text size can be changed

No account, no advertising, no usage data, and no log unless you switch it on in Settings > General for troubleshooting. The program only uses your local network: for shared folders, and for Wake-on-LAN.

## Install

You need 64-bit Windows and the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0). It was only tested with Windows 11.

1. Download the ZIP from [Releases](../../releases) and unpack it.
2. Start `UPDATE_OPUS_EXPLORER.bat`. It asks for administrator rights and installs to `C:\Program Files\Opus Explorer`. The program is not signed, so Windows may warn about an unknown publisher.

**To update**, do the same with the new ZIP.
**To remove it**, use Installed apps in the Windows settings. Your settings stay in `%APPDATA%\Opus Explorer`.

**To try it without installing**, start `out-new\OpusExplorer.exe` from the ZIP. Before you delete that folder, switch off "Open the folders of other programs here" and "Double-click on the desktop" in Settings > General. Otherwise Windows looks for a program that is gone.

**More video thumbnails:** put an `ffmpeg.exe` into the `tools` folder beside the program. Without it, videos Windows cannot read show an icon.

## Good to know

- **It takes over folder opening at the first start.** The previous state is saved and comes back when you switch it off in Settings > General or uninstall.
- **Beside Directory Opus:** the two run together. At the first start it takes over your program buttons and only reads your Opus settings for that. If Opus catches folders first, the program asks whether to switch that part off; it is restored together with the rest.
- **Links and junctions** are never followed when copying, moving or deleting. They are listed at the end.
- **Phones:** only tested with one Android phone, so copy before you move or delete there. A phone has no recycle bin, deleting is final. iPhones should only offer photos and videos for viewing and copying to the computer; that is untested.
- **Not undoable:** everything that changes a phone, permanent deletion, overwritten files and changes inside archives.
- **Missing compared to Directory Opus:** among other things synchronizing, FTP, slideshow, labels, metadata editing and scripting.
- Programs that start `explorer.exe` directly still open Windows Explorer.

## Build it yourself

With the .NET 10 SDK on Windows:

```
dotnet test tests/Core.Tests -c Release
dotnet publish src/App/App.csproj -c Release -o out-new
UPDATE_OPUS_EXPLORER.bat
```

`src/Core` holds everything that touches files, with tests. `src/App` is the WinForms program. To try things safely, start it with `--data <folder>`: it then uses its own settings and leaves the entries for folder opening alone.

## Legal

This is an independent project. It is not connected to or endorsed by GPSoftware, the makers of Directory Opus, and contains none of their code, icons or other files. Directory Opus is a trademark of its owner.

## Licence

[GPL-3.0](LICENSE). The bundled 7-Zip has its own licence, see [THIRD-PARTY.md](THIRD-PARTY.md).
