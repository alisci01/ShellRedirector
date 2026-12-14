# ShellRedirector
simple windows program meant to be a shell 'replacement'

Settings live in `%LOCALAPPDATA%\ShellRedirector\settings.json` (see `settings.sample.json` for the format).

## First run

When there's no `settings.json` yet, ShellRedirector asks whether the monitors that are connected
right now should boot into Steam Big Picture mode. Answering Yes writes them into a
"Steam Big Picture" entry and launches it on that same logon; answering No writes an empty
settings file, so every logon just starts the normal Windows shell.

The prompt is skipped when no monitors are detected (headless or RDP session), so it shows up on a
later run once a monitor is actually plugged in.

## Where Steam is

New "Steam Big Picture" entries are written with the path Steam records for itself in
`HKEY_CURRENT_USER\Software\Valve\Steam\SteamExe`, falling back to
`C:\Program Files (x86)\Steam\steam.exe` when that value isn't there (Steam hasn't been launched
yet, or isn't installed). Existing entries are never rewritten, so a path you've edited by hand is
left alone.
