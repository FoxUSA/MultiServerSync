<div align="center">

<img src="images/fox.png" width="96" alt="MultiServerSync logo">

# MultiServerSync

**Files and commands on every server at once.**

Check the servers — and push files or run a command on all of them with one click. Every server reports back separately.

[![Download .zip](https://img.shields.io/badge/Download-multiserversync.zip-2ea44f?style=for-the-badge)](https://byfox.dev/data/multiserversync/multiserversync.zip)
[![Website](https://img.shields.io/badge/Website-byfox.dev-4ecdc4?style=for-the-badge)](https://byfox.dev/multiserversync/)

![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?logo=windows)
![SSH / SFTP](https://img.shields.io/badge/SSH%20%2F%20SFTP-Linux%20servers-444)
![Free](https://img.shields.io/badge/price-free-2ea44f)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

**English** · [Русский](README.ru.md)

</div>

<p align="center">
<a href="images/multiserversync-copy.png"><img src="images/multiserversync-copy.png" height="140" alt="Copying"></a>
<a href="images/multiserversync-copy-output.png"><img src="images/multiserversync-copy-output.png" height="140" alt="Copy output"></a>
<a href="images/multiserversync-command.png"><img src="images/multiserversync-command.png" height="140" alt="Command"></a>
<a href="images/multiserversync-command-output.png"><img src="images/multiserversync-command-output.png" height="140" alt="Command output"></a>
<a href="images/multiserversync-servers.png"><img src="images/multiserversync-servers.png" height="140" alt="Servers"></a>
<a href="images/multiserversync-tabs.png"><img src="images/multiserversync-tabs.png" height="140" alt="All tabs"></a>
</p>

## What it's for

- **Hundreds of routes, one click.** A tab is a scenario: "this folder → there, on these servers", "that file → elsewhere". **Run** with the **Everywhere** switch fires every tab at once.
- **Copy, then run commands.** A switch on a copy tab: after a successful upload its commands run — only on the servers where the copy went through.
- **Commands in parallel.** Command tabs run side by side — even different commands on the same server: logs in one, restart in another.
- **Fast copy, verified twice.** SHA-256 before sending — identical files stay put; after — proof everything arrived intact.
- **No wrong server.** Smart mode remembers where each command and tab usually goes and asks before an unusual target.

Add your servers once. After that: check the ones you need, pick files or type a command, press **Run**.

- **Copy to every server** — files and folders go to the checked servers in parallel. A dropped connection never leaves a truncated file: each file is swapped in whole. Failed servers are retried in one click. A file deleted from disk counts down 60 seconds in its row before it leaves the list — if it comes back, the row stays.
- **Many streams** — small files travel as compressed tar batches over three streams, large files in chunks over four connections. No rsync needed on the server.
- **Only what changed** — compare by modification time or by SHA-256: matching files aren't sent. Checksums can be verified again after copying. **Compare** checks a tab against the server by the same rules and copies nothing: the status says whether they match, the output lists what is missing and what differs, plus what else sits on the server in the ticked folders.
- **Mark what's not uploaded** — while the switch is on, only what hasn't been copied yet or has changed since the last copy stays ticked, and copied files lose their tick on their own; turning it off brings your previous ticks back. It never contacts the server: it compares dates on your PC. While it is on, copying and Compare also skip checksums of files unchanged since the last successful upload to that server. Download has the same switch for what hasn't been downloaded.
- **Permissions, owner and date stay put** — a replaced file keeps its permissions and owner, a new one takes them from the folder it lands in.
- **Download** — from servers to your PC the same way: only what changed, checksum check; from several servers — each into its own subfolder. Sizes and dates in the list refresh from the servers on their own.
- **Explorer** — two large panes, your PC and a server, like WinSCP: Enter, F2, F5 copy, Del, or drag files between panes and out to Windows Explorer; as many tabs as you like. Create, rename, delete, copy and move show up at once, like on your PC, while the server works in the background: rows it is still busy with are dimmed, actions on one folder queue up, and entering a folder that is still being created simply waits for it; Enter confirms a delete. Permissions and owner change only in the Properties window. A server file opens in any Windows app and goes back on save. **Compare with the other pane** checks the clicked row, or everything ticked, against same-named files in the other pane by SHA-256, skipping exclusions. The filter mask hides files and folders alike; the server's name and address sit right above its pane. The right pane can also be this computer — two local folders side by side, with the same copy and Compare. If a mask, folder search or type-ahead finds nothing, the same keys are tried in the other keyboard layout (Russian ↔ English).
- **Edit in place** — configs and scripts open in a built-in editor with line numbers, highlighting and find/replace. Encoding, line endings, owner and permissions stay as they were; the file is checked by SHA-256 after saving.
- **Monitoring** — processor, memory, disk and network of any server: **Now** every 10 seconds, plus history for an hour, a day, 7, 30 and 90 days. History comes from what the server already keeps (sysstat), or from a tiny collector the app installs in one click (sh + awk, a systemd service, under 1 MB). Each card has the big number, a smooth chart with the peak marked, and the average and peak for the period with the shift against the previous one; hover the chart for values. All servers are polled in the background from startup and history is cached, so the section opens at once. Any server can move to a window of its own. Disk shows the whole storage device — a disk, a router's flash, a USB stick or an SD card — and what it is made of. A bell on a card sounds an alert when it turns red and brings that server's window to the front; it clears only below 85% and rings again no sooner than 5 minutes later.
- **Exclusions** — masks like `node_modules` and `*.log` stay out both ways. Each tab has its own, and global ones apply to every copy, Explorer and download tab; **Standard set** adds OS and editor junk, Python and JavaScript caches and `.git` in one click. Masks understand `/build` — root only, `cache/` — folders only, `.env` — together with `.env.local`; the output shows how much was filtered out and by which masks. The exclusions window shows how each mask is read and how many files it drops; an **Include** field and an Explorer view with ticks pick exactly what goes.
- **Commands and scripts** — several commands in one tab run in turn: the next one after the previous succeeds. A script of any length goes whole through stdin; answer `[Y/n]` from the app, the sudo password is supplied for you. Favourites open in one window from every section, with folders on the left; **History** keeps a tab's commands without repeats, and any of them drags into favourites.
- **Several windows on one tab** — on Copy and Download each window has its own files, path and options. All windows share one table, each under a header that folds its rows away; **Different servers** gives every window servers of its own. On each server they run in turn, with a journal row per window; if a window fails, the ones below it don't start on that server.
- **Terminal on the page** — Copy and Download have a command box of their own. It runs on the checked servers without copying, and output, Auto Copy, Auto Copy & Paste and "Clipboard .txt" work just as on the Command page. Commands after copying are edited in a window of their own that stays open next to the app; running from it works like this box, with its own history.
- **PowerShell** — the Command section also runs PowerShell on this computer (the PowerShell row at the bottom of the left panel), in a real Windows console: `ssh` asks for its password, `diskpart` and `netsh` hold a dialog. While such a session is open, the command box flips into an answer box; every answer is its own journal row, and "auto" copies its output as soon as the prompt is back. PowerShell is a switch on any Command tab and each tab remembers it; favourites are its own. Admin mode runs the commands as administrator after one UAC prompt; if the app itself was started as administrator, turning it off runs them with ordinary user rights. Spinners and progress bars (winget, pip) redraw one line, as in the console, instead of filling the output with frames.
- **Each server's output** — live and separate, highlighted, with a zoom for larger text. Runs started within a few minutes of each other stack up in one journal; tick "Keep log" and the tab keeps them all. The latest run is on top, runs are separated by a line, and each ends with a line: local date, time and how long it took. Actions are written to the journal and the history too, as a row of the server, "Computer" or "App": creating, deleting, tabs, exclusions; the gear next to Journal / History sets what gets written. The journal and the history survive a restart of the program. Commands after copying get a row each — copy, #1, #2 — shown as soon as copying starts, with their own status and output. Every row has its own stop: a waiting command is cancelled together with the ones below it; **Stop** at the top halts the whole tab. Explorer copies run side by side, waiting only when their paths overlap. Copy progress with time left.
- **Logs where you need them** — with Auto Copy ticked, the output goes to the clipboard by itself when a run finishes: one server's output, or all servers' when there are several. Auto Copy & Paste does the same and also puts it into the next input box you click in another app and sends it with Enter; only one of the two can be on. A long log goes as a .txt file ("Clipboard .txt", for the copy buttons too) or with the middle cut out. The runs table can move to a window of its own, the bottom panel folds down to its tab row with a button in its corner, and the app reopens where you left it.
- **See what's wrong** — a persistent notice when commands after copying won't run because the tab is empty. Errors in plain words.
- **Tabs for different jobs** — each tab has its own servers, files, path and command. The **Everywhere** switch starts all tabs of a section at once; the result shows on the tab labels, and a frame on a tab or section button shows where work is running and where it failed. Checked servers are highlighted, and the server label above the page opens their list. Tabs you rarely need go to an archive strip with a right-click and keep working there. A lock next to a target server pins the tab to it: other servers and sets fade out until you unlock.
- **Undo and redo** — arrows on the page, or Ctrl+Z and Ctrl+Y, step back through actions on a tab: paths, windows, options, commands. Every tab has its own memory, except in Explorer. A closed or renamed tab comes back with an icon in the section row.
- **Connection** — OpenSSH and PuTTY keys or a password, login through a jump host. Many windows hitting one server at once log in a few at a time, and a login the server drops is retried. Servers are two set tables side by side: drag a server to reorder it or drop it on the other set (Ctrl — copy). The server's host key is remembered — a swap gets noticed. Each server entry keeps its own host key, so two routers on the same default address are two servers, not a spoof. Works with routers and BusyBox systems without bash. Each server shows its country and city (GeoLite2 data by MaxMind). **Import** brings servers in from `~/.ssh/config`, PuTTY and WinSCP sessions, without passwords.
- **Passwords encrypted** — under your Windows account or with a master password.
- **Dark and light themes** — switched with an icon in the title bar; by default the app follows Windows.
- **Smart mode** — asks if a command or copy is about to run on a server it doesn't usually go to.

## Get started

1. Unpack the [archive](https://byfox.dev/data/multiserversync/multiserversync.zip)
2. Run `Multi Server Sync.exe`
3. Add your servers — and check where to send

Windows 10 / 11 (x64), requires [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Free, open source, no telemetry.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/FoxUSA/MultiServerSync.git
cd MultiServerSync
powershell -ExecutionPolicy Bypass -File .\Data\build.ps1
```

The launcher `Multi Server Sync.exe` appears in the repository root, the program in `Data`, your settings in `UserData`. Sources: `Data/src/App` (the program, WPF + [WPF UI](https://github.com/lepoco/wpfui), [SSH.NET](https://github.com/sshnet/SSH.NET), [AvalonEdit](https://github.com/icsharpcode/AvalonEdit)) and `Data/src/Launcher`. Developer notes (in Russian): [Data/README.md](Data/README.md).

## License

[GPL-3.0](LICENSE) — use, change and share freely; programs built on this code must stay open source too.

---

<sub>Keywords: multi-server SSH, SFTP sync, deploy files to multiple servers, run a command on many servers, parallel SSH, download from multiple servers, two-pane SFTP explorer, Windows SSH tool.</sub>
