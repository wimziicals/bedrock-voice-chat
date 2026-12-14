# Contributing to Bedrock Voice Chat

Thanks for helping out! Bug reports, fixes, ports to new Minecraft versions and other
improvements are all welcome.

## Reporting a bug

Open an issue that includes:

- your Minecraft version and platform (Windows, or Linux and the tool you use),
- what happened and what you expected, and
- your log file: `%LOCALAPPDATA%\BedrockVoiceChat\bedrockvoicechat.log`.

After a Minecraft update, the `health:` line in that log is the most useful thing to include.

## Pull requests

- Keep each pull request focused on one change.
- Make sure the client, launcher and relay still build (see "Building from source" in the
  [README](README.md)).
- Never commit Minecraft files: no game binaries, fonts, textures, sounds or other assets.
  The mod loads what it needs from the player's own game install at runtime.
- For anything version-sensitive, use signatures rather than hardcoded addresses, and
  comment any changed offset with its previous value (see [tools/re](tools/re/README.md)).

## Contribution terms

Bedrock Voice Chat is released under the [GNU GPL v3.0](LICENSE). The copyright holder
also grants separate permissions on request, free of charge, for example to let another
client include the mod on terms other than GPL-3.0 (see "License" in the
[README](README.md)). Those
permissions need to cover contributed code too, so contributions are accepted on these
terms.

By submitting a contribution (a pull request, patch or any other code or content) to this
project, you agree that:

1. Your contribution is licensed to everyone under GPL-3.0, like the rest of the project.
2. You also grant Wimziicals, the project's copyright holder, a perpetual, worldwide,
   non-exclusive, royalty-free, irrevocable license to use, copy, modify, distribute and
   sublicense your contribution, including under licenses other than GPL-3.0.
3. You keep the copyright to your contribution. You can still use it however you like.
4. The contribution is your own work, or you have the right to submit it on these terms,
   and it doesn't include code or assets you don't have the rights to (including anything
   taken from Minecraft).

If you don't agree to these terms, please don't submit a contribution.
