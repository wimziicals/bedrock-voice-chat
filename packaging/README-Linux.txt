Bedrock Voice Chat - Linux and other injectors
==============================================

Proximity voice chat for Minecraft: Bedrock Edition.
Project page, source code and help: https://github.com/wimziicals/bedrock-voice-chat
Full Linux guide: https://github.com/wimziicals/bedrock-voice-chat/blob/main/docs/linux.md

Keep these files together in ONE folder:
  BedrockVoiceChat.Loader.dll     inject THIS one
  BedrockVoiceChat.Client.dll     the mod (the loader finds it next to itself)

Why a loader?
  Some injectors only load a DLL and never call its start function. The loader starts the
  mod for you, so it works with any tool that can inject a DLL.

Setup (BedrockOnLinux)
  1. Put both DLLs in one folder, for example ~/bvc/
  2. Use BedrockOnLinux's DEFAULT renderer. The overlay doesn't appear with the
     Legacy / WineD3D renderer.
  3. Use the AppImage / native install. The Flatpak build sandboxes the game and can't be
     injected.
  4. Start Minecraft and wait for the main menu. Don't inject on the loading screen.
  5. Inject BedrockVoiceChat.Loader.dll (not the Client) with BedrockOnLinux's
     client-DLL setting or its "Inject a client DLL" button.
  6. Press V in game to open the menu.

Default keys: V menu, B push to talk, M mute, N deafen, End unload.

Did it work?
  A log is written inside the Wine prefix, for a default AppImage install usually:
  ~/.local/share/bedrock-on-linux/compatdata/pfx/drive_c/users/steamuser/AppData/Local/BedrockVoiceChat/bedrockvoicechat.log
  If it exists and starts with "BedrockVoiceChat init", the loader worked. If it's missing,
  the injection didn't happen: check the install type and inject after the menu appears.

Licensed under the GNU GPL v3.0 (LICENSE.txt). Third-party notices: THIRD-PARTY-NOTICES.txt.
Not affiliated with Mojang Studios or Microsoft.
