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

1. Download `BedrockVoiceChat-<version>-Windows.zip` from
   [Releases](https://github.com/wimziicals/bedrock-voice-chat/releases) and extract the
   **whole** zip into one folder.
2. Run `BedrockVoiceChat.Launcher.exe`. If Minecraft isn't running, the launcher offers to
   start it and loads voice chat once the game is up.
3. In game, press **V** to open the menu.

**"Windows protected your PC":** the files aren't code-signed yet (see
[Code signing policy](#code-signing-policy)), so SmartScreen may warn about them. Click
**More info**, then **Run anyway**. The source is all here; build it yourself if you'd
rather (see [Building from source](#building-from-source)).

**Antivirus warnings:** antivirus software often flags DLL injectors as suspicious. Every
release is built from this repository by GitHub Actions and lists the SHA-256 hash of each
file in `SHA256SUMS.txt`. Compare your download against it, or scan it on VirusTotal.

### Linux and other injectors

The release includes `BedrockVoiceChat.Loader.dll`, a small loader written in C. Inject it
into Minecraft with any tool that can inject a DLL, and it loads
`BedrockVoiceChat.Client.dll` from its own folder.

This is how to use the mod on Linux setups that run the Windows client (for example
BedrockOnLinux), or with an injector or client you already use:

1. Download `BedrockVoiceChat-<version>-Linux.zip` from
   [Releases](https://github.com/wimziicals/bedrock-voice-chat/releases).
2. Keep `BedrockVoiceChat.Loader.dll` and `BedrockVoiceChat.Client.dll` in the **same folder**.
3. Inject `BedrockVoiceChat.Loader.dll` into the Minecraft process.
4. Press **V** in game.

For BedrockOnLinux settings and troubleshooting, see [docs/linux.md](docs/linux.md).

## Using it

| Key | Action |
| --- | --- |
| **V** | Open or close the menu |
| **B** | Push to talk, when push to talk is on |
| **M** | Mute |
| **N** | Deafen |
| **End** | Unload voice chat. Restart Minecraft to load it again |

You can rebind every key in Settings → Keys. The menu has these pages:

- **Players in voice range:** everyone near you, with their faces, who's speaking, and a
  volume slider for each player.
- **Groups:** create a group, or join an existing one in the world you're in.
- **Settings:** microphone and speaker devices, microphone test, gain, activation
  threshold, noise suppression, echo cancellation, volumes, GUI scale, privacy and keys.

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

### Privacy policy

Bedrock Voice Chat sends data over the network only to do what it's for: carry voice
between players.

**Sent to the voice relay** (the public relay by default, or the one you set in
`relay.cfg`), inside the encrypted session:

- your **display name** (your gamertag),
- your **position** in the world,
- an ID for the **world** you're in and the **server address**,
- your **microphone audio**, while you're talking and not muted.

The relay uses these only to decide who hears whom and to forward your voice to them. It
doesn't record audio and doesn't store any of this data on disk. It's needed for voice
chat to work at all, so the way to avoid sending it is to not run the mod, or to host your
own relay (see [Self-hosting a relay](#self-hosting-a-relay)).

**Sent to `mc-api.io`** (a third-party service with its own privacy policy): the gamertags
of other players, to download their faces for the menu. Turn this off in
**Settings → Privacy → Download Player Faces**. Players then show their initial instead.
Your own face always comes from your skin in game memory.

**Kept on your computer:** settings and the log live in `%LOCALAPPDATA%\BedrockVoiceChat\`.
Nothing is sent anywhere else, and there is no analytics or tracking.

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
./tools/package.ps1 -Version 1.0.0-dev
```

This builds the client, launcher and loader and writes the Windows and Linux zips plus
`SHA256SUMS.txt` to `dist/`, exactly like the release workflow does.

To build one project on its own, use `dotnet publish BedrockVoiceChat.Client -c Release`
(or `.Launcher`, `.Relay`), or `BedrockVoiceChat.Loader\build.bat` for the loader. If the
NativeAOT link step can't find Visual Studio, add
`C:\Program Files (x86)\Microsoft Visual Studio\Installer` (where `vswhere.exe` lives) to
your `PATH`.

### Making a release

Push a version tag. GitHub Actions builds the zips and creates a **draft** release with
them:

```powershell
git tag v1.0.0-beta.5
git push origin v1.0.0-beta.5
```

Check the draft on the Releases page, edit the notes, then publish it. Once published, it
becomes the **Latest** release shown on the repo's home page, betas included. For a test build
you don't want featured, tick **Set as a pre-release** on the draft before publishing.

### Project layout

| Path | What it is |
| --- | --- |
| `BedrockVoiceChat.Client/` | The mod: a NativeAOT C# DLL injected into Minecraft. Overlay (Dear ImGui on D3D11/D3D12), audio, networking, game memory reads |
| `BedrockVoiceChat.Launcher/` | Windows launcher: finds or starts Minecraft, waits for it, injects the client |
| `BedrockVoiceChat.Loader/` | Tiny C DLL for third-party injectors. Loads the client from its own folder and calls `Init` |
| `BedrockVoiceChat.Relay/` | The voice relay server |
| `docs/` | Linux guide and relay hosting guide |
| `packaging/` | Readmes that go inside the release zips |
| `tools/package.ps1` | Builds and packages a release (also used by GitHub Actions) |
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
permission from the copyright holder. These permissions are granted case by case and are
always **free of charge**. Open an issue or contact [@wimziicals](https://github.com/wimziicals)
to ask. Without that
permission, GPL-3.0 is the only license you have.

## Code signing policy

Release files are built from this repository's source by
[GitHub Actions](.github/workflows/release.yml), and each release lists the SHA-256 hash of
every file.

Releases are **not code-signed yet**. We've applied for free code signing for open-source
projects from the SignPath Foundation. If it's approved, this section will name the
signing service and certificate, and releases will be signed from then on.

**Team roles:**

- Committers and reviewers: [@wimziicals](https://github.com/wimziicals)
- Approvers (who approve each release for signing): [@wimziicals](https://github.com/wimziicals)

Every change from outside the team goes through a reviewed pull request. See the
[privacy policy](#privacy-policy) for what the software sends over the network.

## Credits

Built with [Dear ImGui](https://github.com/ocornut/imgui) (through
[cimgui](https://github.com/cimgui/cimgui) and
[Hexa.NET.ImGui](https://github.com/HexaEngine/Hexa.NET.ImGui)),
[Concentus](https://github.com/lostromb/concentus) (Opus),
[RNNoise](https://github.com/xiph/rnnoise), [SpeexDSP](https://github.com/xiph/speexdsp) and
[BouncyCastle](https://github.com/bcgit/bc-csharp). Fonts are rendered with FreeType. Each
one is under its own license; see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Not affiliated with or endorsed by Mojang Studios or Microsoft. Minecraft is a trademark
of Mojang Synergies AB.
