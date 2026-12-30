using System.IO;
using System.Windows;
using VoiceDesk.Claude;
using VoiceDesk.Core;
using VoiceDesk.Core.Win;
using VoiceDesk.Local;
using VoiceDesk.Speech;

namespace VoiceDesk.App;

internal static class Program
{
    /// <summary>How long each part gets to let go of its device or its model when VoiceDesk closes.</summary>
    private const int CloseMs = 3000;

    [STAThread]
    private static void Main()
    {
        try
        {
            Run();
        }
        catch (Exception problem)
        {
            // VoiceDesk has no console, so a failed start would show nothing at all. It leaves a line
            // in the log folder and says so in a small window.
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} VoiceDesk could not start: {problem}";
            Try(() =>
            {
                Directory.CreateDirectory(Places.Logs());
                File.AppendAllText(Path.Combine(Places.Logs(), "start-problem.log"), line + Environment.NewLine);
            });
            MessageBox.Show("VoiceDesk could not start.\n\n" + problem.Message + "\n\nMore in " + Places.Logs(), "VoiceDesk");
        }
    }

    /// <summary>The parts are put together here. Nothing else in the app knows all of them.</summary>
    private static void Run()
    {
        // Two VoiceDesks would fight over the keyboard watch and the mouse.
        using var one = new Mutex(initiallyOwned: true, "VoiceDesk.one-at-a-time", out bool first);
        if (!first) return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        Settings settings = Settings.Load();
        if (!File.Exists(Settings.FilePath)) Try(settings.Save); // So there is a file to open and change.
        Options options = settings.Options;
        string home = Places.Home();

        // What happened and when, for finding faults afterwards. Never the words that were said,
        // typed or answered: only how long they were. A problem is written out, it is VoiceDesk's own text.
        Action<string> events = StepLog.ToFolder(Places.Logs(), "events");
        void Event(string what) => Try(() => events($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {what}"));
        Event($"start brain={settings.Brain} model={settings.Model} talkKey={settings.TalkKey} home={home}");

        var overlay = new OverlayWindow();
        var bar = new PillWindow();
        LiveTalk? live = null;
        Func<bool> busy = () => false;
        void Tell(Note note)
        {
            Event(note.Kind == NoteKind.Problem ? $"note Problem: {note.Text}" : $"note {note.Kind} chars={note.Text.Length}");
            // The command before this one says it is idle while a newer one already runs.
            if (note.Kind == NoteKind.Idle && busy()) return;
            bar.Show(note);
            if (note.Kind == NoteKind.Idle) Task.Run(() => live?.IdleAsync());
        }
        void Problem(string what) => Tell(new Note(NoteKind.Problem, what));

        var input = new InputWatch { TalkVk = settings.TalkKey };
        var guard = new WinGuard(input, new PersonWatch(), options);
        var hands = new WinHands();
        var eyes = new WinScreen();
        // Nothing that sends, deletes or pays passes without a click of the person on the question.
        var op = new AskFirst(
            new Operator(eyes, hands, options, pointing: bar.StepAside, passwordBox: WinFocus.PasswordBoxHasFocus),
            new WinNames(), Approver.NextTo(bar, input), () => new View(eyes.Bounds, options.LongestSide), hands.Where, bar.StepAside);

        // The Windows voices speak when the natural one is turned off or cannot.
        var windows = new WindowsVoice(settings.VoiceEnglish, settings.VoiceRussian);
        windows.Failed += problem => Problem(problem.Message);
        NaturalVoice? natural = null;
        var own = new OwnSound(new Loudspeaker());
        if (settings.Voice > 0)
        {
            natural = new NaturalVoice(
                () => new SupertonicEngine(Path.Combine(home, "models", "voice", "supertonic"), voice: settings.Voice, speed: (float)settings.VoiceSpeed),
                own, windows);
            natural.Failed += problem => Problem(problem.Message);
            natural.Warm();
        }
        ISpeakingVoice voice = natural != null ? natural : windows;

        var apps = new StartApps();
        apps.Load();

        IBrain mind = MakeBrain(settings, home, Problem, out Func<Task> warm, out Func<Task> close);
        var assistant = new Assistant(new StepLog(mind, StepLog.ToFolder(Places.Logs())), op, voice, guard, options, Tell, openProgram: apps.Open,
            drawing: new Drawing(overlay, () => new View(eyes.Bounds, options.LongestSide), () => voice.Speaking));

        busy = () => assistant.Busy;

        var recorder = new Recorder();
        var listener = new Listener(Places.InModels(home, settings.SpeechModel), settings.SpeechOnGraphicsCard, settings.SpeechCard);
        Action forgetSound = () => { };
        void Stop(string why)
        {
            Event($"stop asked by {why}");
            long from = Environment.TickCount64;
            // The sound first: a sentence that ends between the two is then dropped as well.
            forgetSound();
            live?.Drop();
            assistant.Stop();
            Event($"stop done in {Environment.TickCount64 - from} ms");
        }

        async Task<Heard> HearIt(float[] samples, bool spoken, CancellationToken stop)
        {
            Heard heard = await listener.HearAsync(samples, stop, spoken: spoken);
            Event(FormattableString.Invariant($"heard in {heard.Seconds:0.00} s, language={heard.Language}, chars={(heard.Text ?? "").Length}, problem={heard.Problem ?? "none"}"));
            return heard;
        }

        // The open microphone. It is held while VoiceDesk speaks, or it would hear itself.
        // The text is made during the pause that ends a sentence, so it is ready when the sentence is.
        // The ear has already found a voice in this sound, so a short soft "stop" is not taken for silence.
        var early = new EarlyHearing((samples, stop) => HearIt(samples, spoken: true, stop));
        var ear = settings.TalkOver ? new LiveEar(early, own, Event) : new LiveEar(early);
        live = new LiveTalk(ear.WithoutOwnWords(early.HearAsync), words => assistant.HearAsync(words, open: true), () => assistant.Busy, () => assistant.Asked, () => bar.IsTyping, Problem);
        forgetSound = ear.Forget;
        // Only the voice is hushed: a whole stop would also drop the sentence the person has just begun.
        ear.Interrupted += () => Task.Run(voice.Hush);
        ear.Hearing += bar.Listening;
        ear.Problem += what => { bar.SetLive(false); Problem(what); };
        ear.Utterance += samples =>
        {
            Event(FormattableString.Invariant($"live: {samples.Length / 16000.0:0.00} s, loudness {Sound.Loudness(samples):0.0} dB"));
            Task.Run(() => live.UtteranceAsync(samples));
        };
        var hush = new object();
        voice.SpeakingChanged += () =>
        {
            // Two of these can run at once. Read and applied in one step, the last one is always right.
            lock (hush)
            {
                bool speaking = voice.Speaking;
                ear.Speaking(speaking);
                bar.SetSpeaking(speaking);
            }
        };

        // Written from more than one thread.
        var saving = new object();
        Remembered remembered = Remembered.Load(Remembered.FilePath);
        void Save(Func<Remembered, Remembered> change) => Try(() =>
        {
            lock (saving)
            {
                remembered = change(remembered);
                remembered.Save(Remembered.FilePath);
            }
        });
        void SetLive(bool on)
        {
            Event($"live listening {(on ? "on" : "off")}");
            if (on) on = ear.Start();
            else
            {
                ear.Stop();
                live.Drop();
            }
            bar.SetLive(on);
            Save(old => old with { Live = on });
        }
        bar.LiveToggled += on => Task.Run(() => SetLive(on));
        bar.MovedTo += (left, top) => Save(old => old with { Left = left, Top = top });
        // Talk in the room must not take the keyboard away from a person who types.
        bar.Typing += on => Task.Run(() => { lock (hush) ear.Hold("typing", bar.IsTyping); });

        var talk = new Talk(
            startRecording: () =>
            {
                Event("talk key down, microphone opening");
                ear.Hold("talk key", true);
                try
                {
                    recorder.Start();
                }
                catch (Exception)
                {
                    ear.Hold("talk key", false);
                    throw;
                }
                Event("microphone open");
            },
            stopRecording: () =>
            {
                float[] samples;
                try
                {
                    samples = recorder.Stop();
                }
                finally
                {
                    ear.Hold("talk key", false);
                }
                double loudest = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
                Event(FormattableString.Invariant($"talk key up, recorded {samples.Length / 16000.0:0.00} s, loudest {loudest:0.000} of 1, loudness {Sound.Loudness(samples):0.0} dB (silence is below {Sound.QuietBelow}), taken as silence: {Sound.IsSilent(samples)}"));
                return samples;
            },
            hear: (samples, stop) => HearIt(samples, spoken: false, stop),
            command: words => assistant.HearAsync(words),
            stop: () => Stop("the talk key"),
            tell: Tell,
            listening: bar.Listening);

        // A command never runs on the thread of the bar: the bar must stay free to step aside for the mouse.
        bar.Typed += words =>
        {
            Event($"typed chars={words.Length}");
            if (Places.IsQuit(words)) app.Shutdown();
            else Task.Run(() => assistant.HearAsync(words));
        };
        // The stop leaves the thread of the bar too, so it can never wait on a loop that waits on the bar.
        bar.StopClicked += () => Task.Run(() => Stop("the stop button"));
        bar.Closed += (_, _) => app.Shutdown();

        input.EscapeTwice += () => Stop("escape twice");
        input.TalkPressed += talk.Pressed;
        input.TalkTap += talk.Tap;
        input.TalkDone += _ => Task.Run(talk.DoneAsync);

        // Whatever goes wrong, no key and no mouse button stays held down.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Try(hands.LetGo);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Try(hands.LetGo);
            Problem(e.Exception.Message);
            e.Handled = true;
        };

        app.Startup += (_, _) =>
        {
            bar.PlaceAt(remembered.Left, remembered.Top);
            bar.Show();
            overlay.Start();
            Event($"left out of screen pictures: pill={bar.LeftOutOfScreenPictures} captions={bar.Captions.LeftOutOfScreenPictures} drawing={overlay.LeftOutOfScreenPictures}");
            if (remembered.Live) Task.Run(() => SetLive(true));
            if (settings.Problem.Length > 0) Problem(settings.Problem);

            try
            {
                input.Start();
                Event("keyboard and mouse watch started");
            }
            catch (Exception refused)
            {
                Problem("The Talk key cannot be watched: " + refused.Message + " Typing still works.");
            }

            // Both load in the background, so the bar is there at once.
            Task.Run(async () =>
            {
                string? unheard = await listener.WarmAsync();
                Event($"hearing loaded: {unheard ?? "ready on " + listener.Runtime}");
                if (unheard != null) Problem(unheard);
            });
            Task.Run(warm);
        };

        app.Run();

        Event("closing");
        Try(assistant.Stop);
        Try(overlay.Close);
        Try(input.Dispose);
        Try(ear.Dispose);
        Try(recorder.Dispose);
        Try(() => natural?.Dispose());
        Try(windows.Dispose);
        Try(() => listener.DisposeAsync().AsTask().Wait(CloseMs));
        Try(() => close().Wait(CloseMs));
        Try(hands.LetGo);
    }

    /// <summary>The brain the settings ask for, with what loads it ahead and what closes it.</summary>
    private static IBrain MakeBrain(Settings settings, string home, Action<string> problem, out Func<Task> warm, out Func<Task> close)
    {
        if (settings.Brain == "local")
        {
            Places.Fill(settings.Local, home);
            var local = new LocalBrain(settings.Local);
            warm = async () =>
            {
                if (await local.StartAsync(CancellationToken.None) is { } missing) problem(missing);
            };
            close = () =>
            {
                local.Dispose();
                return Task.CompletedTask;
            };
            return local;
        }

        var code = new CodeBrain(new CodeOptions { Model = settings.Model, Effort = settings.Effort });
        warm = code.WarmAsync;
        close = () => code.DisposeAsync().AsTask();
        return code;
    }

    /// <summary>For the steps of closing and of cleaning up after a failure: one that fails must not stop the next.</summary>
    private static void Try(Action step)
    {
        try
        {
            step();
        }
        catch (Exception)
        {
        }
    }
}
