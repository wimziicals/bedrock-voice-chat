using System.Diagnostics;
using System.Runtime.InteropServices;
using BedrockVoiceChat.Launcher;
using static BedrockVoiceChat.Launcher.Dialogs;

const int IdGameFound = 101;

string dllPath = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, Injector.ClientDllName));
if (!File.Exists(dllPath))
{
    Message(IconError, "Voice chat files are missing",
        $"Couldn't find {Injector.ClientDllName} next to the launcher.\n\nExtract the whole zip into one folder and run the launcher from there.");
    return 1;
}

// 1. Minecraft must be running: offer to launch it, and carry on by itself if the player opens it.
bool launched = false;
if (Injector.FindGame() is null)
{
    int ticks = 0;
    int choice = Choice(IconWarning, "Open Minecraft first",
        "Minecraft isn't running. Start it and voice chat will load as soon as the game is up, or launch it from here.",
        [new Button(IdLaunch, "Launch Minecraft\nVoice chat loads automatically once the game has started")],
        live =>
        {
            if (++ticks % 5 == 0 && Injector.FindGame() is not null)
            {
                live.Close(IdGameFound);
            }
        });

    if (choice == IdLaunch)
    {
        if (!LaunchGame())
        {
            Message(IconWarning, "Couldn't start Minecraft from here",
                "Start Minecraft yourself. The launcher will keep waiting and load voice chat once it's running.");
        }
        launched = true;
    }
    else if (choice != IdGameFound)
    {
        return 0;
    }
}

// 2. Wait for the game to be ready, then inject (on a worker; the dialog shows progress).
var job = new InjectJob(dllPath, launched);
new Thread(job.Run) { IsBackground = true }.Start();
Progress("Starting voice chat", "Looking for Minecraft…", live =>
{
    (string heading, string body) = job.Status;
    live.SetText(heading, body);
    if (job.Outcome != Outcome.Pending)
    {
        live.Close(IdOk);
    }
});
if (job.Outcome == Outcome.Pending)
{
    job.Cancel();
    return 0;
}

// 3. Report.
string details = $"Platform:  {SystemInfo.Platform()}\nMinecraft:  {job.GameVersion}";
if (job.Preview)
{
    details += "\n\nMinecraft Preview isn't supported, so some features may not work.";
}
switch (job.Outcome)
{
    case Outcome.Injected:
        Message(IconInfo, "Injected", $"Voice chat is running. Press V in Minecraft to open it.\n\n{details}");
        return 0;
    case Outcome.AlreadyLoaded:
        Message(IconInfo, "Already injected",
            $"Voice chat is already loaded in this Minecraft. Press V to open it.\n\nIf you turned it off with End, restart Minecraft to load it again.\n\n{details}");
        return 0;
    default:
        Message(IconError, "Couldn't inject voice chat", job.Error + (job.Hint != null ? "\n\n" + job.Hint : ""));
        return 1;
}

static bool LaunchGame()
{
    try
    {
        return ShellExecuteW(0, "open", "minecraft:", null, null, 1) > 32;
    }
    catch
    {
        return false;
    }
}

[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
static extern nint ShellExecuteW(nint hwnd, string? op, string file, string? args, string? dir, int show);

enum Outcome { Pending, Injected, AlreadyLoaded, Failed }

sealed class InjectJob(string dllPath, bool launched)
{
    static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);

    volatile bool _cancel;
    (string, string) _status = ("Starting voice chat", "Looking for Minecraft…");

    public volatile Outcome Outcome = Outcome.Pending;
    public string GameVersion = "";
    public bool Preview;
    public string Error = "";
    public string? Hint;

    public (string, string) Status
    {
        get { lock (this) return _status; }
        private set { lock (this) _status = value; }
    }

    public void Cancel() => _cancel = true;

    public void Run()
    {
        try
        {
            Stopwatch waited = Stopwatch.StartNew();
            bool seen = false;
            while (!_cancel)
            {
                using Process? game = Injector.FindGame();
                if (game is null)
                {
                    if (seen)
                    {
                        Fail("Minecraft closed before voice chat could load.");
                        return;
                    }
                    if (launched && waited.Elapsed > StartTimeout)
                    {
                        Fail("Minecraft didn't start.", "Open Minecraft yourself, then run the launcher again.");
                        return;
                    }
                    Status = ("Starting Minecraft", "Waiting for Minecraft to open…");
                    Thread.Sleep(500);
                    continue;
                }
                seen = true;
                GameVersion = SystemInfo.GameVersion(game, out Preview);

                if (Injector.IsLoaded(game))
                {
                    Outcome = Outcome.AlreadyLoaded;
                    return;
                }
                if (!Injector.IsReady(game))
                {
                    Status = ("Waiting for Minecraft", "Voice chat will load once Minecraft has finished starting up…");
                    Thread.Sleep(500);
                    continue;
                }

                Status = ("Loading voice chat", "Injecting into Minecraft…");
                if (_cancel)
                {
                    return;
                }
                Injector.Inject(game, dllPath);
                Outcome = Outcome.Injected;
                return;
            }
        }
        catch (InjectException ex)
        {
            Fail(ex.Message, ex.Hint);
        }
        catch (Exception ex)
        {
            Fail("Something went wrong: " + ex.Message);
        }
    }

    void Fail(string error, string? hint = null)
    {
        Error = error;
        Hint = hint;
        Outcome = Outcome.Failed;
    }
}
