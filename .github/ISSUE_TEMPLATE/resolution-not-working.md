---
name: Resolution not working
about: Report that the mod is not applied, or that higher resolutions are unavailable
title: ''
labels: bug
assignees: ''
---

**Before you post**
Please attach your BepInEx log file. Without it I cannot tell which code path your
game took, and I cannot reproduce your setup.

- Windows / Proton: `<Rain World folder>/BepInEx/LogOutput.log`
- Linux / SteamOS: `~/.local/share/Steam/steamapps/common/Rain World/BepInEx/LogOutput.log`

If that file does not exist, say so — that means the mod loader never started,
which is a different problem and still useful to know.

**What happened**
A clear description of what you expected and what you got instead.

**Is the mod enabled in Remix?**
The mod must be enabled there before its extra settings appear on the OPTIONS page.

- [ ] Yes, enabled in Remix

**If the REMIX page says "This mod does not have its own Remix interface or configurations"**
That message means the mod did not load at all, not that it has no settings.
This is usually a BepInEx problem. On Linux/SteamOS/Steam Deck/Steam Machine,
set this Steam launch option first:

```
WINEDLLOVERRIDES="winhttp=n,b" %command%
```

- [ ] I set the launch option above (Linux/SteamOS only)

**Which resolutions can you pick right now?**
List what the OPTIONS page actually offers.

**Your setup**
- Device: desktop / laptop / Steam Deck / Steam Machine / other handheld
- OS: Windows / Linux / SteamOS
- Launching through: native / Proton
- Display mode when you open OPTIONS: fullscreen / windowed
- Screen or display resolution:
- Rain World version:
- Other resolution-related mods installed (e.g. Sharpener):

**Anything else**
Screenshots of the OPTIONS page are helpful. Remove or crop anything personal.
