# Linux and other injectors

Bedrock Voice Chat runs inside the Windows version of Minecraft. On Linux, that means a
setup that runs the Windows client, such as BedrockOnLinux. The same steps work with any
injector or client on Windows that can inject a DLL.

## The loader

Some injectors only load a DLL and never call its start function, so the mod would load
but never start. `BedrockVoiceChat.Loader.dll` fixes that: you inject the loader, and it
loads `BedrockVoiceChat.Client.dll` from its own folder and starts it.

Download the **Linux** zip from
[Releases](https://github.com/wimziicals/bedrock-voice-chat/releases). It contains both DLLs.

## Setup with BedrockOnLinux

1. Put `BedrockVoiceChat.Loader.dll` and `BedrockVoiceChat.Client.dll` in the same folder,
   for example `~/bvc/`.
2. Use BedrockOnLinux's **default** renderer. The overlay doesn't appear with the
   Legacy / WineD3D renderer.
3. Use the **AppImage / native** install. The Flatpak build sandboxes the game, so it
   can't be injected.
4. Start Minecraft and wait for the main menu. Don't inject on the loading screen.
5. Inject **`BedrockVoiceChat.Loader.dll`** (not the Client) with BedrockOnLinux's
   client-DLL setting or its **Inject a client DLL** button.
6. Press **V** in game to open the menu.

## Did it work?

The mod writes its log inside the Wine prefix. For a default AppImage install it's
usually at:

```
~/.local/share/bedrock-on-linux/compatdata/pfx/drive_c/users/steamuser/AppData/Local/BedrockVoiceChat/bedrockvoicechat.log
```

- **The log exists and starts with `BedrockVoiceChat init`:** the loader worked.
- **The log is missing:** the injection didn't happen. Check that you're on the AppImage
  build and that you injected after the main menu appeared.
- **Stuck on "Connecting":** the top of the menu shows a status line such as
  `Connecting...  sent 14`. Hover it to see more detail, and include that text and the log
  when you open an issue.

Settings live next to the log, in the same `BedrockVoiceChat` folder.
