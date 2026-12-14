# Bedrock Voice Chat

Proximity voice chat for **Minecraft: Bedrock Edition**. Players near you sound near you,
players far away fade out, and groups let friends talk across the map. It works on any
world or server you join: Realms, featured servers, friends' worlds and your own BDS.
Nothing has to be installed on the server.

Bedrock Voice Chat is a client mod. It's loaded into the game with DLL injection and draws
its own menu in game. Everyone who wants to talk needs it installed.

> **Status: beta.** Supports Minecraft for Windows **1.26.70**. Minecraft Preview isn't
> supported. A Minecraft update can break the mod until it's ported (see
> [Porting](#porting-to-a-new-minecraft-version)).

## Features

- **Proximity voice:** volume drops with distance and cuts off past 48 blocks. You only
  hear players in the same world as you.
- **Groups:** create or join a named group (with an optional password) to hear each other
  at full volume anywhere in the world.
- **Push to talk or voice activation,** with automatic or manual activation threshold.
- **Clean audio:** RNNoise noise suppression, Speex echo cancellation and automatic gain.
  Opus codec.
- **Per-player volume,** mute and deafen.
- **In-game overlay** in the style of Minecraft's own menus: speaking icons above players'
  heads, player faces, a HUD showing who's talking, and a GUI scale setting.
- **Encrypted:** every packet between you and the relay is encrypted (ECDH P-256 key
  exchange, AES-256-GCM).
- Works with both the DirectX 11 and DirectX 12 renderers.

## Install

### Windows

1. Download the latest zip from [Releases](https://github.com/wimziicals/bedrock-voice-chat/releases)
   and extract the **whole** zip into one folder.
2. Run `BedrockVoiceChat.Launcher.exe`. If Minecraft isn't running, the launcher offers to
   start it and loads voice chat once the game is up.
3. In game, press **V** to open the menu.

**"Windows protected your PC":** the files aren't code-signed, so SmartScreen may warn about
them. Click **More info**, then **Run anyway**. The source is all here; build it yourself if
you'd rather (see [Building from source](#building-from-source)).

**Antivirus warnings:** antivirus software often flags DLL injectors as suspicious.
Compare the hash of your download with the release notes, or scan it on VirusTotal.

### Linux and other injectors

The release includes `BedrockVoiceChat.Loader.dll`, a small loader written in C. Inject it
into Minecraft with any tool that can inject a DLL, and it loads
`BedrockVoiceChat.Client.dll` from its own folder.

This is how to use the mod on Linux setups that run the Windows client (for example
BedrockOnLinux), or with an injector or client you already use:

1. Keep `BedrockVoiceChat.Loader.dll` and `BedrockVoiceChat.Client.dll` in the **same folder**.
2. Inject `BedrockVoiceChat.Loader.dll` into the Minecraft process.
3. Press **V** in game.

## Using it

| Key | Action |
| --- | --- |
| **V** | Open or close the menu |
| Push-to-talk key | Talk, when push to talk is on (set it in Settings → Keys) |
| **End** | Unload voice chat. Restart Minecraft to load it again |

You can rebind every key in Settings. The menu has these pages:

- **Players in voice range:** everyone near you, with their faces, who's speaking, and a
  volume slider for each player.
- **Groups:** create a group, or join an existing one in the world you're in.
- **Settings:** microphone and speaker devices, microphone test, gain, activation
  threshold, noise suppression, echo cancellation, volumes, keys and GUI scale.

## How it works

```
 Minecraft + BVC  ──encrypted UDP──►  relay  ◄──encrypted UDP──  Minecraft + BVC
   (you)                                                            (a friend)
```

1. The client reads a few values from game memory: your position, your gamertag, the world
   you're in and the server address. It reads them with byte-pattern signatures, not
   hardcoded addresses.
2. It sends those values to a **relay** over an encrypted UDP session, along with your
   microphone audio (Opus).
3. The relay forwards your voice only to players in the same world, at a volume set by
   distance, or at full volume to the members of your group.

The client hooks the game's frame presentation to draw the overlay, and briefly takes the
mouse cursor while the menu is open. It doesn't change gameplay, packets sent to the game
server, or anything else in the game.

> Some servers forbid client modifications in their rules. Check before you play.
> This project isn't a cheat and won't help you with one.

### Privacy

- The relay receives your **display name** (your gamertag), your **position**, an ID for
  the **world** you're in, and the **server address**. That's how it decides who can hear
  whom. It keeps none of this on disk.
- The relay forwards your voice only to the players who should hear it. It doesn't record
  audio.
- **Player faces:** your own face comes from your skin in game memory. Other players'
  faces are downloaded from the third-party service `mc-api.io`, by gamertag.
- Settings live in `%LOCALAPPDATA%\BedrockVoiceChat\`. The log file
  `bedrockvoicechat.log` in the same folder helps with bug reports.

## Self-hosting a relay

By default the client connects to the public relay. To run your own for a private
community, see [docs/relay-hosting.md](docs/relay-hosting.md). It's one small binary that
needs one UDP port. Players point the client at it by editing
`%LOCALAPPDATA%\BedrockVoiceChat\relay.cfg`.

## Building from source

**You need:**

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Visual Studio 2022 or newer (Build Tools are enough) with the **Desktop development
  with C++** workload. NativeAOT uses its linker, and the Loader is plain C.

```powershell
git clone https://github.com/wimziicals/bedrock-voice-chat.git
cd bedrock-voice-chat
dotnet publish BedrockVoiceChat.Client   -c Release -o out
dotnet publish BedrockVoiceChat.Launcher -c Release -o out
BedrockVoiceChat.Loader\build.bat
```

- If the NativeAOT link step fails to find Visual Studio, add
  `C:\Program Files (x86)\Microsoft Visual Studio\Installer` (where `vswhere.exe` lives) to
  your `PATH`.
- For the release zip, copy `BedrockVoiceChat.Loader\BedrockVoiceChat.Loader.dll` next to
  the client and launcher in `out`.

### Project layout

| Path | What it is |
| --- | --- |
| `BedrockVoiceChat.Client/` | The mod: a NativeAOT C# DLL injected into Minecraft. Overlay (Dear ImGui on D3D11/D3D12), audio, networking, game memory reads |
| `BedrockVoiceChat.Launcher/` | Windows launcher: finds or starts Minecraft, waits for it, injects the client |
| `BedrockVoiceChat.Loader/` | Tiny C DLL for third-party injectors. Loads the client from its own folder and calls `Init` |
| `BedrockVoiceChat.Relay/` | The voice relay server |
| `docs/` | Relay hosting guide |
| `tools/re/` | Tools for porting to new Minecraft versions |

## Porting to a new Minecraft version

When Minecraft updates, start with the `health:` line in the log. It shows which features
still resolve. [tools/re/README.md](tools/re/README.md) covers the signature checker and
the live memory explorer used for porting.

## Contributing

Bug reports and pull requests are welcome. Please attach your `bedrockvoicechat.log` and
your Minecraft version when you report a bug. Before you open a pull request, read
[CONTRIBUTING.md](CONTRIBUTING.md): it covers the terms your contribution is accepted under.

## License

Copyright (C) 2026 Wimziicals

Bedrock Voice Chat is free software under the
[GNU General Public License v3.0](LICENSE). You can use, study, change and share it.
If you distribute it, modified or not, you must:

- release your complete source code under GPL-3.0 as well,
- keep the copyright and license notices, and
- say that you changed it, if you did.

That means anything built from this code stays open source, including forks and "better"
versions. This is a summary: the [LICENSE](LICENSE) text is what applies.

### Using it in another client

You can include Bedrock Voice Chat in a client that is itself released under GPL-3.0 (or
a compatible license), as long as you follow the terms above.

To include it in a closed-source client, or on terms other than GPL-3.0, you need written
permission from the copyright holder. These permissions are granted case by case. Open an
issue or contact [@wimziicals](https://github.com/wimziicals) to ask. Without that
permission, GPL-3.0 is the only license you have.

## Credits

Built with [Dear ImGui](https://github.com/ocornut/imgui) (through
[cimgui](https://github.com/cimgui/cimgui) and
[Hexa.NET.ImGui](https://github.com/HexaEngine/Hexa.NET.ImGui)),
[Concentus](https://github.com/lostromb/concentus) (Opus),
[RNNoise](https://github.com/xiph/rnnoise), [SpeexDSP](https://github.com/xiph/speexdsp) and
[BouncyCastle](https://github.com/bcgit/bc-csharp). Each one is under its own license.

Not affiliated with or endorsed by Mojang Studios or Microsoft. Minecraft is a trademark
of Mojang Synergies AB.
