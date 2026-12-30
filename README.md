# VoiceDesk

Talk to your Windows PC and it does the work on the screen: it looks, uses the mouse and keyboard, checks the result, and answers out loud when there is something to say. English and Russian.

> **Work in progress, not finished.** It works on the author's PC and is not tested on others. Expect bugs and changes.
>
> **Noncommercial use only.** See [License](#license).

## Before you run it

VoiceDesk controls your real mouse and keyboard, runs with administrator rights, and can make mistakes. It asks before clicks it recognizes as risky, such as send, delete or pay, but it cannot recognize all of them. Stay at the PC while it works, and use it at your own risk.

With the default brain, pictures of your screen go to Anthropic while a task runs. For 45 seconds after you talked to it with the microphone open, new words are sent with a picture too. Your voice itself is turned into text on your PC.

## What works

- Hold to talk, live listening with a microphone button, or typing
- Mouse, keyboard, scrolling and dragging over several steps
- Arrows, boxes and notes drawn on the screen
- Speech in and out on your own PC
- Stop at any moment, and it waits when you touch the mouse or keyboard

## What is not done

- Long tasks on the real screen are barely tested
- The local brain is written but has never been run
- Interrupting it by talking over its voice is off, because it is not measured yet
- One screen only (tried on 2560 x 1440 at 100%)
- No ready-made installer: you build it yourself

## Set it up

You need Windows 11, the .NET 10 SDK, and [Claude Code](https://code.claude.com) with your own account. A graphics card with Vulkan makes hearing much faster.

1. Put the speech model `ggml-large-v3-turbo.bin` (1.5 GB) from [whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp) into a `models` folder next to this file.
2. Optional, for the natural voice: unpack `sherpa-onnx-supertonic-3-tts-int8-2026-05-11.tar.bz2` (129 MB) from the [sherpa-onnx voices](https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models) so that its files lie directly in `models\voice\supertonic`. Without it, VoiceDesk uses the Windows voices.
3. Build and install:

```powershell
dotnet restore src\VoiceDesk.App -r win-x64
powershell -ExecutionPolicy Bypass -File install.ps1
```

This puts a finished copy into `bin\VoiceDesk` and a shortcut on the desktop and in the Start menu. Windows asks for administrator rights at every start. The first time, VoiceDesk shows the command for signing in to Claude Code.

## Use it

- Hold `Caps Lock` and speak, or press the microphone button and just talk, or type.
- Tap `Caps Lock`, press Stop or say "stop" to stop at once.
- Type `quit` to close it.

Settings are in `%AppData%\VoiceDesk\settings.json`. The `Brain` setting picks `code` (Claude through Claude Code, the default) or `local` (a model on your PC, see [docs/local-brain.md](docs/local-brain.md)).

## Tests

```powershell
dotnet test tests\VoiceDesk.Tests --filter "Category!=Desktop&Category!=Speech&Category!=Model&Category!=Echo"
```

The left-out groups move the real mouse, use the microphone or call a real model.

## More

The design, its rules and its limits are in [docs/design.md](docs/design.md).

## License

Copyright 2026 Yan ([aegusten](https://github.com/aegusten)).

[PolyForm Noncommercial 1.0.0](LICENSE.md): you may use, change and share it for noncommercial purposes. Commercial use is not allowed. Parts from others are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

VoiceDesk is an independent project, not made or endorsed by Anthropic or OpenAI.
