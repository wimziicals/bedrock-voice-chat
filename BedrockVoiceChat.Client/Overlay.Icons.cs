using Hexa.NET.ImGui;
using System.Collections.Generic;
using System.Numerics;

namespace BedrockVoiceChat.Client;

// Original 16x16 pixel icons, drawn as filled squares so they stay sharp at any whole-number
// scale (no textures, no filtering). Each row is one line of the grid:
//   X = tint colour, d = tint at 45% alpha, r red, g green, y gold, k near-black.
internal static unsafe partial class Overlay
{
    enum Ic
    {
        Mic, MicOff, Talk, Speaker, Deafen, Sliders,
        Group, GroupAdd, Leave, Lock, Gear, Back,
        Close, Eye, EyeOff, Signal, Warning, Power,
        Count
    }

    static readonly Dictionary<Ic, string[]> IconGrids = new()
    {
        [Ic.Mic] = new[] { "", "......XXXX", ".....XXXXXX", ".....XddddX", ".....XXXXXX", ".....XddddX", "...X.XXXXXX.X", "...X.XXXXXX.X", "...X..XXXX..X", "....X......X", ".....XXXXXX", ".......XX", ".......XX", ".....XXXXXX" },
        [Ic.Speaker] = new[] { "", "", "...........X", "......X.....X", ".....XX..X...X", "....XXX...X..X", ".XXXXXX.X.X..X", ".XXXXXX.X.X..X", ".XXXXXX.X.X..X", ".XXXXXX.X.X..X", "....XXX...X..X", ".....XX..X...X", "......X.....X", "...........X" },
        [Ic.Deafen] = new[] { "", "", "", "......X", ".....XX", "....XXX..r....r", ".XXXXXX...r..r", ".XXXXXX....rr", ".XXXXXX....rr", ".XXXXXX...r..r", "....XXX..r....r", ".....XX", "......X" },
        [Ic.Talk] = new[] { "", "", ".......XX", ".......XX", "....XX.XX.XX", "....XX.XX.XX", ".XX.XX.XX.XX.XX", ".XX.XX.XX.XX.XX", ".XX.XX.XX.XX.XX", ".XX.XX.XX.XX.XX", "....XX.XX.XX", "....XX.XX.XX", ".......XX", ".......XX" },
        [Ic.Group] = new[] { "", "", ".........dddd", "...XXXX..dddd", "...XXXX..dddd", "...XXXX..dddd", "...XXXX", ".........ddddd", "..XXXXXX.ddddd", "..XXXXXX.ddddd", "..XXXXXX.ddddd", "..XXXXXX.ddddd", "..XXXXXX" },
        [Ic.GroupAdd] = new[] { "", "", "", "...XXXX", "...XXXX", "...XXXX", "...XXXX", "............g", "..XXXXXX....g", "..XXXXXX..ggggg", "..XXXXXX....g", "..XXXXXX....g", "..XXXXXX" },
        [Ic.Leave] = new[] { "", "..XXXXXXX", "..XdddddX", "..XdddddX", "..XdddddX", "..XdddddX...X", "..XdddddX...XX", "..XddddXXXXXXXX", "..XddddXXXXXXXX", "..XdddddX...XX", "..XdddddX...X", "..XdddddX", "..XdddddX", "..XdddddX", "..XXXXXXX" },
        [Ic.Lock] = new[] { "", "......XXXX", ".....XX..XX", ".....X....X", ".....X....X", ".....X....X", ".....X....X", "...XXXXXXXXXX", "...XXXXXXXXXX", "...XXXXkkXXXX", "...XXXXkkXXXX", "...XXXXXkXXXX", "...XXXXXXXXXX", "...XXXXXXXXXX", "...XXXXXXXXXX" },
        [Ic.Gear] = new[] { "", "......XXXX", "......XXXX", "..XX.XXXXXX.XX", "..XXXXXXXXXXXX", "...XXXXXXXXXX", ".XXXXX....XXXXX", ".XXXXX....XXXXX", ".XXXXX....XXXXX", ".XXXXX....XXXXX", "...XXXXXXXXXX", "..XXXXXXXXXXXX", "..XX.XXXXXX.XX", "......XXXX", "......XXXX" },
        [Ic.Back] = new[] { "", "", "", "........XX", ".......XX", "......XX", ".....XX", "....XX", "....XX", ".....XX", "......XX", ".......XX", "........XX" },
        [Ic.Close] = new[] { "", "", "", "...XX......XX", "...XXX....XXX", "....XXX..XXX", ".....XXXXXX", "......XXXX", "......XXXX", ".....XXXXXX", "....XXX..XXX", "...XXX....XXX", "...XX......XX" },
        [Ic.Eye] = new[] { "", "", "", "", "", ".....XXXXXX", "...XX......XX", "..X....XX....X", ".X....XXXX....X", ".X....XXXX....X", "..X....XX....X", "...XX......XX", ".....XXXXXX" },
        [Ic.Signal] = new[] { "", "", ".............gg", ".............gg", ".............gg", ".........gg..gg", ".........gg..gg", ".........gg..gg", ".....gg..gg..gg", ".....gg..gg..gg", ".....gg..gg..gg", ".gg..gg..gg..gg", ".gg..gg..gg..gg", ".gg..gg..gg..gg" },
        [Ic.Warning] = new[] { "", ".......yy", "......yyyy", "......yyyy", ".....yykkyy", ".....yykkyy", "....yyykkyyy", "....yyykkyyy", "...yyyykkyyyy", "...yyyyyyyyyy", "..yyyyykkyyyyy", "..yyyyykkyyyyy", ".yyyyyyyyyyyyyy", ".yyyyyyyyyyyyyy" },
        [Ic.Sliders] = new[] { "", "", ".........XX", ".XXXXXXXXXXXXXX", ".........XX", "", "", "....XX", ".XXXXXXXXXXXXXX", "....XX", "", "", "...........XX", ".XXXXXXXXXXXXXX", "...........XX" },
        [Ic.Power] = new[] { "", ".......XX", ".......XX", "....X..XX..X", "...XX..XX..XX", "..XX...XX...XX", "..X....XX....X", ".XX....XX....XX", ".XX..........XX", ".XX..........XX", "..X..........X", "..XX........XX", "...XX......XX", "....XXXXXXXX" },
    };

