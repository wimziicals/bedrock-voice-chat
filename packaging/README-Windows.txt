Bedrock Voice Chat - Windows
============================

Proximity voice chat for Minecraft: Bedrock Edition.
Project page, source code and help: https://github.com/wimziicals/bedrock-voice-chat

Keep these files together in ONE folder:
  BedrockVoiceChat.Launcher.exe   starts voice chat in Minecraft
  BedrockVoiceChat.Client.dll     the mod itself

Start
  1. Run BedrockVoiceChat.Launcher.exe. If Minecraft isn't running, it offers to start it
     and loads voice chat once the game is up.
  2. In game, press V to open the menu.

Default keys (change them in Settings > Keys)
  V    open or close the menu
  B    push to talk (when push to talk is on)
  M    mute
  N    deafen
  End  unload voice chat (restart Minecraft to load it again)

"Windows protected your PC"
  The files aren't code-signed yet. Click More info, then Run anyway.
  Check the files against SHA256SUMS.txt on the release page if you want to be sure.

Antivirus warnings
  Antivirus software often flags tools that inject a DLL into another program, which is
  how this mod loads. The source code is public on the project page.

Settings and logs: %LOCALAPPDATA%\BedrockVoiceChat\
Bug reports: open an issue on the project page and attach bedrockvoicechat.log.

Licensed under the GNU GPL v3.0 (LICENSE.txt). Third-party notices: THIRD-PARTY-NOTICES.txt.
Not affiliated with Mojang Studios or Microsoft.
