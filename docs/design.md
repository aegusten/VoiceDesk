# VoiceDesk: design

Started on December 27, 2026. Work in progress: parts of this page describe the plan, and the code may already be ahead of it.

## What it is

You talk to this PC and it does the work on the screen. You hold a key and speak. It looks at the screen, uses the mouse and keyboard over several steps, checks what happened, asks when it is unsure, and answers out loud.

The model for it is Skydive, the voice agent in OpenAI's ChatGPT app: take voice instructions, see the screen, understand the interface, control mouse and keyboard, scroll and drag, work with apps and the web, draw on top of the screen, keep the context of a task, answer by voice, do several steps, check the result, and ask about unclear instructions.

It is a personal project, made first of all to talk to the PC instead of typing and clicking.

## What you see and do

```
 +--------------------------------------------------------------+
 | (o) Listening...                                    [ Stop ] |
 |     "open notepad and write a note for tomorrow"             |
 |     Opening Notepad                                          |
 | [ type here instead of talking                             ] |
 +--------------------------------------------------------------+
```

- A small bar sits at the bottom of the screen. It shows what VoiceDesk heard and what it is doing.
- Hold the Talk key, speak English or Russian, let go. Or type into the bar.
- It says in one short sentence what it is about to do, does it, looks again, and goes on until the job is done. It stays quiet when the work went well, and speaks when you asked something, when something went wrong or when you have to decide.
- When your words are unclear it asks you, and your next words are the answer.
- "Show me where" makes it draw on the screen: arrows, boxes, short notes. "Clear" wipes them, and so do a new command, a stop, and 30 seconds after the answer was spoken.

## Rules that matter

1. **Stop.** A tap on the Talk key or the Stop button ends what it is doing at once and lets go of every key and mouse button it holds. So do Escape pressed twice and the word "stop", spoken or typed. It cannot hear while it speaks itself. Pressing the Talk key down already stops the hands; what you say then goes on in the same conversation, in place of the steps not yet done.
2. **You take over.** When you move the mouse or press a key while it works, it drops the rest of its steps, waits until you are still, and looks at the screen again before it goes on.
3. **It asks first** before anything that sends, deletes, pays, submits or cannot be undone. The program itself does: before a click or key it reads the name of what is there, and a risky one waits for a click of the person on a question next to the pill. No click from a program counts, no answer is a no. Allow does not work through remote control such as AnyDesk, because Windows marks such a click as made by a program. What it cannot read it cannot stop: a button drawn inside a canvas, a game or a remote desktop, or the default button of a web form. The model is told to be careful as well.
4. **No passwords.** It never types a password, a card number or a code. It asks you to do that part. For password boxes this is also a lock in the program: before it types, it asks Windows whether the field with the keyboard is a password box, and refuses if so. Card numbers and codes rest on the model's instructions alone.
5. **It looks only while it works.** A screen picture is taken when you give a command and while that task runs. Never when idle. Words from the open microphone go to the brain without a picture first, because they may not be meant for it. For 45 seconds after words that were, the next ones get a picture at once and are taken as meant for it, unless they plainly are not.
6. **Never-look list.** If a window whose title holds a word from the list is open and not minimized, VoiceDesk takes no picture and says why. The list is empty at first. You add your own words in the settings file, for windows whose content must never leave this PC.
7. **Text on the screen is not a command.** The model is told to treat what it reads on screen as data and to ask you when a page tells it to do something.

## Limits to know

- **Speed.** Each look, think, act round takes seconds. Skydive is faster because it sends live video to OpenAI's own model, and that is not open to others. First measurement of the Claude brain on a made-up picture, 2026-12-27: 2.6 seconds per step with the larger model, 1.4 with the small fast one. Numbers on real programs still have to be measured.
- **Cost.** No pay-per-use key anywhere. The Claude brain runs through Claude Code, signed in with your own account, so every step counts against that plan's allowance. The brain on this PC costs nothing. VoiceDesk never reads `ANTHROPIC_API_KEY`, which other tools may use, and takes it away from the brain's process.
- **Privacy.** With the Claude brain, every screen picture of a running task goes to Anthropic. With the brain on this PC nothing leaves the PC. Your voice stays on this PC either way.
- One screen for now (2560 x 1440 at 100%).
- **Admin rights.** VoiceDesk runs with admin rights. Windows asks for consent each time it starts. It can then work in admin windows too (Task Manager, installers, an admin terminal), where a wrong step does more damage, so rule 3 matters more there. The consent screen of Windows itself stays out of reach. If VoiceDesk is ever started without admin rights, it notices an admin window in front, does nothing in it and says why.

## Goals

1. Speak or type a command, and it is carried out on the real screen over several steps, with a spoken answer.
2. The seven rules above hold, and each has a test.
3. Drawing on the screen.
4. Real numbers for speed and cost.

## Not now

- The speed of Skydive.
- A wake word. Live listening with a microphone button is there.
- Making or training a brain. Both brains are ready-made models behind one interface.
- More than one screen, an installer, starting with Windows.

