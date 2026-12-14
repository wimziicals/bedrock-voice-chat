using Concentus;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const byte PktHello = 0x01;
    const byte PktWelcome = 0x02;
    const byte PktAudio = 0x03;
    const byte PktKeepAlive = 0x04;
    const byte PktBye = 0x05;
    const byte PktChannel = 0x06;
    const byte PktSetName = 0x08;
    const byte PktRoster = 0x09;
    const byte PktGetGroups = 0x0D;
    const byte PktGroupList = 0x0E;
    const byte PktJoinRejected = 0x0F;
    const byte PktPos = 0x10;
    const byte PktPeerPos = 0x11;

    static volatile Socket? _netSock;
    static readonly byte[] _connId = new byte[16];
    static volatile bool _connected;
    static volatile int _sendCount;
    static volatile string _relayEp = "";
    static volatile string _netErr = "";
    static bool _netStarted;
    static ushort _txSeq;
    static readonly byte[] _txInner = new byte[1403];
    static readonly byte[] _txPacket = new byte[1432];
    static readonly byte[] _rxPlain = new byte[2048];
    static ulong _selfKey;

    sealed class RosterEntry
    {
        public ulong Key;
        public string Name = "";
        public bool Self;
    }

    struct GroupInfo
    {
        public string Name;
        public int Members;
        public bool HasPwd;
    }

    static volatile RosterEntry[] _roster = Array.Empty<RosterEntry>();

    sealed class PeerLoc
    {
        public float X;
        public float Y;
        public float Z;
        public byte Status;
        public long LastSeen;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, PeerLoc> _peerLoc = new();

    static void StartNet()
    {
        if (_netStarted)
        {
            return;
        }
        _netStarted = true;
        RandomNumberGenerator.Fill(_connId);
        _selfKey = BitConverter.ToUInt64(_connId, 0) ^ BitConverter.ToUInt64(_connId, 8);
        (string addr, string key) = LoadCfg();
        _relayKey = key;
        EnsureCfg(addr, key);
        ApplyRelay(addr);
        new Thread(NetRecvLoop) { IsBackground = true, Name = "vm-net-rx" }.Start();
        new Thread(NetKeepAliveLoop) { IsBackground = true, Name = "vm-net-ka" }.Start();
        StartGamertag();
    }

    static string CfgPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BedrockVoiceChat", "relay.cfg");
    }

    static (string addr, string key) LoadCfg()
    {
        try
        {
            string cfg = CfgPath();
            if (File.Exists(cfg))
            {
                string[] lines = File.ReadAllLines(cfg);
                string a = lines.Length > 0 ? lines[0].Trim() : "";
                string k = lines.Length > 1 ? lines[1].Trim() : "";
                if (a.Length > 0)
                {
                    return (a, k);
                }
            }
        }
        catch
        {
        }
        return ("82.153.70.230:24454", "");
    }

    static void SaveCfg(string addr, string key)
    {
        try
        {
            string cfg = CfgPath();
            Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
            File.WriteAllText(cfg, addr + "\n" + key);
        }
        catch
        {
        }
    }

    static void EnsureCfg(string addr, string key)
    {
        try
        {
            if (!File.Exists(CfgPath()))
            {
                SaveCfg(addr, key);
            }
        }
        catch
        {
        }
    }

    static string DisplayName()
    {
        string n = _localName;
        if (n.Length > 0)
        {
            return n.Length > 24 ? n.Substring(0, 24) : n;
        }
        string g = _gamertag;
        if (g.Length > 0)
        {
            return g.Length > 24 ? g.Substring(0, 24) : g;
        }
        return "Player" + _connId[0].ToString("X2") + _connId[1].ToString("X2");
    }

    static void ApplyRelay(string addr)
    {
        IPEndPoint? ep = ParseEndpoint(addr);
        if (ep == null)
        {
            _relayEp = "(bad addr)";
            Log.Write("net: bad relay addr '" + addr + "'");
            return;
        }
        try
        {
            Socket s = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(ep);
            NewKeyPair();
            ResetCrypto();
            Socket? old = _netSock;
            _netSock = s;
            _connected = false;
            _peerAudio.Clear();
            _peerLoc.Clear();
            _roster = Array.Empty<RosterEntry>();
            _relayEp = ep.ToString();
            _netErr = "";
            old?.Close();
            Log.Write("net: relay " + ep);
        }
        catch (Exception ex)
        {
            _netErr = "connect: " + ex.Message;
            Log.Write("net: connect failed: " + ex);
        }
    }

    static IPEndPoint? ParseEndpoint(string addr)
    {
        string host = addr;
        int port = 24454;
        int colon = addr.LastIndexOf(':');
        if (colon > 0)
        {
            host = addr[..colon].Trim();
            if (int.TryParse(addr[(colon + 1)..].Trim(), out int p) && p > 0 && p <= 65535)
            {
                port = p;
            }
        }
        try
        {
            if (!IPAddress.TryParse(host, out IPAddress? ip))
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                ip = Array.Find(addrs, a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip == null && addrs.Length > 0)
                {
                    ip = addrs[0];
                }
            }
            return ip == null ? null : new IPEndPoint(ip, port);
        }
        catch (Exception ex)
        {
            Log.Write("net: resolve failed: " + ex);
            return null;
        }
    }

    static void SendHello()
    {
        byte[] p = new byte[1 + 16 + 64];
        p[0] = PktHello;
        Array.Copy(_connId, 0, p, 1, 16);
        Array.Copy(_dhPub, 0, p, 17, 64);
        NetSend(p, p.Length);
    }

    static void SendAudioPacket(byte[] opus, int opusLen)
    {
        if (!_connected)
        {
            return;
        }
        if (_srReady && Environment.TickCount64 - _srLastInWorld > 2500)
        {
            return;
        }
        int max = _txInner.Length - 3;
        if (opusLen > max)
        {
            opusLen = max;
        }
        _txInner[0] = PktAudio;
        _txInner[1] = (byte)(_txSeq >> 8);
        _txInner[2] = (byte)_txSeq;
        _txSeq++;
        Array.Copy(opus, 0, _txInner, 3, opusLen);
        int len = SealTx(_txInner.AsSpan(0, 3 + opusLen), _txPacket);
        if (len > 0)
        {
            NetSend(_txPacket, len);
        }
    }

    static void SendKeepAlive()
    {
        Span<byte> inner = stackalloc byte[1];
        inner[0] = PktKeepAlive;
        byte[] outBuf = new byte[30];
        int len = SealTx(inner, outBuf);
        if (len > 0)
        {
            NetSend(outBuf, len);
        }
    }

    static void SendPosition(float x, float y, float z, string worldKey, byte status)
    {
        if (!_connected)
        {
            return;
        }
        byte[] wk = Encoding.UTF8.GetBytes(worldKey);
        if (wk.Length > 64)
        {
            Array.Resize(ref wk, 64);
        }
        int innerLen = 2 + wk.Length + 13;
        Span<byte> inner = stackalloc byte[96];
        inner[0] = PktPos;
        inner[1] = (byte)wk.Length;
        wk.AsSpan().CopyTo(inner.Slice(2));
        int off = 2 + wk.Length;
        BinaryPrimitives.WriteSingleLittleEndian(inner.Slice(off, 4), x);
        BinaryPrimitives.WriteSingleLittleEndian(inner.Slice(off + 4, 4), y);
        BinaryPrimitives.WriteSingleLittleEndian(inner.Slice(off + 8, 4), z);
        inner[off + 12] = status;
        byte[] outBuf = new byte[29 + innerLen];
        int len = SealTx(inner.Slice(0, innerLen), outBuf);
        if (len > 0)
        {
            NetSend(outBuf, len);
        }
    }

    static void SendBye()
    {
        if (!_connected)
        {
            return;
        }
        Span<byte> inner = stackalloc byte[1];
        inner[0] = PktBye;
        byte[] outBuf = new byte[30];
        int len = SealTx(inner, outBuf);
        if (len > 0)
        {
            NetSend(outBuf, len);
        }
    }

    static void Eject()
    {
        if (_ejected)
        {
            return;
        }
        try { SendBye(); } catch { }
        _ejected = true;
        _connected = false;
        Socket? s = _netSock;
        _netSock = null;
        try { s?.Close(); } catch { }
        Log.Write("ejected to vanilla");
    }

    static void SendName()
    {
        if (!_connected)
        {
            return;
        }
        byte[] name = Encoding.UTF8.GetBytes(DisplayName());
        byte[] inner = new byte[1 + name.Length];
        inner[0] = PktSetName;
        Array.Copy(name, 0, inner, 1, name.Length);
        byte[] outBuf = new byte[29 + inner.Length];
        int len = SealTx(inner, outBuf);
        if (len > 0)
        {
            NetSend(outBuf, len);
        }
    }

    static void JoinGroup(string code, string pwd)
    {
        if (!_connected || code.Length == 0)
        {
            return;
        }
        _groupPending = code;
        _pendingPwd = pwd;
        _groupErr = "";
        SendPartyPacket(code, pwd);
    }

    static void LeaveGroup()
    {
        _party = "";
        _partyPwd = "";
        _groupPending = "";
        _groupSub = 0;
        _groupTarget = "";
        SendPartyPacket("", "");
    }

    static void SendPartyPacket(string code, string pwd)
    {
        if (!_connected)
        {
            return;
        }
        byte[] name = Encoding.UTF8.GetBytes(code);
        if (name.Length > 255)
        {
            return;
        }
        byte[] pw = Encoding.UTF8.GetBytes(pwd);
        byte[] inner = new byte[2 + name.Length + pw.Length];
        inner[0] = PktChannel;
        inner[1] = (byte)name.Length;
        Array.Copy(name, 0, inner, 2, name.Length);
        Array.Copy(pw, 0, inner, 2 + name.Length, pw.Length);
        byte[] outBuf = new byte[29 + inner.Length];
        int len = SealTx(inner, outBuf);
        if (len > 0)
        {
            NetSend(outBuf, len);
        }
    }

    static void SendGetGroups()
    {
        if (!_connected)
        {
            return;
        }
        Span<byte> inner = stackalloc byte[1];
        inner[0] = PktGetGroups;
        byte[] outBuf = new byte[30];
        int len = SealTx(inner, outBuf);
        if (len > 0)
        {
            NetSend(outBuf, len);
        }
    }

    static void NetSend(byte[] data, int len)
    {
        Socket? s = _netSock;
        if (s == null)
        {
            return;
        }
        try
        {
            s.Send(data, 0, len, SocketFlags.None);
            _sendCount++;
        }
        catch (Exception ex)
        {
            _netErr = "send: " + ex.Message;
        }
    }

    static void NetKeepAliveLoop()
    {
        while (true)
        {
            if (_ejected)
            {
                return;
            }
            if (_connected)
            {
                SendKeepAlive();
            }
            else
            {
                SendHello();
            }
            ReapPeers();
            Thread.Sleep(1000);
        }
    }

    static void NetRecvLoop()
    {
        byte[] buf = new byte[2048];
        while (true)
        {
            Socket? s = _netSock;
            if (s == null)
            {
                Thread.Sleep(100);
                continue;
            }
            int n;
            try
            {
                n = s.Receive(buf);
            }
            catch
            {
                Thread.Sleep(50);
                continue;
            }
            if (n < 1)
            {
                continue;
            }
            byte type = buf[0];
            if (type == PktWelcome && n >= 109)
            {
                if (!_connected)
                {
                    HandleWelcome(buf);
                }
            }
            else if (type == PktEnc)
            {
                int pl = OpenRx(buf, n, _rxPlain);
                if (pl >= 1)
                {
                    DispatchInner(_rxPlain, pl);
                }
            }
        }
    }

    static void HandleWelcome(byte[] buf)
    {
        byte[] relayPub = buf[1..65];
        if (!DeriveSession(relayPub))
        {
            return;
        }
        byte[]? rk = _rxKey;
        if (rk == null)
        {
            return;
        }
        byte[]? confirm = GcmOpen(rk, buf.AsSpan(65, 12), buf.AsSpan(77, 32));
        if (confirm == null || confirm.Length < 16)
        {
            Log.Write("net: handshake auth failed (wrong relay key?)");
            ResetCrypto();
            return;
        }
        if (!confirm.AsSpan(0, 16).SequenceEqual(_connId))
        {
            Log.Write("net: handshake id mismatch");
            ResetCrypto();
            return;
        }
        _connected = true;
        Log.Write("net: connected (encrypted)");
        SendName();
        if (_party.Length > 0)
        {
            SendPartyPacket(_party, _partyPwd);
        }
    }

    static void DispatchInner(byte[] p, int n)
    {
        if (p[0] == PktAudio && n >= 20)
        {
            HandleRemoteAudio(p, n);
        }
        else if (p[0] == PktRoster && n >= 2)
        {
            ParseRoster(p, n);
        }
        else if (p[0] == PktGroupList && n >= 2)
        {
            ParseGroupList(p, n);
        }
        else if (p[0] == PktJoinRejected)
        {
            _groupPending = "";
            _groupErr = "Wrong password";
        }
        else if (p[0] == PktPeerPos && n >= 30)
        {
            ParsePeerPos(p);
        }
    }

    static void ParsePeerPos(byte[] p)
    {
        ulong key = BitConverter.ToUInt64(p, 1) ^ BitConverter.ToUInt64(p, 9);
        PeerLoc loc = _peerLoc.GetOrAdd(key, _ => new PeerLoc());
        loc.Status = p[17];
        loc.X = BitConverter.ToSingle(p, 18);
        loc.Y = BitConverter.ToSingle(p, 22);
        loc.Z = BitConverter.ToSingle(p, 26);
        loc.LastSeen = Environment.TickCount64;
    }

    static void ParseGroupList(byte[] p, int n)
    {
        int count = p[1];
        List<GroupInfo> list = new();
        int off = 2;
        for (int i = 0; i < count; i++)
        {
            if (off >= n)
            {
                break;
            }
            int nameLen = p[off++];
            if (off + nameLen + 2 > n)
            {
                break;
            }
            string name = Encoding.UTF8.GetString(p, off, nameLen);
            off += nameLen;
            int members = p[off++];
            bool hasPwd = p[off++] != 0;
            list.Add(new GroupInfo { Name = name, Members = members, HasPwd = hasPwd });
        }
        _groupList = list.ToArray();
    }

    static void ParseRoster(byte[] p, int n)
    {
        if (_groupPending.Length > 0)
        {
            _party = _groupPending;
            _partyPwd = _pendingPwd;
            _groupPending = "";
            _groupSub = 0;
            _groupTarget = "";
            _groupErr = "";
        }
        int count = p[1];
        List<RosterEntry> list = new();
        int off = 2;
        for (int i = 0; i < count && off + 17 <= n; i++)
        {
            ulong key = BitConverter.ToUInt64(p, off) ^ BitConverter.ToUInt64(p, off + 8);
            off += 16;
            int nameLen = p[off++];
            if (off + nameLen > n)
            {
                break;
            }
            string name = Encoding.UTF8.GetString(p, off, nameLen);
            off += nameLen;
            list.Add(new RosterEntry { Key = key, Name = name, Self = key == _selfKey });
        }
        _roster = list.ToArray();
    }

    static bool MemberSpeaking(RosterEntry e)
    {
        if (e.Self)
        {
            return _talking && !_muted;
        }
        if (_peerAudio.TryGetValue(e.Key, out PeerAudio? pa))
        {
            return Environment.TickCount64 - pa.LastSeen < 250;
        }
        return false;
    }

    static string RosterName(ulong key)
    {
        RosterEntry[] roster = _roster;
        for (int i = 0; i < roster.Length; i++)
        {
            if (roster[i].Key == key)
            {
                return roster[i].Name;
            }
        }
        return "";
    }

    static void HandleRemoteAudio(byte[] buf, int n)
    {
        ulong key = BitConverter.ToUInt64(buf, 1) ^ BitConverter.ToUInt64(buf, 9);
        if (_instanceReady)
        {
            string pn = RosterName(key);
            if (pn.Length > 0 && !InstancePresent(pn))
            {
                long nowGate = Environment.TickCount64;
                if (nowGate >= _gateLogNext)
                {
                    _gateLogNext = nowGate + 5000;
                    Log.Write($"gate: dropped audio from '{pn}' (not in instance)");
                }
                return;
            }
        }
        PeerAudio peer = _peerAudio.GetOrAdd(key, _ => new PeerAudio());
        peer.LastSeen = Environment.TickCount64;
        peer.Vol = _audio3d == 0 ? 1f : buf[19] / 255f;
        int got;
        lock (peer.Lock)
        {
            if (peer.Decoder == null)
            {
                try
                {
                    peer.Decoder = OpusCodecFactory.CreateDecoder(SampleRate, 1, null);
                }
                catch
                {
                    return;
                }
            }
            try
            {
                got = peer.Decoder.Decode(buf.AsSpan(20, n - 20), peer.Scratch, FrameSize, false);
            }
            catch
            {
                return;
            }
        }
        SourceWrite(peer, peer.Scratch, got);
    }

    static void ReapPeers()
    {
        long now = Environment.TickCount64;
        foreach (KeyValuePair<ulong, PeerAudio> kv in _peerAudio)
        {
            if (now - kv.Value.LastSeen > 5000)
            {
                _peerAudio.TryRemove(kv.Key, out _);
            }
        }
        foreach (KeyValuePair<ulong, PeerLoc> kv in _peerLoc)
        {
            if (now - kv.Value.LastSeen > 5000)
            {
                _peerLoc.TryRemove(kv.Key, out _);
            }
        }
    }
}
