# Porting to a new Minecraft version

The client reads a few things from game memory: the local player's position, the world
and server, player names and skins, the camera, and the actor list. It finds all of them
with byte-pattern signatures and small struct offsets, never hardcoded addresses. A
Minecraft update can still break a signature or move an offset. These tools find what
broke.

## 1. Read the health line

Inject into the new version, join a world and wait about 15 seconds, then search
`%LOCALAPPDATA%\BedrockVoiceChat\bedrockvoicechat.log` for `health:`. It lists every
version-sensitive feature as `ok` or `FAIL`.

For more detail, build the diagnostics client:

```powershell
dotnet publish BedrockVoiceChat.Client -c Release -p:BvcDiag=true
```

It also writes `%LOCALAPPDATA%\BedrockVoiceChat\diag.log`.

## 2. Check signatures offline: `sigdoctor.py`

It reads every `Sig*` signature straight from `BedrockVoiceChat.Client/*.cs` and reports
how many times each one matches the new `Minecraft.Windows.exe`. The client needs exactly
1 match for each.

```powershell
python -m venv .venv
.venv\Scripts\python.exe -m pip install -r requirements.txt
.venv\Scripts\python.exe -I sigdoctor.py path\to\Minecraft.Windows.exe
.venv\Scripts\python.exe -I sigdoctor.py path\to\Minecraft.Windows.exe --find "48 8B ? ? 00"
.venv\Scripts\python.exe -I sigdoctor.py path\to\Minecraft.Windows.exe --disasm 0x1234ABC
```

Copy each game build you work against into `bin/<version>/` (it's gitignored) so the next
port can compare old and new code. Never commit game binaries.

## 3. Explore live: `memprobe.py`

A read-only reader that runs outside the game. It opens the running game with
`PROCESS_VM_READ` only (no writes, no injection), so you can test offset chains without
rebuilding or restarting Minecraft.

```powershell
.venv\Scripts\python.exe -I memprobe.py chain
```

A technique that works: heap-scan for your own known coordinates or gamertag to find the
player object, then walk back to its owner.

## Notes

- `struct-map.md`: member chains for the classes the client reads, and the projects the
  layouts come from (LeviLamina, Amethyst). The numbers in it are from 1.26.62. The live
  values are the constants in the client source, each commented with its previous value.
- After an update, the actor list feeds the audio gate that drops peers who aren't in the
  list. A regression there mutes real players, so check `players=N named=N` on a busy server.
- `End` unhooks the mod, but the DLL stays loaded. Restart Minecraft between test builds.
