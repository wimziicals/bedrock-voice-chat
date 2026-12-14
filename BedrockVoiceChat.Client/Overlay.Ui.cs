using Hexa.NET.ImGui;
using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

// The voice chat menu, in the Ore UI style of the mock-up.
//
// Everything is laid out in GUI pixels. One GUI pixel is _k screen pixels, always a whole
// number, and every rectangle, icon pixel and font pixel lands on that grid, so nothing is
// blurred or uneven. The font is the game's own Mojangles, rendered by FreeType without
// smoothing at exactly one font pixel per GUI pixel.
internal static unsafe partial class Overlay
{
    static int _screen;                 // 0 main, 1 settings, 2 groups, 3 volumes
    static volatile bool _muted;
    static volatile bool _deafened;
    static bool _hidden;
    static int _voiceMode;              // 0 voice activation, 1 push to talk
    static bool _gainAuto = true;
    static bool _noiseSupp = true;
    static bool _micTest;
    static bool _vadAuto;
    static float _micGain;
    static float _vadThreshold = -40f;
    static int _audio3d = 1;
    static float _masterVolume = 100f;
    static ImGuiKey _pttKeyBind = ImGuiKey.B;
    static string _pttKeyName = "B";
    static ImGuiKey _openKeyBind = ImGuiKey.V;
    static string _openKeyName = "V";
    static ImGuiKey _deafenKeyBind = ImGuiKey.N;
    static string _deafenKeyName = "N";
    static ImGuiKey _muteKeyBind = ImGuiKey.M;
    static string _muteKeyName = "M";
    static ImGuiKey _ejectKeyBind = ImGuiKey.End;
    static string _ejectKeyName = "End";
    static volatile bool _ejected;
    static volatile bool _textActive;
    static int _listening;
    static bool _listenStarted;
    static string _groupName = "";
    static string _party = "";
    static string _partyPwd = "";
    static string _groupPwd = "";
    static string _groupPending = "";
    static string _pendingPwd = "";
    static string _groupTarget = "";
    static string _groupErr = "";
    static int _groupSub;
    static long _lastGroupReq;
    static long _ejectArmUntil;
    static GroupInfo[] _groupList = Array.Empty<GroupInfo>();

    static string? _clickSound;
    static int _clickVol = 40;
    static byte[]? _clickWav;
    static byte[]? _clickPlay;
    static int _clickPlayVol = -1;
    static GCHandle _clickPin;
    static string _tipText = "";
    static Vector2 _tipPos;

    static readonly string[] _audioModes = { "Off", "Normal", "Full" };
    static readonly string[] _actLabels = { "Push to Talk", "Voice" };
    static readonly string[] _scaleLabels = { "Auto", "1x", "2x", "3x", "4x" };

    // ---- scale, font and drawing state ----

    static int _guiScaleSetting;        // 0 = automatic, else 1..4
    static int _k = 2;                  // screen pixels per GUI pixel
    static ImFontPtr _font;
    static bool _fontPixel;             // true when the game's pixel font loaded
    static float _fontSizePerPx = 11f;  // font size that makes one font pixel one screen pixel
    static float _fontCapMid = 5.5f;    // font px from line top to the middle of a capital letter
    static float _fontPx = 26f;         // font size that maps one font pixel to one GUI pixel
    static float _capMid = 5.5f;        // GUI px from line top to the middle of a capital letter
    static ImFontPtr _fontTitle;        // Minecraft Ten from the game, for panel titles
    static float _titlePx;
    static ImDrawListPtr _dl;
    static Vector2 _origin;             // screen position of GUI (0,0) for current drawing
    static float _panelH;
    static int _lastScreen = -1;
    static readonly float[] _scroll = new float[4];
    static readonly float[] _contentH = new float[4];
    static readonly RosterEntry?[] _rowBuf = new RosterEntry?[64];

    static uint Col(byte r, byte g, byte b)
    {
        return 0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | r;
    }

    static readonly uint CBorder = Col(0x1E, 0x1E, 0x1F);
    static readonly uint CPanel = Col(0x31, 0x32, 0x33);
    static readonly uint CPanelHi = Col(0x5A, 0x5B, 0x5C);
    static readonly uint CPanelLo = Col(0x23, 0x23, 0x24);
    static readonly uint CDivider = Col(0x23, 0x23, 0x24);
    static readonly uint CWell = Col(0x1E, 0x1E, 0x1F);
    static readonly uint CWellEdge = Col(0x6B, 0x6C, 0x6E);
    static readonly uint CSurface = Col(0x48, 0x49, 0x4A);
    static readonly uint CText = 0xFFFFFFFFu;
    static readonly uint CDim = Col(0xB0, 0xB1, 0xB3);
    static readonly uint CDimmer = Col(0x8C, 0x8D, 0x90);
    static readonly uint CGreen = Col(0x3C, 0x85, 0x27);
    static readonly uint CGreenLite = Col(0x6C, 0xC3, 0x49);
    static readonly uint CRed = Col(0xD9, 0x36, 0x36);
    static readonly uint CGold = Col(0xE8, 0xB9, 0x31);
    static readonly uint CTalkRow = Col(0x2E, 0x3A, 0x2C);
    static readonly uint CKnob = Col(0xE6, 0xE6, 0xE8);
    static readonly uint CKnobHover = 0xFFFFFFFFu;
    static readonly uint CKnobEdge = Col(0x8C, 0x8D, 0x90);
    static readonly uint CSwitchOff = Col(0x6B, 0x6C, 0x6E);

    struct BtnStyle
    {
        public uint Face;
        public uint Hover;
        public uint Press;
        public uint Hi;
        public uint Edge;
        public uint Text;
    }

    static readonly BtnStyle BLight = new() { Face = Col(0xD0, 0xD1, 0xD4), Hover = Col(0xB9, 0xBA, 0xBD), Press = Col(0xB1, 0xB2, 0xB5), Hi = Col(0xF2, 0xF2, 0xF3), Edge = Col(0x8C, 0x8D, 0x90), Text = Col(0x1E, 0x1E, 0x1F) };
    static readonly BtnStyle BGreen = new() { Face = Col(0x3C, 0x85, 0x27), Hover = Col(0x4A, 0x9B, 0x32), Press = Col(0x2A, 0x64, 0x1C), Hi = Col(0x6C, 0xC3, 0x49), Edge = Col(0x1D, 0x4D, 0x13), Text = 0xFFFFFFFFu };
    static readonly BtnStyle BRed = new() { Face = Col(0xCA, 0x36, 0x36), Hover = Col(0xDB, 0x4A, 0x4A), Press = Col(0xA8, 0x2A, 0x2A), Hi = Col(0xE8, 0x6E, 0x6E), Edge = Col(0x7A, 0x1A, 0x1A), Text = 0xFFFFFFFFu };
    static readonly BtnStyle BOff = new() { Face = Col(0x4A, 0x4B, 0x4C), Hover = Col(0x4A, 0x4B, 0x4C), Press = Col(0x4A, 0x4B, 0x4C), Hi = Col(0x5A, 0x5B, 0x5C), Edge = Col(0x2A, 0x2B, 0x2C), Text = Col(0x8C, 0x8D, 0x90) };

    // ---- font ----

