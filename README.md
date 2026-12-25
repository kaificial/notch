# Notch

Dynamic Mac notch but for Windows that keeps an eye on your coding agents.

https://github.com/user-attachments/assets/b4a1d424-add6-4ccd-818c-eb193f09aed0

It works with **Claude Code**, **Codex** and **Grok**:

- Watch what every session is doing, and see when it's done.
- Answer permission requests and questions without hunting for the right terminal.
- Stop a session at its next step.
- Control your music: previous, play/pause, next and mute.
- More coming sooon

## Install

1. Download `Notch-Setup.exe` from Releases and run it.
2. Open **Settings → Agents** and press **Connect** for each agent you use.
3. Restart any terminals that were already open.

Codex asks for one more step: run `/hooks` in Codex and trust Notch's hooks. Grok supports watching and stopping only;
its approvals stay in the terminal.

**Disconnect** removes only what Notch added.

## Use

| | |
| --- | --- |
| Open | Click the notch, or press `Win+Alt+N` |
| Hide | `Win+Alt+H` |
| Settings | The gear in the open notch, or the tray icons |

Settings and logs are in `%LOCALAPPDATA%\Notch`.

## Build

You need Windows 11 (22H2 or later) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run --project src/Notch.App   # build and start Notch
dotnet test                          # run the tests
```

| Project | What it is |
| --- | --- |
| `Notch.App` | The WinUI 3 app: the notch, settings and tray icon |
| `Notch.Core` | What the notch shows and when, plus settings. No Windows code |
| `Notch.Agents` | Connects to the agents and tracks their sessions |
| `Notch.Media` | Media controls |
| `Notch.HookShim` | `notch-hook.exe`, the small program agents run to reach Notch |


---

Notch is an independent app. It is not made by or affiliated with Anthropic, OpenAI or xAI. Please don't sue!
