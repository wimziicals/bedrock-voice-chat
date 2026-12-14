# Hosting your own relay

The client connects to a public relay by default. You can run your own relay for a
private community. It's a single small binary that needs one UDP port.

## How it works

- Every client opens an encrypted UDP session to the relay: an ECDH P-256 handshake, then
  AES-256-GCM on every packet. Clients dial out, so players never need to forward ports.
- Each client reports its own position and a key for the world it's in. The relay sends
  your voice to players in the same world, at a volume based on distance (silent past 48 blocks).
- Groups are separate from proximity: members of the same group hear each other at full
  volume wherever they are in that world. Groups can have a password.
- An optional shared key (`BVC_KEY`) is mixed into the encryption keys. With one set,
  only clients that have the same key can connect.

## Build

The relay is .NET 10 with NativeAOT. Build it on the OS you'll run it on.

Linux (needs the .NET 10 SDK, `clang` and `zlib1g-dev`):

```sh
dotnet publish BedrockVoiceChat.Relay -c Release -r linux-x64 -o out/relay
```

Windows:

```powershell
dotnet publish BedrockVoiceChat.Relay -c Release -o out/relay
```

## Run

```sh
./BedrockVoiceChat.Relay [port] [key]
```

| Setting | Argument | Environment variable | Default |
| --- | --- | --- | --- |
| UDP port | 1st | `BVC_VOICE_PORT` | `24454` |
| Shared key | 2nd | `BVC_KEY` | none (anyone can connect) |

Open the UDP port in your firewall and in your host's security group.

### systemd (Linux)

`/etc/systemd/system/bvc-relay.service`:

```ini
[Unit]
Description=Bedrock Voice Chat relay
After=network.target

[Service]
User=bvc
WorkingDirectory=/opt/bvc
Environment=BVC_VOICE_PORT=24454
# Environment=BVC_KEY=your-shared-key
ExecStart=/opt/bvc/BedrockVoiceChat.Relay
Restart=always
RestartSec=3

[Install]
WantedBy=multi-user.target
```

```sh
sudo useradd -r -s /usr/sbin/nologin bvc
sudo mkdir -p /opt/bvc && sudo cp out/relay/BedrockVoiceChat.Relay /opt/bvc/
sudo chown -R bvc:bvc /opt/bvc
sudo systemctl daemon-reload && sudo systemctl enable --now bvc-relay
sudo ufw allow 24454/udp
```

You should see `BedrockVoiceChat relay listening on udp/24454` in `journalctl -u bvc-relay`.

## Point clients at it

Each player edits `%LOCALAPPDATA%\BedrockVoiceChat\relay.cfg`. The file is created on
first run:

```
relay.example.com:24454
your-shared-key
```

Line 1 is the relay address and line 2 is the key (leave it empty if there's none). Then
restart Minecraft.
