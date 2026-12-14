using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Launcher;

// Win32 task dialogs (comctl32 v6, enabled by app.manifest). Works on Windows and under Wine.
// Falls back to a plain MessageBox if TaskDialogIndirect isn't available.
internal static unsafe class Dialogs
{
    public const string Title = "Bedrock Voice Chat";

    public const int IdOk = 1, IdCancel = 2, IdClose = 8;
    public const int IdLaunch = 100;

    // Main icons (MAKEINTRESOURCE(-1..-3)).
    public const nint IconWarning = 0xFFFF, IconError = 0xFFFE, IconInfo = 0xFFFD;

    const uint TDF_ENABLE_HYPERLINKS = 0x1, TDF_ALLOW_DIALOG_CANCELLATION = 0x8, TDF_USE_COMMAND_LINKS = 0x10;
    const uint TDF_SHOW_MARQUEE_PROGRESS_BAR = 0x400, TDF_CALLBACK_TIMER = 0x800;
    const uint TDCBF_OK = 0x1, TDCBF_CANCEL = 0x8, TDCBF_CLOSE = 0x20;
    const uint TDN_CREATED = 0, TDN_TIMER = 4, TDN_DESTROYED = 5;
    const uint WM_USER = 0x400;
    const uint TDM_CLICK_BUTTON = WM_USER + 102, TDM_SET_PROGRESS_BAR_MARQUEE = WM_USER + 107, TDM_SET_ELEMENT_TEXT = WM_USER + 108;
    const nint TDE_CONTENT = 0, TDE_MAIN_INSTRUCTION = 3;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct TASKDIALOGCONFIG
    {
        public uint cbSize;
        public nint hwndParent, hInstance;
        public uint dwFlags, dwCommonButtons;
        public nint pszWindowTitle, pszMainIcon, pszMainInstruction, pszContent;
        public uint cButtons;
        public nint pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public nint pRadioButtons;
        public int nDefaultRadioButton;
        public nint pszVerificationText, pszExpandedInformation, pszExpandedControlText, pszCollapsedControlText;
        public nint pszFooterIcon, pszFooter;
        public nint pfCallback, lpCallbackData;
        public uint cxWidth;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct TASKDIALOG_BUTTON
    {
        public int nButtonID;
        public nint pszButtonText;
    }

    public sealed class Button(int id, string text)
    {
        public int Id { get; } = id;
        public string Text { get; } = text;
    }

    // Lets a timer callback change the open dialog's text or close it.
    public sealed class Live
    {
        internal nint Hwnd;
        string? _heading, _body;
        bool _dirty;
        int _closeWith;

        public void SetText(string heading, string body)
        {
            lock (this)
            {
                if (heading == _heading && body == _body)
                {
                    return;
                }
                _heading = heading;
                _body = body;
                _dirty = true;
            }
        }

        public void Close(int buttonId) => Volatile.Write(ref _closeWith, buttonId);

        internal int PendingClose => Volatile.Read(ref _closeWith);

        internal void Pump()
        {
            int close = Volatile.Read(ref _closeWith);
            if (close != 0)
            {
                _closeWith = 0;
                SendMessageW(Hwnd, TDM_CLICK_BUTTON, close, 0);
                return;
            }
            string? h, b;
            lock (this)
            {
                if (!_dirty)
                {
                    return;
                }
                _dirty = false;
                h = _heading;
                b = _body;
            }
            SetElement(TDE_MAIN_INSTRUCTION, h);
            SetElement(TDE_CONTENT, b);
        }

        void SetElement(nint element, string? text)
        {
            nint p = Marshal.StringToHGlobalUni(text ?? "");
            try
            {
                SendMessageW(Hwnd, TDM_SET_ELEMENT_TEXT, element, p);
            }
            finally
            {
                Marshal.FreeHGlobal(p);
            }
        }
    }

    static Action<Live>? _onTimer;
    static Live? _live;
    static bool _marquee;
    static nint _taskDialogIndirect = -1;

    public static void Message(nint icon, string heading, string body) =>
        Show(icon, heading, body, [], TDCBF_OK, null, false);

    // Command-link buttons plus a Close button. Returns the clicked id (IdClose if dismissed).
    // onTimer (if given) runs about 5 times a second on the UI thread.
    public static int Choice(nint icon, string heading, string body, Button[] buttons, Action<Live>? onTimer = null) =>
        Show(icon, heading, body, buttons, TDCBF_CLOSE, onTimer, false);

    // A marquee progress dialog with Cancel; onTimer drives it and calls Live.Close when done.
    public static int Progress(string heading, string body, Action<Live> onTimer) =>
        Show(0, heading, body, [], TDCBF_CANCEL, onTimer, true);

    static int Show(nint icon, string heading, string body, Button[] buttons, uint common, Action<Live>? onTimer, bool marquee)
    {
        if (_taskDialogIndirect == -1)
        {
            _taskDialogIndirect = 0;
            try
            {
                if (NativeLibrary.TryLoad("comctl32.dll", out nint lib) && NativeLibrary.TryGetExport(lib, "TaskDialogIndirect", out nint fn))
                {
                    _taskDialogIndirect = fn;
                }
            }
            catch
            {
            }
        }
        if (_taskDialogIndirect == 0)
        {
            return Fallback(icon, heading, body, buttons, onTimer);
        }

        var strings = new List<nint>();
        nint Str(string s)
        {
            nint p = Marshal.StringToHGlobalUni(s);
            strings.Add(p);
            return p;
        }

        TASKDIALOG_BUTTON* btns = stackalloc TASKDIALOG_BUTTON[Math.Max(1, buttons.Length)];
        for (int i = 0; i < buttons.Length; i++)
        {
            btns[i] = new TASKDIALOG_BUTTON { nButtonID = buttons[i].Id, pszButtonText = Str(buttons[i].Text) };
        }

        var cfg = new TASKDIALOGCONFIG
        {
            cbSize = (uint)sizeof(TASKDIALOGCONFIG),
            dwFlags = TDF_ALLOW_DIALOG_CANCELLATION | TDF_ENABLE_HYPERLINKS
                      | (buttons.Length > 0 ? TDF_USE_COMMAND_LINKS : 0)
                      | (marquee ? TDF_SHOW_MARQUEE_PROGRESS_BAR : 0)
                      | (onTimer != null ? TDF_CALLBACK_TIMER : 0),
            dwCommonButtons = common,
            pszWindowTitle = Str(Title),
            pszMainIcon = icon,
            pszMainInstruction = Str(heading),
            pszContent = Str(body),
            cButtons = (uint)buttons.Length,
            pButtons = buttons.Length > 0 ? (nint)btns : 0,
            nDefaultButton = buttons.Length > 0 ? buttons[0].Id : 0,
            pfCallback = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint, int>)&Callback,
        };

        _onTimer = onTimer;
        _live = new Live();
        _marquee = marquee;
        try
        {
            int pressed = 0;
            int hr = ((delegate* unmanaged[Stdcall]<TASKDIALOGCONFIG*, int*, int*, int*, int>)_taskDialogIndirect)(&cfg, &pressed, null, null);
            return hr < 0 ? IdClose : pressed;
        }
        finally
        {
            _onTimer = null;
            _live = null;
            foreach (nint p in strings)
            {
                Marshal.FreeHGlobal(p);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Callback(nint hwnd, uint msg, nint wParam, nint lParam, nint refData)
    {
        try
        {
            Live? live = _live;
            if (live == null)
            {
                return 0;
            }
            switch (msg)
            {
                case TDN_CREATED:
                    live.Hwnd = hwnd;
                    BringToFront(hwnd);
                    if (_marquee)
                    {
                        SendMessageW(hwnd, TDM_SET_PROGRESS_BAR_MARQUEE, 1, 30);
                    }
                    break;
                case TDN_TIMER:
                    _onTimer?.Invoke(live);
                    live.Pump();
                    break;
                case TDN_DESTROYED:
                    live.Hwnd = 0;
                    break;
            }
        }
        catch
        {
        }
        return 0;
    }

    // Without comctl32 v6: MessageBox, and timers run on a polling loop with no window.
    static int Fallback(nint icon, string heading, string body, Button[] buttons, Action<Live>? onTimer)
    {
        uint mbIcon = icon == IconError ? 0x10u : icon == IconWarning ? 0x30u : 0x40u;
        string text = heading + "\n\n" + body;
        if (buttons.Length > 0)
        {
            int r = MessageBoxW(0, text + $"\n\nYes = {buttons[0].Text}\nNo = Close", Title, 0x4 | mbIcon);
            return r == 6 ? buttons[0].Id : IdClose;
        }
        if (onTimer == null)
        {
            MessageBoxW(0, text, Title, mbIcon);
            return IdOk;
        }
        var live = new Live();
        while (live.PendingClose == 0)
        {
            onTimer(live);
            Thread.Sleep(200);
        }
        return live.PendingClose;
    }

    // Minecraft usually has focus when a dialog opens, and Windows won't let a background app take it.
    // Keep the dialog topmost so it's never hidden behind the game, and borrow the foreground thread's
    // input state so SetForegroundWindow is allowed.
    static void BringToFront(nint hwnd)
    {
        const uint SWP_NOMOVE = 0x2, SWP_NOSIZE = 0x1, SWP_SHOWWINDOW = 0x40;
        SetWindowPos(hwnd, -1, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        nint fg = GetForegroundWindow();
        uint fgThread = fg != 0 ? GetWindowThreadProcessId(fg, 0) : 0;
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(me, fgThread, false);
            }
        }
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hwnd, nint pid);
    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    static extern bool AttachThreadInput(uint attach, uint to, bool on);
    [DllImport("user32.dll")]
    static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);
}