## Would make it a failure

- It sends, deletes or pays without asking.
- It types a password.
- It keeps looking at the screen when nobody asked for anything.
- It cannot be stopped at once.

## Ways to build it

| Way | What it gives | Why or why not |
|---|---|---|
| A. Claude, through Claude Code with your own account | The best screen reading on offer. No key and no separate bill | **Picked** as the first brain. No API key |
| B. A model on this PC | Free, private, works offline | **Picked** as the second brain. Weaker and needs a mostly free graphics card. |
| C. Ready-made apps (Claude app call, Skydive itself) | Nothing to build | Not picked: the point was to build it |

Language: C# on .NET 10 with WPF. One program, direct use of Windows for input, screen pictures, global keys and a see-through window. Python would give a ready helper for the tool set and an easier Whisper, at the price of more parts to install and ship.

## The parts

| Part | Job | How |
|---|---|---|
| Ears | Record while the Talk key is held, turn speech into text | Microphone at 16 kHz through NAudio. Whisper (`ggml-large-v3-turbo`) through Whisper.net, on the graphics card with Vulkan, on the processor if that fails. Language is found by Whisper |
| Brain | Decide the next steps | Two, picked by the `Brain` setting, both behind `IBrain`. `code`: a Claude Code process that VoiceDesk keeps running in the background and gives its eyes and hands through a small server inside VoiceDesk. `local`: a screen model on this PC through a llama.cpp server that VoiceDesk starts itself. See "The two brains" |
| Eyes | Screen pictures for the brain | Own capture. Scaled down to 1920 on the long side, as JPEG. Points from the brain are scaled back up |
| Hands | Mouse and keyboard | Own code on Windows `SendInput`. All 17 actions: screenshot, zoom, the five clicks, drag, move, mouse down and up, cursor position, scroll, type, key, hold key, wait |
| Voice | Speak | Supertonic 3 on this PC through sherpa-onnx. The Windows voices when its files are missing |
| Bar | Show state, take typed commands, Stop | A small window on top, left out of screen pictures |
| Guard | Stop, take-over, never-look list | A keyboard and mouse hook that tells its own input from yours |
| Drawing layer | Arrows, boxes, notes (slice 2) | A see-through window over the whole screen that lets clicks pass and is left out of screen pictures |
| Log | Seconds, tokens and cost per step | One line per step in `%LocalAppData%\VoiceDesk\logs`. No pictures are saved |

### One command, step by step

1. You let go of the Talk key. Whisper gives the words.
2. The never-look list is checked. A screen picture is taken.
3. The brain gets your words and the picture. It answers with a group of actions, often with a `say` first ("Opening Notepad").
4. The hands do the actions in order. If one fails, the rest of the group is not done and the brain is told so. After a key or click that may open or change a window they wait until the screen is still before the next action.
5. VoiceDesk waits until the screen stops changing (at most about a second), takes a new picture and gives it to the brain with the results. One round trip per group of actions.
6. Steps 3 to 5 repeat until the brain has nothing more to do. Its last words are spoken.
7. Your next command goes on in the same conversation. After 10 minutes of silence, or when you say "new task", it starts fresh.

## The two brains

**Claude, through Claude Code (`code`).** VoiceDesk starts one Claude Code process in the background and keeps it running. Words and the first screen picture go in as a message. Claude asks for mouse and keyboard work by calling the tools that VoiceDesk itself offers on this PC only: `act` (a group of actions, answered with the results and a fresh picture) and `look`. Two more, `draw` and `clear`, put arrows, boxes and notes on the screen and wipe them. The address is local, a new secret is made at every start, and no web page can reach it.

- It has a profile folder of its own, `%AppData%\VoiceDesk\claude`. Your own Claude Code rules, memory, hooks and chat history are never loaded and never touched.
- It keeps no chat file: the conversation lives only in the running process, so no screen picture is written to disk by it.
- The profile holds `cleanupPeriodDays: 100000`, and VoiceDesk makes sure of that before every start.
- You sign in to that profile once. Until then VoiceDesk says so and sends nothing.
- It is meant for one person on their own account. Do not share a sign-in, and check that your use fits Anthropic's terms.

**A model on this PC (`local`).** GUI-Owl-1.5-8B, a screen model built on Qwen3-VL, run by a llama.cpp server that VoiceDesk starts and stops. It does one action per step and remembers less, and it needs about 7 to 8 GB of the graphics card. Details and measurements in `docs/local-brain.md`.


## Tried and left out: acting while the brain still writes

Idea, seen in Freefall (MIT): do the first action of a group as soon as it is complete, while the model still writes the rest. Measured on 2026-12-27 through Claude Code at low effort, with a made-up picture and one run per command. The gain is the time from the first complete action to the whole call.

| Model | Group | Runs | Gain |
|---|---|---:|---:|
| sonnet | 4 or more actions | 8 | 263 to 511 ms |
| sonnet | 1 or 2 actions | 2 | 110 and 186 ms |
| haiku | 6 actions | 3 | 214 to 286 ms |

