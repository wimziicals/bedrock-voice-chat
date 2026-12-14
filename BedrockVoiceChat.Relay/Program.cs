using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace BedrockVoiceChat.Relay;

// BedrockVoiceChat voice relay. Each client runs an ephemeral ECDH P-256 handshake
// (HELLO carries its public key, WELCOME carries the relay's plus a GCM-
// authenticated echo of the client's id); from there every packet is an
// AES-256-GCM envelope with a per-direction key. The relay decrypts, routes
// audio only to other clients in the SAME non-empty channel (channel "" = not
// in a group, carries no audio), and re-encrypts to each recipient. Clients
// report a display name; the relay keeps each channel's roster (ids + names)
// and pushes it to the channel's members as it changes. An optional shared key
// (argv[1] or BVC_KEY) mixes into the key schedule, which both
// authenticates the relay and gates who may connect.
//
// Proximity: each client self-reports its position (SetPos) with a world key, so
// only clients in the same world hear each other, scaled by distance.
internal static partial class Program
{
    const byte Hello = 0x01;
    const byte Welcome = 0x02;
    const byte Audio = 0x03;
    const byte Bye = 0x05;
    const byte SetChannel = 0x06;
    const byte Enc = 0x07;
    const byte SetName = 0x08;
    const byte Roster = 0x09;
    const byte GetGroups = 0x0D;
    const byte GroupList = 0x0E;
    const byte JoinRejected = 0x0F;
    const byte SetPos = 0x10;
    const byte PeerPos = 0x11;
    // Retired ids, do not reuse: 0x04 (keep-alive, any sealed packet counts), 0x0A-0x0C (add-on verify).

    const int IdLen = 16;
    const int TimeoutMs = 6000;
    const int DefaultPort = 24454;
    const int MaxRoster = 32;
    const int MaxNameBytes = 48;
    const float MaxRange = 48f;

    static string Psk = "";
    static readonly byte[] CryptoSalt = System.Text.Encoding.ASCII.GetBytes("BedrockVoiceChat-v1-kdf0");
    static readonly byte[] RxPlain = new byte[2048];
    static readonly object SendLock = new();
    static UdpClient? _udp;

    sealed class Conn
    {
        public required byte[] Id;
        public required IPEndPoint Ep;
        public long LastSeen;
        public string Channel = "";
        public string Name = "";
        public required byte[] ClientPub;
        public required byte[] KeyC2R;
        public required byte[] KeyR2C;
        public ulong SendCtr;
        public byte[] Welcome = Array.Empty<byte>();
        public bool SelfPos;
        public string Server = "";
    }

    static readonly ConcurrentDictionary<IPEndPoint, Conn> Conns = new();
    const long PosTtlMs = 15000;
    const long PosFreshMs = 4000;
    static readonly ConcurrentDictionary<(string Server, string Name), string> GroupPwd = new();

    struct PlayerPos
    {
        public float X;
        public float Y;
        public float Z;
        public long LastSeen;
        public byte Status;
    }

    static readonly ConcurrentDictionary<(string Server, string Name), PlayerPos> Positions = new();

    static int Main(string[] args)
    {
        int port = DefaultPort;
        string? portEnv = Environment.GetEnvironmentVariable("BVC_VOICE_PORT");
        if (args.Length > 0 && int.TryParse(args[0], out int p))
        {
            port = p;
        }
        else if (!string.IsNullOrEmpty(portEnv) && int.TryParse(portEnv, out int pe))
        {
            port = pe;
        }
        Psk = args.Length > 1 ? args[1] : Environment.GetEnvironmentVariable("BVC_KEY") ?? "";

        UdpClient udp;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to bind udp/{port}: {ex.Message}");
            return 1;
        }
        _udp = udp;

        Log($"BedrockVoiceChat relay listening on udp/{port}{(Psk.Length > 0 ? " (key set)" : "")}");

