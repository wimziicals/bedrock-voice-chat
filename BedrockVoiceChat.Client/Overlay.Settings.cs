using System;
using System.Globalization;
using System.IO;
using System.Text;
using Hexa.NET.ImGui;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static bool _settingsLoaded;

    static string SettingsPath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BedrockVoiceChat");
        return Path.Combine(dir, "settings.txt");
    }

    static void LoadSettings()
    {
        if (_settingsLoaded)
        {
            return;
        }
        _settingsLoaded = true;
        try
        {
            string p = SettingsPath();
            if (!File.Exists(p))
            {
                return;
            }
            foreach (string line in File.ReadAllLines(p))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "open": if (int.TryParse(v, out int o)) { _openKeyBind = (ImGuiKey)o; _openKeyName = KeyName(_openKeyBind); } break;
                    case "deafen": if (int.TryParse(v, out int dk)) { _deafenKeyBind = (ImGuiKey)dk; _deafenKeyName = KeyName(_deafenKeyBind); } break;
                    case "mute": if (int.TryParse(v, out int m)) { _muteKeyBind = (ImGuiKey)m; _muteKeyName = KeyName(_muteKeyBind); } break;
                    case "ptt": if (int.TryParse(v, out int pt)) { _pttKeyBind = (ImGuiKey)pt; _pttKeyName = KeyName(_pttKeyBind); } break;
                    case "eject": if (int.TryParse(v, out int e)) { _ejectKeyBind = (ImGuiKey)e; _ejectKeyName = KeyName(_ejectKeyBind); } break;
                    case "master": if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float mv)) { _masterVolume = mv; } break;
                    case "micgain": if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float mg)) { _micGain = mg; } break;
                    case "ns": _noiseSupp = v == "1"; break;
                    case "aec": _aec = v == "1"; break;
                    case "ag": _gainAuto = v == "1"; break;
                    case "vmode": if (int.TryParse(v, out int vm)) { _voiceMode = vm; } break;
                    case "vadauto": _vadAuto = v == "1"; break;
                    case "vadthr": if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float vt)) { _vadThreshold = vt; } break;
                    case "audio3d": if (int.TryParse(v, out int a3)) { _audio3d = a3; } break;
                    case "clickvol": if (int.TryParse(v, out int cv)) { _clickVol = cv; } break;
                    case "faces": _faceDownloads = v == "1"; break;
                    case "guik": if (int.TryParse(v, out int gk)) { _guiScaleSetting = Math.Clamp(gk, 0, 4); } break;
                }
            }
        }
        catch
        {
        }
    }

    static void SaveSettings()
    {
        try
        {
            string p = SettingsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            StringBuilder sb = new();
            sb.Append("open=").Append((int)_openKeyBind).Append('\n');
            sb.Append("mute=").Append((int)_muteKeyBind).Append('\n');
            sb.Append("deafen=").Append((int)_deafenKeyBind).Append('\n');
            sb.Append("ptt=").Append((int)_pttKeyBind).Append('\n');
            sb.Append("eject=").Append((int)_ejectKeyBind).Append('\n');
            sb.Append("master=").Append(_masterVolume.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("micgain=").Append(_micGain.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("ns=").Append(_noiseSupp ? "1" : "0").Append('\n');
            sb.Append("aec=").Append(_aec ? "1" : "0").Append('\n');
            sb.Append("ag=").Append(_gainAuto ? "1" : "0").Append('\n');
            sb.Append("vmode=").Append(_voiceMode).Append('\n');
            sb.Append("vadauto=").Append(_vadAuto ? "1" : "0").Append('\n');
            sb.Append("vadthr=").Append(_vadThreshold.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("audio3d=").Append(_audio3d).Append('\n');
            sb.Append("clickvol=").Append(_clickVol).Append('\n');
            sb.Append("guik=").Append(_guiScaleSetting).Append('\n');
            sb.Append("faces=").Append(_faceDownloads ? "1" : "0").Append('\n');
            File.WriteAllText(p, sb.ToString());
        }
        catch
        {
        }
    }
}