    static void LoadUiFont(ImGuiIOPtr io)
    {
        // FreeType without smoothing, set before any font is added so every font uses it.
        try
        {
            nint cimgui = GetModuleHandleW("cimgui.dll");
            if (cimgui != 0 && NativeLibrary.TryGetExport(cimgui, "ImGuiFreeType_GetFontLoader", out nint fn))
            {
                ImFontLoader* loader = ((delegate* unmanaged[Cdecl]<ImFontLoader*>)fn)();
                if (loader != null)
                {
                    io.Fonts.SetFontLoader(loader);
                    // No hinting: the outlines already sit on the pixel grid and we only ever draw
                    // at whole-number scales, so hinting can only move edges off it.
                    io.Fonts.FontLoaderFlags = (uint)(ImGuiFreeTypeLoaderFlags.Monochrome | ImGuiFreeTypeLoaderFlags.NoHinting);
                    Log.Write("ui font: freetype, monochrome");
                }
            }
            else
            {
                Log.Write("ui font: freetype loader not exported, text may be soft");
            }
        }
        catch (Exception ex)
        {
            Log.Write("ui font: freetype setup failed: " + ex.Message);
        }

        // Body text: the Ore UI's own pixel font (Java-style glyphs, outlines exactly on the pixel
        // grid, 100 units per pixel, line height 9 px). Bedrock's older Mojangles has a different
        // k and f and a half-pixel offset, so it is only the fallback.
        string? path = FindOreUiFont("Minecraft-Seven-Pixel-Perfect-");
        if (path != null)
        {
            _fontSizePerPx = 9f;     // ascender 800 - descender -100 = 900 units = 9 px
            _fontCapMid = 4.5f;      // ascent 8 px, capitals 7 px tall
        }
        else
        {
            path = FindGameFile("data/fonts/Mojangles.ttf");
            _fontSizePerPx = 11f;    // 900 - (-200) = 1100 units = 11 px
            _fontCapMid = 5.5f;      // ascent 9 px, capitals 7 px tall
        }
        if (path != null)
        {
            ImFontConfigPtr cfg = ImGui.ImFontConfig();
            cfg.OversampleH = 1;
            cfg.OversampleV = 1;
            cfg.PixelSnapH = true;
            cfg.PixelSnapV = true;
            _font = io.Fonts.AddFontFromFileTTF(path, 22f, cfg);
        }
        _fontPixel = path != null && !_font.IsNull;
        if (_fontPixel)
        {
            Log.Write("ui font: " + path);
        }
        else
        {
            Log.Write("ui font: no game pixel font found, using the ImGui default font");
            _font = io.Fonts.AddFontDefault();
        }
        LoadTitleFont(io);
    }

    // Both fonts ship with every Bedrock install, so the mod doesn't carry Mojang's font files.
    static void LoadTitleFont(ImGuiIOPtr io)
    {
        string? path = FindGameFile("data/resource_packs/vanilla/font/minecraft-ten.ttf");
        if (path == null)
        {
            Log.Write("ui font: Minecraft Ten not found, titles use the body font");
            return;
        }
        ImFontConfigPtr cfg = ImGui.ImFontConfig();
        cfg.OversampleH = 1;
        cfg.OversampleV = 1;
        cfg.PixelSnapH = true;
        cfg.PixelSnapV = true;
        _fontTitle = io.Fonts.AddFontFromFileTTF(path, 22f, cfg);
        Log.Write(_fontTitle.IsNull ? "ui font: could not load " + path : "ui title font: " + path);
    }

    // Ore UI font files carry a build hash in their names, e.g. Minecraft-Seven-Pixel-Perfect-c4a4....ttf.
    static string? FindOreUiFont(string prefix)
    {
        try
        {
            string? anchor = FindGameFile("data/gui/dist/hbui/NOTICE.txt");
            string? dir = anchor != null ? Path.Combine(Path.GetDirectoryName(anchor)!, "fonts") : null;
            if (dir == null || !Directory.Exists(dir))
            {
                return null;
            }
            foreach (string f in Directory.GetFiles(dir, prefix + "*.ttf"))
            {
                string rest = Path.GetFileNameWithoutExtension(f).Substring(prefix.Length);
                if (!rest.Contains('-'))
                {
                    return f; // the regular weight: just the hash after the prefix, no Bold-/Italic-
                }
            }
        }
        catch
        {
        }
        return null;
    }