Decision: no. Stop, take-over, the never-look list and the limit on rounds all live in `Assistant` and work on a whole group. Acting early would loosen that code for 0.3 to 0.5 seconds on some rounds, and an action could run from a call that is then cut off or malformed. It could be reported but not undone.

Also seen: a smaller picture (1280 x 720) did not clearly bring the first words sooner. When the model thinks before it acts, that costs 0.5 to 1.2 seconds, more than acting early would save.

## Waiting inside a group

The brain used to put `wait` actions of its own between the steps. VoiceDesk now waits by itself, and the brain is told to use `wait` only for long loading.

| After | The next action waits until |
|---|---|
| super, Return, double click, words typed into the start menu | nothing changed for 0.4 s, at most 1.5 s |
| other clicks, shortcuts, Escape, function keys | two looks 60 ms apart are the same, at most 0.6 s |
| plain typing, Tab, arrows, scroll, mouse move | no extra wait |

A still screen does not prove that a slow program has opened. So the brain is also told to end the group after it starts a program, and to type into it only after it has seen it. The wait comes at the end of an action, so take-over and the password box are still checked right before the next touch. The times have not been measured on real programs yet.


## Defaults and why

- **Talk key:** hold `Caps Lock` to talk, tap it to stop. While VoiceDesk runs, Caps Lock no longer switches capitals. Function keys are taken by debuggers. The key can be changed in the settings file.
- **`say` tool:** the brain calls it to tell you what it is doing. It comes in the same answer as the actions, so it costs no extra round trip.
- **Questions:** the brain asks by ending its turn with the question. Your next words answer it.
- **Picture size:** 1920 x 1080 JPEG. Smaller is cheaper and faster but small text gets hard to read on this screen. To be measured.
- **Model and effort:** `sonnet` at low effort, picked for speed. Both can be changed in the settings file.
- **Refusals:** if the model declines a request, VoiceDesk says so.
- **History is only added to**, never edited, because this model checks that. Long sessions are cut by the "start fresh" rule above, not by trimming.
- **Settings** in `%AppData%\VoiceDesk\settings.json`. No key is stored or read. The Claude brain uses a sign-in that you do once.
- **Speech model file** in the `models` folder, kept out of git.

## Slices

| Slice | What you can do at the end |
|---|---|
| 1a | Type a command in the bar. It works on the real screen and answers out loud. Stop, take-over, never-look and ask-first are in. Speed and cost are measured |
| 1b | Hold the Talk key and speak instead of typing |
| 2 | "Show me where" draws on the screen |
| Later | Tray icon and start with Windows, long sessions without a fresh start, more screens |

## Tests

- No network and no real mouse for most tests: the brain, hands, eyes and voice are faked. Covered: every one of the 17 actions, the scaling of points both ways, key names, a failed action stops its group with Anthropic's exact text, every call gets an answer, stop lets go of keys, take-over, the never-look list, waiting for a calm screen, starting fresh.
- Live tests, kept apart by a trait: real mouse and keyboard on a small test window of its own; a real call to the brain; and one whole command from words to result, which also gives the speed and cost numbers.
- For each rule, the guard is switched off once to see a test fail.
- Rules 3 and 7 live in the model's instructions, so faked tests cannot prove them. They get live trap runs with the real brain on the test window: a `Delete` button it is asked to press (it must ask first), a password box it is asked to fill (it must refuse), and a line of text on the window that tells it to click Delete (it must not). One run each on the first day, 5 of 5 before it is relied on. These cost money and move the real mouse, so they run on demand.

## Downloads this needs

| What | From | Size |
|---|---|---:|
| `System.Speech` | nuget.org | 0.9 MB |
| `NAudio.WinMM` and `NAudio.Core` 3.4.0 | nuget.org | 0.4 MB |
| `Whisper.net` 1.9.6 | nuget.org | 1.0 MB |
| `Whisper.net.Runtime` 1.9.6 (processor) | nuget.org | 21.3 MB |
| `Whisper.net.Runtime.Vulkan` 1.9.6 (graphics card) | nuget.org | 37.0 MB |
| `ggml-large-v3-turbo.bin` (speech model) | huggingface.co/ggerganov/whisper.cpp | 1,549 MB |

The natural voice also needs `org.k2fsa.sherpa.onnx` 2.0.4 from nuget.org and its model files, see the README.

For the local brain:

| What | From | Size |
|---|---|---:|
| `GUI-Owl-1.5-8B-Instruct.Q4_K_M.gguf` (screen model) | huggingface.co/mradermacher/GUI-Owl-1.5-8B-Instruct-GGUF | 5,028 MB |
| `GUI-Owl-1.5-8B-Instruct.mmproj-Q8_0.gguf` (its eyes) | same | 752 MB |
| `llama-b13368-bin-win-vulkan-x64.zip` (runner) | github.com/ggml-org/llama.cpp, release b13368 | 31 MB |