    // Icons drawn as the base icon with a red slash through it.
    static readonly Dictionary<Ic, Ic> IconSlashed = new() { [Ic.MicOff] = Ic.Mic, [Ic.EyeOff] = Ic.Eye };

    // One horizontal run of same-colour pixels.
    readonly struct IconRun
    {
        public readonly byte X;
        public readonly byte Y;
        public readonly byte W;
        public readonly char C;
        public IconRun(int x, int y, int w, char c) { X = (byte)x; Y = (byte)y; W = (byte)w; C = c; }
    }

    static IconRun[][]? _iconRuns;

    static IconRun[] BuildIconRuns(Ic icon)
    {
        Ic baseIcon = IconSlashed.TryGetValue(icon, out Ic b) ? b : icon;
        char[,] g = new char[16, 16];
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                g[y, x] = '.';
            }
        }
        if (IconGrids.TryGetValue(baseIcon, out string[]? rows))
        {
            for (int y = 0; y < rows.Length && y < 16; y++)
            {
                for (int x = 0; x < rows[y].Length && x < 16; x++)
                {
                    g[y, x] = rows[y][x];
                }
            }
        }
        if (baseIcon != icon)
        {
            for (int y = 1; y < 15; y++)
            {
                g[y, y + 1] = '.';
                g[y, y] = 'r';
                g[y, y - 1] = 'r';
            }
        }
        List<IconRun> runs = new();
        for (int y = 0; y < 16; y++)
        {
            int x = 0;
            while (x < 16)
            {
                char c = g[y, x];
                if (c == '.')
                {
                    x++;
                    continue;
                }
                int n = 1;
                while (x + n < 16 && g[y, x + n] == c)
                {
                    n++;
                }
                runs.Add(new IconRun(x, y, n, c));
                x += n;
            }
        }
        return runs.ToArray();
    }

    static uint IconColor(char c, uint tint)
    {
        return c switch
        {
            'X' => tint,
            'd' => (tint & 0x00FFFFFFu) | ((uint)((tint >> 24) * 45 / 100) << 24),
            'r' => Col(0xD9, 0x36, 0x36),
            'g' => Col(0x3C, 0x85, 0x27),
            'y' => Col(0xE8, 0xB9, 0x31),
            'k' => Col(0x1E, 0x1E, 0x1F),
            _ => tint
        };
    }

    // Icon over the game world: no box behind it, just a one-pixel drop shadow (like Minecraft's
    // text shadow) so it reads on bright terrain.
    static void DrawWorldIcon(ImDrawListPtr dl, Ic icon, float x, float y, float p, uint tint)
    {
        DrawIconAt(dl, icon, x + p, y + p, p, tint, 0x99000000u);
        DrawIconAt(dl, icon, x, y, p, tint);
    }

    // Draws an icon with its top-left at screen (x, y); p = screen pixels per icon pixel.
    static void DrawIconAt(ImDrawListPtr dl, Ic icon, float x, float y, float p, uint tint, uint solid = 0u)
    {
        if (_iconRuns == null)
        {
            IconRun[][] all = new IconRun[(int)Ic.Count][];
            for (int i = 0; i < all.Length; i++)
            {
                all[i] = BuildIconRuns((Ic)i);
            }
            _iconRuns = all;
        }
        IconRun[] runs = _iconRuns[(int)icon];
        for (int i = 0; i < runs.Length; i++)
        {
            IconRun r = runs[i];
            float x0 = x + r.X * p;
            float y0 = y + r.Y * p;
            dl.AddRectFilled(new Vector2(x0, y0), new Vector2(x0 + r.W * p, y0 + p), solid != 0u ? solid : IconColor(r.C, tint));
        }
    }
}