    static string? FindGameFile(string relative)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            string? dir = exe != null ? Path.GetDirectoryName(exe) : null;
            for (int i = 0; i < 3 && dir != null; i++)
            {
                string p = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(p))
                {
                    return p;
                }
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch
        {
        }
        return null;
    }

    static void UpdateFontSize()
    {
        if (!_fontPixel)
        {
            _fontPx = 13f * _k;
            _capMid = 6f;
            return;
        }
        // FreeType sizes a font by ascender - descender, so these sizes are exact whole numbers.
        _fontPx = _fontSizePerPx * _k;
        _capMid = _fontCapMid;
        if (!_fontTitle.IsNull)
        {
            // Minecraft Ten: ascender 990 - descender -250 = 1240 units, one font pixel is 70 units.
            _titlePx = 1240f / 70f * _k;
        }
    }

    // Panel title in Minecraft Ten (capitals 10 GUI px tall), centred on cy.
    static void TitleTxt(float x, float cy, string s, float maxW)
    {
        if (_fontTitle.IsNull)
        {
            Txt(x, cy, Ellipsize(s, maxW), CText);
            return;
        }
        ImGui.PushFont(_fontTitle, _titlePx);
        string t = s;
        while (t.Length > 1 && ImGui.CalcTextSize(t).X > maxW * _k)
        {
            t = t.Substring(0, t.Length - 1);
        }
        ImGui.PopFont();
        if (t.Length < s.Length)
        {
            t = t.Substring(0, Math.Max(1, t.Length - 2)) + "..";
        }
        // Ascent 990 units, cap height 700: capitals start 4 px below the line top.
        _dl.AddText(_fontTitle, _titlePx, O(x, MathF.Round(cy - 9f)), CText, t);
    }

    // ---- scale ----

    static int GuiScaleFor(float vpW, float vpH)
    {
        int k = _guiScaleSetting > 0 ? _guiScaleSetting : (int)MathF.Floor(vpH / 450f);
        if (k < 1)
        {
            k = 1;
        }
        while (k > 1 && (vpW < 260f * k || vpH < 220f * k))
        {
            k--;
        }
        return k;
    }

    // ---- primitives (all coordinates in GUI px) ----

    static Vector2 O(float x, float y)
    {
        return new Vector2(_origin.X + x * _k, _origin.Y + y * _k);
    }

    static void R(float x0, float y0, float x1, float y1, uint c)
    {
        _dl.AddRectFilled(O(x0, y0), O(x1, y1), c);
    }

    static void Icon(Ic icon, float x, float y, uint tint)
    {
        Vector2 p = O(x, y);
        DrawIconAt(_dl, icon, p.X, p.Y, _k, tint);
    }

    static void Head(string name, float x, float y, float facePx)
    {
        if (TryGetFace(name, out uint[] face))
        {
            Vector2 p = O(x, y);
            DrawFaceAt(_dl, face, p.X, p.Y, facePx * _k, CSurface);
            return;
        }
        R(x, y, x + 8 * facePx, y + 8 * facePx, CSurface);
        string initial = name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "?";
        Txt(x + 4 * facePx, y + 4 * facePx, initial, CText, 1);
    }

    static float TextW(string s)
    {
        if (s.Length == 0)
        {
            return 0f;
        }
        ImGui.PushFont(_font, _fontPx);
        float w = ImGui.CalcTextSize(s).X;
        ImGui.PopFont();
        return MathF.Ceiling(w / _k);
    }

    // Draws text with its capitals centred on cy. align: 0 left, 1 centre, 2 right.
    static void Txt(float x, float cy, string s, uint col, int align = 0)
    {
        if (s.Length == 0)
        {
            return;
        }
        float w = align == 0 ? 0f : TextW(s);
        float tx = align == 1 ? x - MathF.Floor(w * 0.5f) : align == 2 ? x - w : x;
        float ty = MathF.Round(cy - _capMid);
        _dl.AddText(_font, _fontPx, O(MathF.Round(tx), ty), col, s);
    }

    static string Ellipsize(string text, float maxW)
    {
        if (TextW(text) <= maxW)
        {
            return text;
        }
        for (int len = text.Length - 1; len > 0; len--)
        {
            string t = text.Substring(0, len) + "..";
            if (TextW(t) <= maxW)
            {
                return t;
            }
        }
        return "..";
    }

    static bool Hit(string id, float x, float y, float w, float h, out bool hovered, out bool active)
    {
        ImGui.SetCursorScreenPos(O(x, y));
        bool clicked = ImGui.InvisibleButton(id, new Vector2(Math.Max(1f, w * _k), Math.Max(1f, h * _k)));
        hovered = ImGui.IsItemHovered();
        active = ImGui.IsItemActive();
        return clicked;
    }

    static void TipFor(string text)
    {
        if (ImGui.IsItemHovered())
        {
            _tipText = text;
            _tipPos = ImGui.GetMousePos();
        }
    }

    // ---- widgets ----

    static void PanelBg(float w, float h)
    {
        R(0f, 0f, w, h, CBorder);
        R(1f, 1f, w - 1f, h - 1f, CPanel);
        R(1f, 1f, w - 1f, 2f, CPanelHi);
        R(1f, h - 2f, w - 1f, h - 1f, CPanelLo);
    }

    // Title text plus a close button. Returns true when the close button was clicked.
    static bool TitleBar(float w, string title)
    {
        TitleTxt(7f, 13f, title.ToUpperInvariant(), w - 40f);
        bool clicked = Hit("##close", w - 23f, 5f, 16f, 16f, out bool hv, out _);
        if (hv)
        {
            R(w - 23f, 5f, w - 7f, 21f, CSurface);
        }
        Icon(Ic.Close, w - 23f, 5f, CText);
        TipFor("Close");
        if (clicked)
        {
            PlayClick();
        }
        return clicked;
    }

    // Divider plus the footer's button row; returns the y of the buttons (20 tall).
    static float Footer(float w, float h)
    {
        R(1f, h - 35f, w - 1f, h - 34f, CDivider);
        return h - 28f;
    }

    // Section label with a divider above it; returns the y below it.
    static float Section(float x, float y, float w, string label, bool divider = true)
    {
        if (divider)
        {
            R(x, y, x + w, y + 1f, CDivider);
        }
        Txt(x, y + 10f, label, CDim);
        return y + 19f;
    }

    static void BtnFrame(float x, float y, float w, float h, in BtnStyle s, bool hov, bool act, out float top, out float bottom)
    {
        float off = act ? 1f : 0f;
        R(x, y + off, x + w, y + h, CBorder);
        uint face = act ? s.Press : (hov ? s.Hover : s.Face);
        R(x + 1f, y + 1f + off, x + w - 1f, y + h - 1f, face);
        R(x + 1f, y + 1f + off, x + w - 1f, y + 2f + off, s.Hi);
        if (!act)
        {
            R(x + 1f, y + h - 3f, x + w - 1f, y + h - 1f, s.Edge);
        }
        top = y + 2f + off;
        bottom = act ? y + h - 1f : y + h - 3f;
    }

    // Button with a label, an icon, or both. Tall buttons (34+) put the icon above the label.
    static bool Button(string id, float x, float y, float w, float h, string label, in BtnStyle style, Ic icon = Ic.Count, bool enabled = true)
    {
        bool clicked = Hit(id, x, y, w, h, out bool hv, out bool ac);
        BtnStyle s = enabled ? style : BOff;
        if (!enabled)
        {
            clicked = false;
            hv = false;
            ac = false;
        }
        BtnFrame(x, y, w, h, s, hv, ac, out float top, out float bottom);
        float cy = MathF.Floor((top + bottom) * 0.5f);
        bool hasIcon = icon != Ic.Count;
        if (hasIcon && label.Length > 0 && h >= 34f)
        {
            Icon(icon, x + MathF.Floor((w - 16f) * 0.5f), top + 3f, s.Text);
            Txt(x + MathF.Floor(w * 0.5f), bottom - 7f, label, s.Text, 1);
        }
        else if (hasIcon && label.Length > 0)
        {
            float gw = 20f + TextW(label);
            float gx = x + MathF.Floor((w - gw) * 0.5f);
            Icon(icon, gx, MathF.Floor((top + bottom) * 0.5f - 8f), s.Text);
            Txt(gx + 20f, cy, label, s.Text);
        }
        else if (hasIcon)
        {
            Icon(icon, x + MathF.Floor((w - 16f) * 0.5f), MathF.Floor((top + bottom) * 0.5f - 8f), s.Text);
        }
        else
        {
            Txt(x + MathF.Floor(w * 0.5f), cy, Ellipsize(label, w - 6f), s.Text, 1);
        }
        if (clicked)
        {
            PlayClick();
        }
        return clicked;
    }

    // Buttons joined edge to edge; the selected one is green.
    static bool Segmented(string id, float x, float y, float w, float h, string[] labels, ref int sel)
    {
        int n = labels.Length;
        float total = w + (n - 1);
        bool changed = false;
        for (int i = 0; i < n; i++)
        {
            float a = MathF.Floor(total * i / n);
            float b = MathF.Floor(total * (i + 1) / n);
            if (Button(id + i, x + a - i, y, b - a, h, labels[i], i == sel ? BGreen : BLight) && sel != i)
            {
                sel = i;
                changed = true;
            }
        }
        return changed;
    }

    // 24x12 switch.
    static bool Toggle(string id, float x, float y, ref bool on)
    {
        const float w = 24f;
        const float h = 12f;
        bool clicked = Hit(id, x, y, w, h, out bool hv, out _);
        R(x, y, x + w, y + h, CBorder);
        R(x + 1f, y + 1f, x + w - 1f, y + h - 1f, on ? CGreen : CSwitchOff);
        if (on)
        {
            R(x + 5f, y + 3f, x + 6f, y + 9f, CText);
        }
        float kx = on ? x + w - 11f : x + 1f;
        R(on ? kx - 1f : kx + 10f, y + 1f, on ? kx : kx + 11f, y + h - 1f, CBorder);
        R(kx, y + 1f, kx + 10f, y + h - 1f, hv ? CKnobHover : CKnob);
        R(kx, y + h - 3f, kx + 10f, y + h - 1f, CKnobEdge);
        if (clicked)
        {
            on = !on;
            PlayClick();
        }
        return clicked;
    }

    // 11 px tall slider: dark track, green fill, square knob.
    static bool Slider(string id, float x, float y, float w, ref float value, float min, float max, float step)
    {
        const float h = 11f;
        const float kw = 6f;
        Hit(id, x, y, w, h, out bool hv, out bool ac);
        if (ImGui.IsItemActivated())
        {
            PlayClick();
        }
        bool changed = false;
        if (ac)
        {
            float t = (ImGui.GetMousePos().X - O(x + kw * 0.5f, 0f).X) / ((w - kw) * _k);
            t = Math.Clamp(t, 0f, 1f);
            float nv = min + t * (max - min);
            if (step > 0f)
            {
                nv = MathF.Round(nv / step) * step;
            }
            if (nv != value)
            {
                value = nv;
                changed = true;
            }
        }
        float tt = max > min ? Math.Clamp((value - min) / (max - min), 0f, 1f) : 0f;
        float kx = x + MathF.Round(tt * (w - kw));
        R(x, y + 3f, x + w, y + 8f, CBorder);
        if (kx > x)
        {
            R(x + 1f, y + 4f, kx + 1f, y + 7f, CGreen);
        }
        R(kx, y, kx + kw, y + h, CBorder);
        R(kx + 1f, y + 1f, kx + kw - 1f, y + h - 1f, ac ? BLight.Press : (hv ? CKnobHover : BLight.Face));
        R(kx + 1f, y + h - 3f, kx + kw - 1f, y + h - 1f, CKnobEdge);
        return changed;
    }

    static void Field(string id, float x, float y, float w, float h, ref string value, string hint, bool password)
    {
        R(x, y, x + w, y + h, CWellEdge);
        R(x + 1f, y + 1f, x + w - 1f, y + h - 1f, CWell);
        ImGui.PushFont(_font, _fontPx);
        float lineH = ImGui.GetTextLineHeight();
        float padY = MathF.Max(0f, MathF.Floor(((h - 2f) * _k - lineH) * 0.5f));
        ImGui.SetCursorScreenPos(O(x + 1f, y + 1f));
        ImGui.SetNextItemWidth((w - 2f) * _k);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, 0u);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, 0u);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, 0u);
        ImGui.PushStyleColor(ImGuiCol.Text, CText);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, CDim);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(3f * _k, padY));
        ImGui.InputTextWithHint(id, hint, ref value, (nuint)64, password ? ImGuiInputTextFlags.Password : ImGuiInputTextFlags.None);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(5);
        ImGui.PopFont();
    }

    static void Chevron(float cx, float cy, uint col)
    {
        R(cx - 3f, cy - 2f, cx + 4f, cy - 1f, col);
        R(cx - 2f, cy - 1f, cx + 3f, cy, col);
        R(cx - 1f, cy, cx + 2f, cy + 1f, col);
        R(cx, cy + 1f, cx + 1f, cy + 2f, col);
    }

    static void Dropdown(string id, float x, float y, float w, float h, string[] options, ref int current)
    {
        string pop = id + "_pop";
        bool open = ImGui.IsPopupOpen(pop);
        bool clicked = Hit(id, x, y, w, h, out bool hv, out bool ac);
        BtnFrame(x, y, w, h, BLight, hv, ac || open, out float top, out float bottom);
        int cur = current < 0 || current >= options.Length ? 0 : current;
        float cy = MathF.Floor((top + bottom) * 0.5f);
        Txt(x + 5f, cy, Ellipsize(options.Length > 0 ? options[cur] : "", w - 20f), BLight.Text);
        Chevron(x + w - 9f, cy, BLight.Text);
        if (clicked)
        {
            PlayClick();
            if (!open)
            {
                ImGui.OpenPopup(pop);
            }
        }

        const float rowH = 16f;
        float popW = w;
        for (int i = 0; i < options.Length; i++)
        {
            popW = MathF.Max(popW, TextW(options[i]) + 14f);
        }
        float popH = options.Length * rowH + 2f;
        Vector2 vpSize = ImGui.GetMainViewport().Size;
        float popTop = y + h + 1f;
        if (O(0f, popTop + popH).Y > vpSize.Y - 4f)
        {
            popTop = y - 1f - popH;
        }
        ImGui.SetNextWindowPos(O(x, popTop), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(popW * _k, popH * _k), ImGuiCond.Always);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, 0u);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 0f);
        if (ImGui.BeginPopup(pop, ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize))
        {
            ImDrawListPtr savedDl = _dl;
            Vector2 savedOrigin = _origin;
            _dl = ImGui.GetWindowDrawList();
            _origin = ImGui.GetWindowPos();
            R(0f, 0f, popW, popH, CBorder);
            R(1f, 1f, popW - 1f, popH - 1f, CPanel);
            for (int i = 0; i < options.Length; i++)
            {
                float ry = 1f + i * rowH;
                bool oc = Hit(id + "_o" + i, 0f, ry, popW, rowH, out bool ohv, out _);
                if (ohv)
                {
                    R(1f, ry, popW - 1f, ry + rowH, CSurface);
                }
                if (i == cur)
                {
                    R(1f, ry + 2f, 3f, ry + rowH - 2f, CGreenLite);
                }
                Txt(7f, ry + 8f, options[i], CText);
                if (oc)
                {
                    current = i;
                    ImGui.CloseCurrentPopup();
                    PlayClick();
                }
            }
            _dl = savedDl;
            _origin = savedOrigin;
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
    }

    // ---- scroll areas ----

    static int _scId;
    static float _scX;
    static float _scY;
    static float _scW;
    static float _scH;
    static Vector2 _scOrigin;

    // Starts a clipped, scrollable area. Its scroll bar sits just inside its right edge.
    static void BeginScroll(int id, float x, float y, float w, float h)
    {
        _scId = id;
        _scX = x;
        _scY = y;
        _scW = w;
        _scH = h;
        float max = MathF.Max(0f, _contentH[id] - h);
        if (max > 0f && ImGui.IsMouseHoveringRect(O(x, y), O(x + w, y + h), false))
        {
            float wheel = ImGui.GetIO().MouseWheel;
            if (wheel != 0f)
            {
                _scroll[id] -= wheel * 24f;
            }
        }
        _scroll[id] = MathF.Round(Math.Clamp(_scroll[id], 0f, max));
        ImGui.PushClipRect(O(x, y), O(x + w, y + h), true);
        _scOrigin = _origin;
        _origin = new Vector2(_origin.X, _origin.Y - _scroll[id] * _k);
    }

    // Ends the area; contentBottom is the y just below the last item.
    static void EndScroll(float contentBottom)
    {
        _origin = _scOrigin;
        ImGui.PopClipRect();
        int id = _scId;
        _contentH[id] = contentBottom - _scY;
        float max = MathF.Max(0f, _contentH[id] - _scH);
        if (max <= 0f)
        {
            return;
        }
        float bx = _scX + _scW + 2f;
        R(bx, _scY, bx + 5f, _scY + _scH, CWell);
        float thumbH = MathF.Max(12f, MathF.Floor(_scH * _scH / _contentH[id]));
        bool drag = Hit("##scroll" + id, bx, _scY, 5f, _scH, out bool hv, out bool ac);
        if (ac)
        {
            float t = (ImGui.GetMousePos().Y - O(0f, _scY + thumbH * 0.5f).Y) / ((_scH - thumbH) * _k);
            _scroll[id] = MathF.Round(Math.Clamp(t, 0f, 1f) * max);
        }
        float ty = _scY + MathF.Round((_scH - thumbH) * _scroll[id] / max);
        R(bx, ty, bx + 5f, ty + thumbH, hv || ac ? Col(0xA3, 0xA4, 0xA6) : CDimmer);
        R(bx, ty, bx + 5f, ty + 1f, Col(0xC4, 0xC5, 0xC7));
        R(bx, ty + thumbH - 1f, bx + 5f, ty + thumbH, CPanelHi);
        _ = drag;
    }

    // ---- frame ----

    static void DrawUi()
    {
        if (_screen == 4)
        {
            _screen = 1;
        }
        var vp = ImGui.GetMainViewport();
        _k = GuiScaleFor(vp.Size.X, vp.Size.Y);
        UpdateFontSize();

        float w;
        float h;
        switch (_screen)
        {
            case 1: w = 240f; h = 330f; break;
            case 2: w = 220f; h = GroupPanelHeight(); break;
            case 3: w = 240f; h = MathF.Min(330f, 42f + MathF.Max(76f, PeerRowCount() * 41f) + 4f + 35f); break;
            default: w = 220f; h = MainH; break;
        }
        float maxH = MathF.Floor((vp.Size.Y - 16f) / _k);
        if (h > maxH)
        {
            h = maxH;
        }
        _panelH = h;
        if (_screen != _lastScreen)
        {
            _lastScreen = _screen;
            Array.Clear(_scroll);
        }

        Vector2 size = new(w * _k, h * _k);
        Vector2 pos = new(MathF.Floor(vp.Pos.X + (vp.Size.X - size.X) * 0.5f), MathF.Floor(vp.Pos.Y + (vp.Size.Y - size.Y) * 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, 0u);
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGuiWindowFlags flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse
            | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (ImGui.Begin("BedrockVoiceChat", flags))
        {
            _dl = ImGui.GetWindowDrawList();
            _origin = ImGui.GetWindowPos();
            _tipText = "";
            PanelBg(w, h);
            switch (_screen)
            {
                case 1: DrawSettings(); break;
                case 2: DrawGroup(); break;
                case 3: DrawVolumes(); break;
                default: DrawMain(); break;
            }
            if (_tipText.Length > 0)
            {
                DrawTooltip(_tipText, _tipPos);
            }
        }
        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(4);
    }

    static void DrawTooltip(string text, Vector2 mouse)
    {
        ImDrawListPtr saved = _dl;
        Vector2 savedOrigin = _origin;
        _dl = ImGui.GetForegroundDrawList();
        float tw = TextW(text) + 12f;
        Vector2 vp = ImGui.GetMainViewport().Size;
        float bx = MathF.Floor(mouse.X + 10f * _k);
        float by = MathF.Floor(mouse.Y + 12f * _k);
        if (bx + tw * _k > vp.X)
        {
            bx = MathF.Floor(mouse.X - tw * _k - 4f * _k);
        }
        _origin = new Vector2(bx, by);
        R(0f, 0f, tw, 20f, CBorder);
        R(1f, 1f, tw - 1f, 19f, CPanel);
        R(1f, 1f, tw - 1f, 2f, CPanelHi);
        Txt(6f, 10f, text, CText);
        _dl = saved;
        _origin = savedOrigin;
    }

    // ---- main screen ----

    const float MainH = 262f;

    static void DrawMain()
    {
        const float w = 220f;
        if (TitleBar(w, "Voice Chat"))
        {
            ToggleMenu();
            return;
        }
        float y = 26f;
        bool conn = _connected;
        Icon(conn ? Ic.Signal : Ic.Warning, 7f, y + 3f, CText);
        if (conn)
        {
            string who = DisplayName();
            Txt(29f, y + 6f, "Voice server connected", CText);
            Txt(29f, y + 17f, Ellipsize("Signed in as " + who, w - 36f), CDim);
        }
        else
        {
            // Connection diagnostics, as the Linux README asks players to report them:
            // whether the key pair was made, how many packets went out, where to, and any error.
            string key = _keyOk ? "key ok" : "key FAIL";
            string where = _netErr.Length > 0 ? _netErr : (_relayEp.Length > 0 ? _relayEp : "no server address yet");
            Hit("##netstatus", 7f, y, w - 14f, 24f, out _, out _);
            TipFor("Connecting... " + key + "  sent " + _sendCount + (_relayEp.Length > 0 ? "  " + _relayEp : "") + (_netErr.Length > 0 ? "  " + _netErr : ""));
            Txt(29f, y + 6f, "Connecting...  sent " + _sendCount, CGold);
            Txt(29f, y + 17f, Ellipsize(key + "  " + where, w - 36f), _keyOk ? CDim : CRed);
        }
        y += 28f;

        y = Section(7f, y, w - 14f, "Microphone");
        MicMeter(7f, y, w - 14f);
        y += 13f;

        float cw = MathF.Floor((w - 14f - 8f) / 3f);
        float c0 = 7f;
        float c1 = 7f + cw + 4f;
        float c2 = w - 7f - cw;
        if (Button("##mute", c0, y, cw, 38f, _muted ? "Unmute" : "Mute", BLight, _muted ? Ic.MicOff : Ic.Mic))
        {
            _muted = !_muted;
        }
        TipFor("Mute key: " + _muteKeyName);
        if (Button("##deaf", c1, y, cw, 38f, _deafened ? "Undeafen" : "Deafen", BLight, _deafened ? Ic.Deafen : Ic.Speaker))
        {
            _deafened = !_deafened;
            if (_deafened)
            {
                _muted = true;
            }
        }
        TipFor("Deafen key: " + _deafenKeyName);
        if (Button("##groups", c2, y, cw, 38f, "Groups", BLight, Ic.Group, _openedInGame))
        {
            _screen = 2;
        }
        if (!_openedInGame)
        {
            TipFor("Join a world to use groups");
        }
        y += 42f;
        if (Button("##volumes", c0, y, cw, 38f, "Volumes", BLight, Ic.Sliders))
        {
            _screen = 3;
        }
        if (Button("##settings", c1, y, cw, 38f, "Settings", BLight, Ic.Gear))
        {
            _screen = 1;
        }
        if (Button("##hide", c2, y, cw, 38f, _hidden ? "Show HUD" : "Hide HUD", BLight, _hidden ? Ic.Eye : Ic.EyeOff))
        {
            _hidden = !_hidden;
        }
        y += 42f;

        y = Section(7f, y, w - 14f, "Activation");
        int seg = _voiceMode == 1 ? 0 : 1;
        if (Segmented("##act", 7f, y, w - 14f, 20f, _actLabels, ref seg))
        {
            _voiceMode = seg == 0 ? 1 : 0;
        }
        y += 24f;
        Txt(7f, y + 5f, "Menu: " + _openKeyName, CDim);
        if (_voiceMode == 1)
        {
            Txt(w - 7f, y + 5f, "Talk: " + _pttKeyName, CDim, 2);
        }

        float fy = Footer(w, MainH);
        float half = MathF.Floor((w - 14f - 6f) * 0.5f);
        if (Button("##closebtn", 7f, fy, half, 20f, "Close", BLight))
        {
            ToggleMenu();
            return;
        }
        long now = Environment.TickCount64;
        bool armed = now < _ejectArmUntil;
        if (Button("##eject", 7f + half + 6f, fy, w - 14f - half - 6f, 20f, armed ? "Confirm?" : "Eject", armed ? BRed : BLight, Ic.Power))
        {
            if (armed)
            {
                _ejectArmUntil = 0;
                ToggleMenu();
                Eject();
                return;
            }
            _ejectArmUntil = now + 3000;
        }
        TipFor("Turns voice chat off until Minecraft restarts");
    }

    static void MicMeter(float x, float y, float w)
    {
        R(x, y, x + w, y + 9f, CBorder);
        float t = Math.Clamp((_micLevel + 60f) / 60f, 0f, 1f);
        if (_muted || !_micConnected)
        {
            t = 0f;
        }
        int segs = (int)((w - 1f) / 6f);
        int lit = (int)MathF.Round(t * segs);
        for (int i = 0; i < segs; i++)
        {
            float sx = x + 1f + i * 6f;
            R(sx, y + 1f, sx + 5f, y + 8f, i < lit ? CGreen : CPanel);
        }
        if (_voiceMode == 0 && !_vadAuto)
        {
            float tx = x + 1f + MathF.Round(Math.Clamp((_vadThreshold + 60f) / 60f, 0f, 1f) * (w - 3f));
            R(tx, y, tx + 1f, y + 9f, CText);
        }
    }

    // ---- settings screen ----

    static float _rx0 = 7f;
    static float _rx1 = 226f;

    static float DropRow(float y, string label, string id, string[] options, ref int current)
    {
        Txt(_rx0, y + 10f, label, CText);
        Dropdown(id, _rx1 - 120f, y + 1f, 120f, 18f, options, ref current);
        return y + 22f;
    }

    static float SliderRow(float y, string label, string suffix, string id, ref float value, float min, float max, float step)
    {
        Txt(_rx0, y + 5f, label, CText);
        Txt(_rx1, y + 5f, (int)MathF.Round(value) + suffix, CDim, 2);
        Slider(id, _rx0, y + 12f, _rx1 - _rx0, ref value, min, max, step);
        return y + 28f;
    }

    static float ToggleRow(float y, string label, string id, ref bool on)
    {
        Txt(_rx0, y + 8f, label, CText);
        Toggle(id, _rx1 - 24f, y + 2f, ref on);
        return y + 18f;
    }

    static float KeyRow(float y, string label, string id, int target, string keyName)
    {
        Txt(_rx0, y + 10f, label, CText);
        bool listening = _listening == target;
        if (Button(id, _rx1 - 80f, y + 1f, 80f, 18f, listening ? "Press a key" : keyName, listening ? BGreen : BLight) && _listening == 0)
        {
            _listening = target;
            _listenStarted = true;
        }
        return y + 22f;
    }

    static void DrawSettings()
    {
        const float w = 240f;
        float h = _panelH;
        if (TitleBar(w, "Voice Settings"))
        {
            _listening = 0;
            ToggleMenu();
            return;
        }
        float top = 26f;
        float bottom = h - 35f;
        BeginScroll(1, 1f, top, w - 12f, bottom - top);
        _rx0 = 7f;
        _rx1 = w - 14f;
        float cw = _rx1 - _rx0;
        float y = top;

        y = Section(_rx0, y, cw, "Devices", false);
        int prevMic = _micSel;
        y = DropRow(y, "Microphone", "##micdev", _micNames, ref _micSel);
        if (_micSel != prevMic)
        {
            SelectMic(_micSel);
        }
        int prevSpk = _spkSel;
        y = DropRow(y, "Speaker", "##spkdev", _spkNames, ref _spkSel);
        if (_spkSel != prevSpk)
        {
            SelectSpk(_spkSel);
        }

        y = Section(_rx0, y + 4f, cw, "Volume");
        y = SliderRow(y, "Voice Chat Volume", "%", "##vol", ref _masterVolume, 0f, 200f, 1f);
        y = SliderRow(y, "Microphone Gain", " dB", "##gain", ref _micGain, -30f, 30f, 1f);
        float cv = _clickVol;
        y = SliderRow(y, "Click Volume", "%", "##click", ref cv, 0f, 100f, 1f);
        _clickVol = (int)MathF.Round(cv);

        y = Section(_rx0, y + 2f, cw, "Microphone");
        y = ToggleRow(y, "Noise Suppression", "##ns", ref _noiseSupp);
        y = ToggleRow(y, "Echo Cancellation", "##aec", ref _aec);
        y = ToggleRow(y, "Automatic Gain", "##ag", ref _gainAuto);
        y = ToggleRow(y, "Microphone Test", "##mt", ref _micTest);

        y = Section(_rx0, y + 4f, cw, "Activation");
        int seg = _voiceMode == 1 ? 0 : 1;
        if (Segmented("##sact", _rx0, y, cw, 20f, _actLabels, ref seg))
        {
            _voiceMode = seg == 0 ? 1 : 0;
        }
        y += 24f;
        if (_voiceMode == 0)
        {
            y = ToggleRow(y, "Automatic Threshold", "##vadauto", ref _vadAuto);
            y = SliderRow(y, "Activation Threshold", " dB", "##vadthr", ref _vadThreshold, -60f, 0f, 1f);
        }

        y = Section(_rx0, y + 4f, cw, "3D Audio");
        Segmented("##3d", _rx0, y, cw, 20f, _audioModes, ref _audio3d);
        y += 24f;

        y = Section(_rx0, y + 4f, cw, "GUI Scale");
        int gs = _guiScaleSetting;
        if (Segmented("##scale", _rx0, y, cw, 20f, _scaleLabels, ref gs))
        {
            _guiScaleSetting = gs;
        }
        y += 24f;
        var vp = ImGui.GetMainViewport();
        int saved = _guiScaleSetting;
        _guiScaleSetting = 0;
        int autoK = GuiScaleFor(vp.Size.X, vp.Size.Y);
        _guiScaleSetting = saved;
        Txt(_rx0, y + 5f, "Auto is " + autoK + "x on this screen", CDim);
        y += 14f;

        y = Section(_rx0, y + 4f, cw, "Privacy");
        y = ToggleRow(y, "Download Player Faces", "##faces", ref _faceDownloads);
        Txt(_rx0, y + 5f, "Other players' faces come from mc-api.io", CDim);
        y += 14f;

        y = Section(_rx0, y + 4f, cw, "Keys");
        y = KeyRow(y, "Open Menu", "##kopen", 2, _openKeyName);
        y = KeyRow(y, "Mute", "##kmute", 3, _muteKeyName);
        y = KeyRow(y, "Deafen", "##kdeafen", 5, _deafenKeyName);
        y = KeyRow(y, "Push to Talk", "##kptt", 1, _pttKeyName);
        y = KeyRow(y, "Eject", "##keject", 4, _ejectKeyName);
        EndScroll(y + 6f);

        float fy = Footer(w, h);
        if (Button("##back", 7f, fy, w - 14f, 20f, "Back", BLight, Ic.Back))
        {
            _screen = 0;
            _listening = 0;
        }

        if (_listening != 0)
        {
            if (_listenStarted)
            {
                _listenStarted = false;
            }
            else
            {
                CaptureKey();
            }
        }
    }

    // ---- volumes screen ----

    static int PeerRowCount()
    {
        RosterEntry[] roster = _roster;
        int c = 0;
        for (int i = 0; i < roster.Length; i++)
        {
            if (!roster[i].Self)
            {
                c++;
            }
        }
        return c;
    }

    // Everyone but you, people who are talking first.
    static int PeerRows()
    {
        RosterEntry[] roster = _roster;
        int n = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < roster.Length && n < _rowBuf.Length; i++)
            {
                RosterEntry m = roster[i];
                if (m.Self)
                {
                    continue;
                }
                bool talking = !GetPrefs(m.Key).Muted && MemberSpeaking(m);
                if (talking == (pass == 0))
                {
                    _rowBuf[n++] = m;
                }
            }
        }
        return n;
    }

    static void EmptyBox(float x, float y, float w, string line1, string line2)
    {
        R(x, y, x + w, y + 64f, CWellEdge);
        R(x + 1f, y + 1f, x + w - 1f, y + 63f, CWell);
        Icon(Ic.Speaker, x + MathF.Floor((w - 16f) * 0.5f), y + 9f, CDimmer);
        Txt(x + MathF.Floor(w * 0.5f), y + 36f, line1, CText, 1);
        Txt(x + MathF.Floor(w * 0.5f), y + 50f, Ellipsize(line2, w - 8f), CDim, 1);
    }

    static void DrawVolumes()
    {
        const float w = 240f;
        float h = _panelH;
        if (TitleBar(w, "Player Volumes"))
        {
            ToggleMenu();
            return;
        }
        bool inGroup = _party.Length > 0;
        int n = PeerRows();
        Txt(7f, 33f, inGroup ? "Members of your group" : "Players in voice range", CDim);
        Txt(w - 7f, 33f, n + (inGroup ? " in group" : " nearby"), CDim, 2);
        float top = 42f;
        float bottom = h - 35f;
        if (n == 0)
        {
            EmptyBox(7f, top + 2f, w - 14f, inGroup ? "No one else here yet" : "No players nearby", inGroup ? "Members appear when they join" : "Players appear when in voice range");
        }
        else
        {
            BeginScroll(3, 1f, top, w - 12f, bottom - top);
            R(1f, top, w - 11f, top + 1f, CDivider);
            float y = top + 1f;
            float x0 = 7f;
            float x1 = w - 14f;
            for (int i = 0; i < n; i++)
            {
                RosterEntry m = _rowBuf[i]!;
                PeerPrefs p = GetPrefs(m.Key);
                bool talking = !p.Muted && MemberSpeaking(m);
                if (talking)
                {
                    R(1f, y, w - 11f, y + 40f, CTalkRow);
                }
                uint ring = p.Muted ? CRed : (talking ? CGreenLite : CBorder);
                R(x0, y + 3f, x0 + 18f, y + 21f, ring);
                Head(m.Name, x0 + 1f, y + 4f, 2f);
                float bx = x1 - 22f;
                ImGui.PushID(unchecked((int)m.Key) ^ (int)(m.Key >> 32));
                Txt(x0 + 24f, y + 12f, Ellipsize(m.Name, bx - 34f - x0 - 24f), p.Muted ? CDimmer : (talking ? CGreenLite : CText));
                Txt(bx - 5f, y + 12f, (int)MathF.Round(p.Volume) + "%", p.Muted ? CDimmer : CText, 2);
                if (Button("##mute", bx, y + 1f, 22f, 22f, "", BLight, p.Muted ? Ic.MicOff : Ic.Mic))
                {
                    p.Muted = !p.Muted;
                }
                TipFor(p.Muted ? "Unmute " + m.Name : "Mute " + m.Name);
                Slider("##vol", x0 + 24f, y + 26f, x1 - x0 - 24f, ref p.Volume, 0f, 200f, 5f);
                ImGui.PopID();
                R(1f, y + 40f, w - 11f, y + 41f, CDivider);
                y += 41f;
            }
            EndScroll(y);
        }

        float fy = Footer(w, h);
        float half = MathF.Floor((w - 14f - 6f) * 0.5f);
        if (Button("##back", 7f, fy, half, 20f, "Back", BLight, Ic.Back))
        {
            _screen = 0;
        }
        if (Button("##reset", 7f + half + 6f, fy, w - 14f - half - 6f, 20f, "Reset all", BLight, Ic.Sliders))
        {
            RosterEntry[] roster = _roster;
            for (int i = 0; i < roster.Length; i++)
            {
                if (!roster[i].Self)
                {
                    PeerPrefs p = GetPrefs(roster[i].Key);
                    p.Volume = 100f;
                    p.Muted = false;
                }
            }
        }
        TipFor("Sets everyone back to 100% and unmuted");
    }

    // ---- groups ----

    static void DrawGroup()
    {
        if (_party.Length > 0)
        {
            DrawGroupMembers();
        }
        else
        {
            DrawGroupJoin();
        }
    }

    static float GroupListHeight()
    {
        int rows = Math.Clamp(_groupList.Length, 1, 4);
        float extra = _groupTarget.Length > 0 ? 24f + (_groupErr.Length > 0 ? 12f : 0f) : 0f;
        return rows * 28f + extra;
    }

    static float GroupPanelHeight()
    {
        if (_party.Length > 0)
        {
            return MathF.Min(330f, 64f + MathF.Max(40f, _roster.Length * 22f) + 4f + 35f);
        }
        return 47f + GroupListHeight() + 6f + 19f + 22f + 22f + 24f + 6f + 35f;
    }

    static void DrawGroupJoin()
    {
        const float w = 220f;
        float h = _panelH;
        if (TitleBar(w, "Groups"))
        {
            _groupTarget = "";
            ToggleMenu();
            return;
        }
        long now = Environment.TickCount64;
        if (now - _lastGroupReq > 2000)
        {
            _lastGroupReq = now;
            SendGetGroups();
        }

        float y = Section(7f, 28f, w - 14f, "Join a group", false);
        float listH = GroupListHeight();
        GroupInfo[] groups = _groupList;
        float x0 = 7f;
        float x1 = w - 14f;
        BeginScroll(2, 1f, y, w - 12f, listH);
        float ry = y;
        if (groups.Length == 0)
        {
            Txt(MathF.Floor(w * 0.5f) - 4f, ry + 14f, "No groups yet", CDim, 1);
            ry += 28f;
        }
        for (int i = 0; i < groups.Length; i++)
        {
            GroupInfo g = groups[i];
            bool target = _groupTarget.Length > 0 && _groupTarget == g.Name;
            float rh = target ? 50f + (_groupErr.Length > 0 ? 12f : 0f) : 26f;
            R(x0, ry + 1f, x1, ry + 1f + rh, target ? CGreenLite : CWellEdge);
            R(x0 + 1f, ry + 2f, x1 - 1f, ry + rh, CWell);
            Icon(g.HasPwd ? Ic.Lock : Ic.Group, x0 + 4f, ry + 6f, Col(0xE6, 0xE6, 0xE8));
            string count = g.Members.ToString();
            float jx = x1 - 4f - 34f;
            Txt(jx - 6f, ry + 14f, count, CDim, 2);
            Txt(x0 + 24f, ry + 14f, Ellipsize(g.Name, jx - 12f - TextW(count) - x0 - 24f), CText);
            ImGui.PushID(i);
            if (!target && Button("##join", jx, ry + 5f, 34f, 18f, "Join", BGreen))
            {
                if (!_connected)
                {
                    _groupErr = "Not connected to the voice server";
                }
                else if (g.HasPwd)
                {
                    _groupTarget = g.Name;
                    _groupPwd = "";
                    _groupErr = "";
                }
                else
                {
                    JoinGroup(g.Name, "");
                }
            }
            if (target)
            {
                Field("##pwd", x0 + 4f, ry + 26f, x1 - x0 - 8f - 38f - 38f, 18f, ref _groupPwd, "Password", true);
                if (Button("##go", x1 - 4f - 74f, ry + 26f, 36f, 18f, "Join", BGreen))
                {
                    JoinGroup(g.Name, _groupPwd);
                }
                if (Button("##cancel", x1 - 4f - 36f, ry + 26f, 36f, 18f, "", BLight, Ic.Close))
                {
                    _groupTarget = "";
                    _groupErr = "";
                }
                if (_groupErr.Length > 0)
                {
                    Txt(x0 + 4f, ry + 52f, Ellipsize(_groupErr, x1 - x0 - 8f), CRed);
                }
            }
            ImGui.PopID();
            ry += rh + 2f;
        }
        EndScroll(ry);
        y += listH + 6f;

        y = Section(7f, y, w - 14f, "Create a group");
        Field("##cgname", 7f, y, w - 14f, 18f, ref _groupName, "Group name", false);
        y += 22f;
        Field("##cgpwd", 7f, y, w - 14f, 18f, ref _groupPwd, "Password (optional)", true);
        y += 22f;
        string gname = _groupName.Trim();
        if (Button("##create", 7f, y, w - 14f, 20f, "Create group", BGreen, Ic.GroupAdd, gname.Length > 0))
        {
            if (_connected)
            {
                JoinGroup(gname, _groupPwd);
            }
            else
            {
                _groupErr = "Not connected to the voice server";
            }
        }
        if (_groupTarget.Length == 0 && _groupErr.Length > 0)
        {
            TipFor(_groupErr);
        }

        float fy = Footer(w, h);
        if (Button("##back", 7f, fy, w - 14f, 20f, "Back", BLight, Ic.Back))
        {
            _screen = 0;
            _groupTarget = "";
            _groupErr = "";
        }
    }

    static void DrawGroupMembers()
    {
        const float w = 220f;
        float h = _panelH;
        if (TitleBar(w, _party))
        {
            ToggleMenu();
            return;
        }
        RosterEntry[] roster = _roster;
        bool pwd = _partyPwd.Length > 0;
        float tx = 7f;
        if (pwd)
        {
            Icon(Ic.Lock, 7f, 26f, CDim);
            tx = 27f;
        }
        string info = roster.Length + (roster.Length == 1 ? " member" : " members") + (pwd ? ", password set" : "");
        Txt(tx, 34f, info, CDim);

        float y = Section(7f, 46f, w - 14f, "Members");
        float bottom = h - 35f;
        BeginScroll(0, 1f, y, w - 12f, bottom - y - 4f);
        float ry = y;
        if (roster.Length == 0)
        {
            Txt(MathF.Floor(w * 0.5f), ry + 14f, "Waiting for members", CDim, 1);
            ry += 28f;
        }
        float x0 = 7f;
        float x1 = w - 14f;
        for (int i = 0; i < roster.Length; i++)
        {
            RosterEntry m = roster[i];
            bool talking = MemberSpeaking(m);
            if (talking)
            {
                R(1f, ry, w - 11f, ry + 22f, CTalkRow);
            }
            R(x0, ry + 2f, x0 + 18f, ry + 20f, talking ? CGreenLite : CBorder);
            Head(m.Name, x0 + 1f, ry + 3f, 2f);
            Ic status = Ic.Count;
            uint tint = CText;
            if (m.Self && _deafened)
            {
                status = Ic.Deafen;
            }
            else if (m.Self && _muted)
            {
                status = Ic.MicOff;
            }
            else if (talking)
            {
                status = Ic.Talk;
                tint = CGreenLite;
            }
            float nameMax = x1 - x0 - 24f - (status != Ic.Count ? 20f : 0f);
            Txt(x0 + 24f, ry + 11f, Ellipsize(m.Self ? m.Name + " (you)" : m.Name, nameMax), talking ? CGreenLite : CText);
            if (status != Ic.Count)
            {
                Icon(status, x1 - 16f, ry + 3f, tint);
            }
            ry += 22f;
        }
        EndScroll(ry);

        float fy = Footer(w, h);
        float half = MathF.Floor((w - 14f - 6f) * 0.5f);
        if (Button("##back", 7f, fy, half, 20f, "Back", BLight, Ic.Back))
        {
            _screen = 0;
        }
        if (Button("##leave", 7f + half + 6f, fy, w - 14f - half - 6f, 20f, "Leave", BRed, Ic.Leave))
        {
            LeaveGroup();
        }
    }

    // ---- HUD (outside the menu) ----

    static void DrawHud()
    {
        var vp = ImGui.GetMainViewport();
        ImDrawListPtr dl = ImGui.GetForegroundDrawList();
        float p = GuiScaleFor(vp.Size.X, vp.Size.Y) + 1;
        float box = 18f * p;
        float x = MathF.Floor(vp.Pos.X + 8f * p);
        float y = MathF.Floor(vp.Pos.Y + vp.Size.Y - 8f * p - box);

        Ic icon = Ic.Mic;
        uint tint = CText;
        bool hasIcon = true;
        if (_deafened)
        {
            icon = Ic.Deafen;
        }
        else if (_muted || !_micConnected)
        {
            icon = Ic.MicOff;
        }
        else if (_whispering)
        {
            icon = Ic.Talk;
            tint = CGold;
        }
        else if (_talking)
        {
            icon = Ic.Talk;
            tint = CGreenLite;
        }
        else
        {
            hasIcon = false;
        }
        if (hasIcon)
        {
            DrawWorldIcon(dl, icon, x + p, y + p, p, tint);
        }

        if (_party.Length > 0 && _connected)
        {
            RosterEntry[] roster = _roster;
            float hx = x + box + 4f * p;
            int shown = Math.Min(roster.Length, 8);
            for (int i = 0; i < shown; i++)
            {
                RosterEntry m = roster[i];
                uint ring = MemberSpeaking(m) ? CGreenLite : (m.Self && _muted ? CRed : CBorder);
                dl.AddRectFilled(new Vector2(hx, y), new Vector2(hx + box, y + box), ring);
                if (TryGetFace(m.Name, out uint[] face))
                {
                    DrawFaceAt(dl, face, hx + p, y + p, 2f * p, CSurface);
                }
                else
                {
                    dl.AddRectFilled(new Vector2(hx + p, y + p), new Vector2(hx + box - p, y + box - p), CSurface);
                }
                if (m.Self && _deafened)
                {
                    dl.AddRectFilled(new Vector2(hx + p, y + p), new Vector2(hx + box - p, y + box - p), 0x80303030u);
                }
                hx += box + 3f * p;
            }
        }
    }

    // ---- sounds, clipboard, key capture ----

    static void PlayClick()
    {
        if (_clickVol <= 0 || _clickSound == null)
        {
            return;
        }
        try
        {
            if (_clickWav == null)
            {
                _clickWav = System.IO.File.ReadAllBytes(_clickSound);
            }
            if (_clickPlay == null || _clickPlayVol != _clickVol)
            {
                byte[]? scaled = ScaleWav16(_clickWav, _clickVol);
                if (scaled == null)
                {
                    PlaySoundW(_clickSound, 0, 0x00020003u);
                    return;
                }
                if (_clickPin.IsAllocated)
                {
                    _clickPin.Free();
                }
                _clickPlay = scaled;
                _clickPlayVol = _clickVol;
                _clickPin = GCHandle.Alloc(_clickPlay, GCHandleType.Pinned);
            }
            PlaySoundMem(_clickPin.AddrOfPinnedObject(), 0, 0x0007u);
        }
        catch
        {
        }
    }

    static byte[]? ScaleWav16(byte[] wav, int volPercent)
    {
        if (wav.Length < 44 || wav[0] != (byte)'R' || wav[1] != (byte)'I' || wav[2] != (byte)'F' || wav[3] != (byte)'F'
            || wav[8] != (byte)'W' || wav[9] != (byte)'A' || wav[10] != (byte)'V' || wav[11] != (byte)'E')
        {
            return null;
        }
        int bits = 0;
        int dataOff = -1;
        int dataLen = 0;
        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            int clen = wav[pos + 4] | (wav[pos + 5] << 8) | (wav[pos + 6] << 16) | (wav[pos + 7] << 24);
            int body = pos + 8;
            if (clen < 0)
            {
                break;
            }
            if (wav[pos] == (byte)'f' && wav[pos + 1] == (byte)'m' && wav[pos + 2] == (byte)'t' && wav[pos + 3] == (byte)' ')
            {
                if (body + 16 <= wav.Length)
                {
                    bits = wav[body + 14] | (wav[body + 15] << 8);
                }
            }
            else if (wav[pos] == (byte)'d' && wav[pos + 1] == (byte)'a' && wav[pos + 2] == (byte)'t' && wav[pos + 3] == (byte)'a')
            {
                dataOff = body;
                dataLen = clen;
            }
            pos = body + clen + (clen & 1);
        }
        if (bits != 16 || dataOff < 0)
        {
            return null;
        }
        byte[] outp = (byte[])wav.Clone();
        int end = dataOff + dataLen;
        if (end > outp.Length)
        {
            end = outp.Length;
        }
        float scale = volPercent / 100f;
        for (int i = dataOff; i + 1 < end; i += 2)
        {
            short s = (short)(outp[i] | (outp[i + 1] << 8));
            int v = (int)(s * scale);
            if (v > 32767)
            {
                v = 32767;
            }
            else if (v < -32768)
            {
                v = -32768;
            }
            outp[i] = (byte)v;
            outp[i + 1] = (byte)(v >> 8);
        }
        return outp;
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    static extern bool PlaySoundMem(nint sound, nint hmod, uint flags);

    static void CaptureKey()
    {
        for (int ki = (int)ImGuiKey.NamedKeyBegin; ki < (int)ImGuiKey.NamedKeyEnd; ki++)
        {
            ImGuiKey k = (ImGuiKey)ki;
            if (k == ImGuiKey.MouseLeft)
            {
                continue;
            }
            if (ImGui.IsKeyPressed(k, false))
            {
                if (k != ImGuiKey.Escape)
                {
                    switch (_listening)
                    {
                        case 1: _pttKeyBind = k; _pttKeyName = KeyName(k); break;
                        case 2: _openKeyBind = k; _openKeyName = KeyName(k); break;
                        case 3: _muteKeyBind = k; _muteKeyName = KeyName(k); break;
                        case 4: _ejectKeyBind = k; _ejectKeyName = KeyName(k); break;
                        case 5: _deafenKeyBind = k; _deafenKeyName = KeyName(k); break;
                    }
                }
                _listening = 0;
                return;
            }
        }
    }

    static string KeyName(ImGuiKey k)
    {
        string? n = Marshal.PtrToStringUTF8((nint)ImGui.GetKeyName(k));
        return string.IsNullOrEmpty(n) ? "?" : n;
    }
}

