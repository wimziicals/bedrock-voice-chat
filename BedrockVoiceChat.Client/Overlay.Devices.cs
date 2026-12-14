using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    sealed class AudioDevice
    {
        public string Id = "";
        public string Name = "";
    }

    static volatile string[] _micNames = { "Default" };
    static volatile string[] _spkNames = { "Default" };
    static AudioDevice[] _micDevices = Array.Empty<AudioDevice>();
    static AudioDevice[] _spkDevices = Array.Empty<AudioDevice>();
    static int _micSel;
    static int _spkSel;
    static string _micDeviceId = "";
    static string _spkDeviceId = "";
    static volatile int _micDevGen;
    static volatile int _spkDevGen;
    static bool _devicesLoaded;

    static readonly Guid PkeyFriendlyFmtid = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    static string DevPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BedrockVoiceChat", "devices.cfg");
    }

    static void LoadDevices()
    {
        if (_devicesLoaded)
        {
            return;
        }
        _devicesLoaded = true;
        try
        {
            string p = DevPath();
            if (File.Exists(p))
            {
                string[] lines = File.ReadAllLines(p);
                _micDeviceId = lines.Length > 0 ? lines[0].Trim() : "";
                _spkDeviceId = lines.Length > 1 ? lines[1].Trim() : "";
            }
        }
        catch
        {
        }
    }

    static void SaveDevices()
    {
        try
        {
            string p = DevPath();
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, _micDeviceId + "\n" + _spkDeviceId);
        }
        catch
        {
        }
    }

    static AudioDevice[] EnumDevices(nint enumr, int dataFlow)
    {
        try
        {
            nint coll;
            if (((delegate* unmanaged[Stdcall]<nint, int, uint, nint, int>)Vtbl(enumr, 3))(enumr, dataFlow, 1, (nint)(&coll)) != 0 || coll == 0)
            {
                return Array.Empty<AudioDevice>();
            }
            uint count = 0;
            ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(coll, 3))(coll, (nint)(&count));
            List<AudioDevice> list = new();
            for (uint i = 0; i < count; i++)
            {
                nint dev;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Vtbl(coll, 4))(coll, i, (nint)(&dev)) != 0 || dev == 0)
                {
                    continue;
                }
                string id = DeviceId(dev);
                string name = DeviceName(dev);
                if (id.Length > 0)
                {
                    list.Add(new AudioDevice { Id = id, Name = name.Length > 0 ? name : "Audio device" });
                }
                Release(dev);
            }
            Release(coll);
            return list.ToArray();
        }
        catch
        {
            return Array.Empty<AudioDevice>();
        }
    }

    static string DeviceId(nint dev)
    {
        nint idPtr;
        if (((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(dev, 5))(dev, (nint)(&idPtr)) != 0 || idPtr == 0)
        {
            return "";
        }
        string s = Marshal.PtrToStringUni(idPtr) ?? "";
        CoTaskMemFree(idPtr);
        return s;
    }

    static string DeviceName(nint dev)
    {
        nint store;
        if (((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Vtbl(dev, 4))(dev, 0, (nint)(&store)) != 0 || store == 0)
        {
            return "";
        }
        string name = "";
        byte* key = stackalloc byte[20];
        *(Guid*)key = PkeyFriendlyFmtid;
        *(uint*)(key + 16) = 14;
        byte* pv = stackalloc byte[16];
        for (int i = 0; i < 16; i++)
        {
            pv[i] = 0;
        }
        if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(store, 5))(store, (nint)key, (nint)pv) == 0)
        {
            nint sp = *(nint*)(pv + 8);
            if (sp != 0)
            {
                name = Marshal.PtrToStringUni(sp) ?? "";
            }
            PropVariantClear((nint)pv);
        }
        Release(store);
        return name;
    }

    static void RefreshDevices(nint enumr)
    {
        LoadDevices();
        _micDevices = EnumDevices(enumr, 1);
        _spkDevices = EnumDevices(enumr, 0);
        _micNames = BuildNames(_micDevices);
        _spkNames = BuildNames(_spkDevices);
        _micSel = IndexOfId(_micDevices, _micDeviceId);
        _spkSel = IndexOfId(_spkDevices, _spkDeviceId);
    }

    static string[] BuildNames(AudioDevice[] devs)
    {
        string[] names = new string[devs.Length + 1];
        names[0] = "Default";
        for (int i = 0; i < devs.Length; i++)
        {
            names[i + 1] = devs[i].Name;
        }
        return names;
    }

    static int IndexOfId(AudioDevice[] devs, string id)
    {
        if (id.Length == 0)
        {
            return 0;
        }
        for (int i = 0; i < devs.Length; i++)
        {
            if (devs[i].Id == id)
            {
                return i + 1;
            }
        }
        return 0;
    }

    static void SelectMic(int sel)
    {
        _micDeviceId = (sel > 0 && sel - 1 < _micDevices.Length) ? _micDevices[sel - 1].Id : "";
        _micSel = sel;
        Interlocked.Increment(ref _micDevGen);
        SaveDevices();
    }

    static void SelectSpk(int sel)
    {
        _spkDeviceId = (sel > 0 && sel - 1 < _spkDevices.Length) ? _spkDevices[sel - 1].Id : "";
        _spkSel = sel;
        Interlocked.Increment(ref _spkDevGen);
        SaveDevices();
    }

    static nint OpenDevice(nint enumr, int dataFlow, string deviceId)
    {
        nint dev = 0;
        if (deviceId.Length > 0)
        {
            nint idPtr = Marshal.StringToCoTaskMemUni(deviceId);
            try
            {
                if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(enumr, 5))(enumr, idPtr, (nint)(&dev)) != 0)
                {
                    dev = 0;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(idPtr);
            }
            if (dev != 0)
            {
                return dev;
            }
        }
        if (((delegate* unmanaged[Stdcall]<nint, int, int, nint, int>)Vtbl(enumr, 4))(enumr, dataFlow, 0, (nint)(&dev)) != 0)
        {
            return 0;
        }
        return dev;
    }

    static void TrySetCategory(nint client)
    {
        Guid iid = new("726778CD-F60A-4EDA-82DE-E47610CD78AA");
        nint ac2;
        if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(client, 0))(client, (nint)(&iid), (nint)(&ac2)) != 0 || ac2 == 0)
        {
            return;
        }
        int* props = stackalloc int[4];
        props[0] = 16;
        props[1] = 0;
        props[2] = 0;
        props[3] = 0;
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(ac2, 16))(ac2, (nint)props);
        Release(ac2);
    }

    [DllImport("ole32.dll")]
    static extern void CoTaskMemFree(nint p);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(nint pvar);
}