        Thread reaper = new(ReaperLoop) { IsBackground = true, Name = "reaper" };
        reaper.Start();

        IPEndPoint from = new(IPAddress.Any, 0);
        while (true)
        {
            byte[] data;
            try
            {
                data = udp.Receive(ref from);
            }
            catch (SocketException)
            {
                continue;
            }
            if (data.Length >= 1)
            {
                Dispatch(udp, data, from);
            }
        }
    }

    static void Dispatch(UdpClient udp, byte[] data, IPEndPoint from)
    {
        long now = Environment.TickCount64;
        switch (data[0])
        {
            case Hello:
                if (data.Length >= 1 + IdLen + 64)
                {
                    HandleHello(udp, data, from, now);
                }
                break;

            case Enc:
                if (Conns.TryGetValue(from, out Conn? sender))
                {
                    int pl = Open(sender.KeyC2R, data, data.Length, RxPlain);
                    if (pl >= 1)
                    {
                        sender.LastSeen = now;
                        DispatchInner(udp, sender, RxPlain, pl);
                    }
                }
                break;
        }
    }

    static void HandleHello(UdpClient udp, byte[] data, IPEndPoint from, long now)
    {
        byte[] connId = data[1..(1 + IdLen)];
        byte[] clientPub = data[(1 + IdLen)..(1 + IdLen + 64)];
        IPEndPoint ep = new(from.Address, from.Port);

        if (Conns.TryGetValue(ep, out Conn? existing) && existing.ClientPub.AsSpan().SequenceEqual(clientPub))
        {
            existing.LastSeen = now;
            Send(udp, existing.Welcome, ep);
            return;
        }

        (byte[] relayPub, ECDiffieHellman dh) = NewKeyPair();
        (byte[] c2r, byte[] r2c)? keys;
        using (dh)
        {
            keys = Derive(dh, clientPub, relayPub);
        }
        if (keys == null)
        {
            return;
        }

        Conn conn = new()
        {
            Id = connId,
            Ep = ep,
            LastSeen = now,
            ClientPub = clientPub,
            KeyC2R = keys.Value.c2r,
            KeyR2C = keys.Value.r2c
        };

        byte[] welcome = new byte[1 + 64 + 12 + 16 + 16];
        welcome[0] = Welcome;
        Array.Copy(relayPub, 0, welcome, 1, 64);
        Span<byte> nonce = welcome.AsSpan(65, 12);
        nonce.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce.Slice(4), conn.SendCtr);
        conn.SendCtr++;
        using (AesGcm g = new(conn.KeyR2C, 16))
        {
            g.Encrypt(welcome.AsSpan(65, 12), conn.Id, welcome.AsSpan(77, 16), welcome.AsSpan(93, 16));
        }
        conn.Welcome = welcome;
        Conns[ep] = conn;
        Send(udp, welcome, ep);
        Log($"+ {Short(conn.Id)} {ep} ({Conns.Count} online)");
    }

    static void DispatchInner(UdpClient udp, Conn sender, byte[] p, int n)
    {
        switch (p[0])
        {
            case Audio:
                if (n >= 3 && sender.SelfPos && sender.Server.Length > 0)
                {
                    int opusLen = n - 3;
                    PlayerPos sp = default;
                    bool senderPos = sender.Name.Length > 0 && Positions.TryGetValue((sender.Server, sender.Name), out sp) && Environment.TickCount64 - sp.LastSeen <= PosFreshMs;
                    bool inChannel = sender.Channel.Length > 0;
                    if (inChannel || senderPos)
                    {
                        foreach (Conn c in Conns.Values)
                        {
                            if (ReferenceEquals(c, sender) || !c.SelfPos || c.Server != sender.Server)
                            {
                                continue;
                            }
                            int vol = 0;
                            if (inChannel && c.Channel == sender.Channel)
                            {
                                vol = 255;
                            }
                            else if (senderPos && c.Name.Length > 0 && Positions.TryGetValue((c.Server, c.Name), out PlayerPos cp) && Environment.TickCount64 - cp.LastSeen <= PosFreshMs)
                            {
                                float dx = sp.X - cp.X;
                                float dy = sp.Y - cp.Y;
                                float dz = sp.Z - cp.Z;
                                float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                                if (d <= MaxRange)
                                {
                                    int pv = (int)((1f - d / MaxRange) * 255f);
                                    if (pv > vol)
                                    {
                                        vol = pv;
                                    }
                                }
                            }
                            if (vol > 0)
                            {
                                byte[] fwd = new byte[1 + IdLen + 2 + 1 + opusLen];
                                fwd[0] = Audio;
                                Array.Copy(sender.Id, 0, fwd, 1, IdLen);
                                fwd[1 + IdLen] = p[1];
                                fwd[2 + IdLen] = p[2];
                                fwd[3 + IdLen] = (byte)Math.Clamp(vol, 0, 255);
                                Array.Copy(p, 3, fwd, 4 + IdLen, opusLen);
                                Send(udp, SealTo(c, fwd), c.Ep);
                            }
                        }
                    }
                }
                break;

            case SetChannel:
            {
                string old = sender.Channel;
                string gname = "";
                string gpwd = "";
                if (n > 2)
                {
                    int nameLen = p[1];
                    if (2 + nameLen <= n)
                    {
                        gname = System.Text.Encoding.UTF8.GetString(p, 2, nameLen);
                        if (2 + nameLen < n)
                        {
                            gpwd = System.Text.Encoding.UTF8.GetString(p, 2 + nameLen, n - 2 - nameLen);
                        }
                    }
                }
                if (gname.Length == 0)
                {
                    sender.Channel = "";
                    if (old.Length > 0)
                    {
                        BroadcastRoster(udp, sender.Server, old);
                        CleanupGroup(sender.Server, old);
                    }
                    break;
                }
                if (gname.Length > MaxNameBytes)
                {
                    gname = gname.Substring(0, MaxNameBytes);
                }
                string ghash = gpwd.Length > 0 ? PwdHash(gpwd) : "";
                if (GroupPwd.TryGetValue((sender.Server, gname), out string? stored))
                {
                    if (stored.Length > 0 && stored != ghash)
                    {
                        Send(udp, SealTo(sender, new byte[] { JoinRejected }), sender.Ep);
                        Log($"  {Short(sender.Id)} join '{gname}' rejected (bad password)");
                        break;
                    }
                }
                else
                {
                    GroupPwd[(sender.Server, gname)] = ghash;
                }
                sender.Channel = gname;
                Log($"  {Short(sender.Id)} channel='{gname}'");
                if (old.Length > 0 && old != gname)
                {
                    BroadcastRoster(udp, sender.Server, old);
                    CleanupGroup(sender.Server, old);
                }
                BroadcastRoster(udp, sender.Server, gname);
                break;
            }

            case SetName:
                sender.Name = n > 1 ? System.Text.Encoding.UTF8.GetString(p, 1, n - 1) : "";
                if (sender.Channel.Length > 0)
                {
                    BroadcastRoster(udp, sender.Server, sender.Channel);
                }
                break;

            case GetGroups:
                SendGroupList(udp, sender);
                break;

            case SetPos:
            {
                if (n >= 2)
                {
                    int wkLen = p[1];
                    int off = 2 + wkLen;
                    if (n >= off + 12)
                    {
                        string wk = wkLen > 0 ? System.Text.Encoding.UTF8.GetString(p, 2, wkLen) : "";
                        float x = BinaryPrimitives.ReadSingleLittleEndian(p.AsSpan(off, 4));
                        float y = BinaryPrimitives.ReadSingleLittleEndian(p.AsSpan(off + 4, 4));
                        float z = BinaryPrimitives.ReadSingleLittleEndian(p.AsSpan(off + 8, 4));
                        byte status = n >= off + 13 ? p[off + 12] : (byte)0;
                        sender.SelfPos = true;
                        string newServer = wk.Length > 0 ? wk : "@self";
                        if (sender.Server != newServer)
                        {
                            if (sender.Server.Length > 0)
                            {
                                if (sender.Name.Length > 0)
                                {
                                    Positions.TryRemove((sender.Server, sender.Name), out _);
                                }
                                if (sender.Channel.Length > 0)
                                {
                                    string oldSv = sender.Server;
                                    string oldCh = sender.Channel;
                                    sender.Channel = "";
                                    BroadcastRoster(udp, oldSv, oldCh);
                                    CleanupGroup(oldSv, oldCh);
                                }
                            }
                            sender.Server = newServer;
                        }
                        if (sender.Name.Length > 0)
                        {
                            bool firstPos = !Positions.ContainsKey((sender.Server, sender.Name));
                            PlayerPos np = new PlayerPos { X = x, Y = y, Z = z, LastSeen = Environment.TickCount64, Status = status };
                            Positions[(sender.Server, sender.Name)] = np;
                            if (firstPos)
                            {
                                Log($"  {Short(sender.Id)} self-pos '{sender.Name}' @ {sender.Server} ({x:0.0},{y:0.0},{z:0.0})");
                            }
                            BroadcastPeerPos(udp, sender, np);
                        }
                        if (sender.Channel.Length == 0)
                        {
                            SendNearbyRoster(udp, sender);
                        }
                    }
                }
                break;
            }

            case Bye:
            {
                string ch = sender.Channel;
                string sv = sender.Server;
                if (Conns.TryRemove(sender.Ep, out _))
                {
                    Log($"- {Short(sender.Id)} {sender.Ep} (bye) ({Conns.Count} online)");
                    if (ch.Length > 0)
                    {
                        BroadcastRoster(udp, sv, ch);
                        CleanupGroup(sv, ch);
                    }
                }
                break;
            }
        }
    }

    static void BroadcastRoster(UdpClient udp, string server, string channel)
    {
        if (server.Length == 0 || channel.Length == 0)
        {
            return;
        }
        List<Conn> members = new();
        foreach (Conn c in Conns.Values)
        {
            if (c.Server == server && c.Channel == channel)
            {
                members.Add(c);
                if (members.Count >= MaxRoster)
                {
                    break;
                }
            }
        }
        if (members.Count == 0)
        {
            return;
        }
        byte[] plain = BuildRoster(members);
        foreach (Conn c in members)
        {
            Send(udp, SealTo(c, plain), c.Ep);
        }
    }

    static byte[] BuildRoster(List<Conn> members)
    {
        byte[][] names = new byte[members.Count][];
        int size = 2;
        for (int i = 0; i < members.Count; i++)
        {
            byte[] nb = System.Text.Encoding.UTF8.GetBytes(members[i].Name);
            if (nb.Length > MaxNameBytes)
            {
                Array.Resize(ref nb, MaxNameBytes);
            }
            names[i] = nb;
            size += IdLen + 1 + nb.Length;
        }
        byte[] plain = new byte[size];
        plain[0] = Roster;
        plain[1] = (byte)members.Count;
        int off = 2;
        for (int i = 0; i < members.Count; i++)
        {
            Array.Copy(members[i].Id, 0, plain, off, IdLen);
            off += IdLen;
            plain[off++] = (byte)names[i].Length;
            Array.Copy(names[i], 0, plain, off, names[i].Length);
            off += names[i].Length;
        }
        return plain;
    }

    static void BroadcastPeerPos(UdpClient udp, Conn sender, PlayerPos sp)
    {
        if (sender.Server.Length == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        foreach (Conn c in Conns.Values)
        {
            if (ReferenceEquals(c, sender) || !c.SelfPos || c.Server != sender.Server || c.Name.Length == 0)
            {
                continue;
            }
            if (!Positions.TryGetValue((c.Server, c.Name), out PlayerPos cp) || now - cp.LastSeen > PosFreshMs)
            {
                continue;
            }
            float dx = sp.X - cp.X;
            float dy = sp.Y - cp.Y;
            float dz = sp.Z - cp.Z;
            if (dx * dx + dy * dy + dz * dz > MaxRange * MaxRange)
            {
                continue;
            }
            byte[] pkt = new byte[1 + IdLen + 1 + 12];
            pkt[0] = PeerPos;
            Array.Copy(sender.Id, 0, pkt, 1, IdLen);
            pkt[1 + IdLen] = sp.Status;
            BinaryPrimitives.WriteSingleLittleEndian(pkt.AsSpan(2 + IdLen, 4), sp.X);
            BinaryPrimitives.WriteSingleLittleEndian(pkt.AsSpan(6 + IdLen, 4), sp.Y);
            BinaryPrimitives.WriteSingleLittleEndian(pkt.AsSpan(10 + IdLen, 4), sp.Z);
            Send(udp, SealTo(c, pkt), c.Ep);
        }
    }

    static void SendNearbyRoster(UdpClient udp, Conn sender)
    {
        if (sender.Server.Length == 0 || sender.Name.Length == 0)
        {
            return;
        }
        if (!Positions.TryGetValue((sender.Server, sender.Name), out PlayerPos sp))
        {
            return;
        }
        List<Conn> near = new();
        near.Add(sender);
        foreach (Conn c in Conns.Values)
        {
            if (ReferenceEquals(c, sender) || c.Channel.Length > 0)
            {
                continue;
            }
            if (c.Server != sender.Server || c.Name.Length == 0)
            {
                continue;
            }
            if (!Positions.TryGetValue((c.Server, c.Name), out PlayerPos cp))
            {
                continue;
            }
            float dx = sp.X - cp.X;
            float dy = sp.Y - cp.Y;
            float dz = sp.Z - cp.Z;
            if (dx * dx + dy * dy + dz * dz <= MaxRange * MaxRange)
            {
                near.Add(c);
                if (near.Count >= MaxRoster)
                {
                    break;
                }
            }
        }
        byte[] plain = BuildRoster(near);
        Send(udp, SealTo(sender, plain), sender.Ep);
    }

    static string PwdHash(string pwd)
    {
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pwd)));
    }

    static void CleanupGroup(string server, string name)
    {
        if (name.Length == 0)
        {
            return;
        }
        foreach (Conn c in Conns.Values)
        {
            if (c.Server == server && c.Channel == name)
            {
                return;
            }
        }
        GroupPwd.TryRemove((server, name), out _);
    }

    static void SendGroupList(UdpClient udp, Conn conn)
    {
        Dictionary<string, int> counts = new();
        foreach (Conn c in Conns.Values)
        {
            if (c.Server == conn.Server && c.Channel.Length > 0)
            {
                counts.TryGetValue(c.Channel, out int ct);
                counts[c.Channel] = ct + 1;
            }
        }
        List<byte> plain = new() { GroupList, 0 };
        int groups = 0;
        foreach (KeyValuePair<string, int> kv in counts)
        {
            byte[] nb = System.Text.Encoding.UTF8.GetBytes(kv.Key);
            if (nb.Length > MaxNameBytes)
            {
                continue;
            }
            bool hasPwd = GroupPwd.TryGetValue((conn.Server, kv.Key), out string? ph) && ph.Length > 0;
            plain.Add((byte)nb.Length);
            plain.AddRange(nb);
            plain.Add((byte)Math.Clamp(kv.Value, 0, 255));
            plain.Add(hasPwd ? (byte)1 : (byte)0);
            groups++;
            if (groups >= 64)
            {
                break;
            }
        }
        plain[1] = (byte)groups;
        Send(udp, SealTo(conn, plain.ToArray()), conn.Ep);
    }

    static (byte[] pub, ECDiffieHellman dh) NewKeyPair()
    {
        ECDiffieHellman dh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        ECParameters p = dh.ExportParameters(false);
        byte[] pub = new byte[64];
        Array.Copy(p.Q.X!, 0, pub, 0, 32);
        Array.Copy(p.Q.Y!, 0, pub, 32, 32);
        return (pub, dh);
    }

    static (byte[] c2r, byte[] r2c)? Derive(ECDiffieHellman dh, byte[] clientPub, byte[] relayPub)
    {
        try
        {
            using ECDiffieHellman peer = ECDiffieHellman.Create();
            peer.ImportParameters(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = clientPub[0..32], Y = clientPub[32..64] }
            });
            byte[] shared = dh.DeriveRawSecretAgreement(peer.PublicKey);
            byte[] salt = Psk.Length > 0 ? SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Psk)) : CryptoSalt;
            byte[] info = new byte[128];
            Array.Copy(clientPub, 0, info, 0, 64);
            Array.Copy(relayPub, 0, info, 64, 64);
            byte[] okm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 64, salt, info);
            return (okm[0..32], okm[32..64]);
        }
        catch
        {
            return null;
        }
    }

    static byte[] SealTo(Conn c, ReadOnlySpan<byte> plain)
    {
        ulong ctr = Interlocked.Increment(ref c.SendCtr) - 1;
        byte[] outp = new byte[29 + plain.Length];
        outp[0] = Enc;
        Span<byte> nonce = outp.AsSpan(1, 12);
        nonce.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce.Slice(4), ctr);
        using AesGcm g = new(c.KeyR2C, 16);
        g.Encrypt(nonce, plain, outp.AsSpan(13, plain.Length), outp.AsSpan(13 + plain.Length, 16));
        return outp;
    }

    static int Open(byte[] key, byte[] pkt, int n, byte[] outPlain)
    {
        if (n < 29)
        {
            return -1;
        }
        int ctLen = n - 29;
        if (ctLen > outPlain.Length)
        {
            return -1;
        }
        try
        {
            using AesGcm g = new(key, 16);
            g.Decrypt(pkt.AsSpan(1, 12), pkt.AsSpan(13, ctLen), pkt.AsSpan(13 + ctLen, 16), outPlain.AsSpan(0, ctLen));
        }
        catch
        {
            return -1;
        }
        return ctLen;
    }

    static void Send(UdpClient udp, byte[] data, IPEndPoint ep)
    {
        try
        {
            lock (SendLock)
            {
                udp.Send(data, data.Length, ep);
            }
        }
        catch (SocketException)
        {
        }
    }

    static void ReaperLoop()
    {
        while (true)
        {
            Thread.Sleep(1000);
            long now = Environment.TickCount64;
            foreach (KeyValuePair<IPEndPoint, Conn> kv in Conns)
            {
                if (now - kv.Value.LastSeen > TimeoutMs && Conns.TryRemove(kv.Key, out Conn? c))
                {
                    Log($"- {Short(c.Id)} {kv.Key} (timeout) ({Conns.Count} online)");
                    if (c.Channel.Length > 0 && _udp != null)
                    {
                        BroadcastRoster(_udp, c.Server, c.Channel);
                        CleanupGroup(c.Server, c.Channel);
                    }
                }
            }
            foreach (KeyValuePair<(string, string), PlayerPos> kv in Positions)
            {
                if (now - kv.Value.LastSeen > PosTtlMs)
                {
                    Positions.TryRemove(kv.Key, out _);
                }
            }
        }
    }

    static string Short(byte[] id)
    {
        return Convert.ToHexString(id, 0, Math.Min(4, id.Length));
    }

    static void Log(string msg)
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}");
    }
}
