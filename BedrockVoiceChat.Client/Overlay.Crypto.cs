using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Prng;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;
using ECPoint = Org.BouncyCastle.Math.EC.ECPoint;

namespace BedrockVoiceChat.Client;

internal static partial class Overlay
{
    const byte PktEnc = 0x07;

    static readonly ECDomainParameters BcDomain = BuildDomain();
    static readonly SecureRandom BcRandom = MakeRandom();

    static volatile ECPrivateKeyParameters? _priv;
    static volatile byte[] _dhPub = new byte[64];
    static volatile byte[]? _txKey;
    static volatile byte[]? _rxKey;
    static readonly object _txLock = new();
    static ulong _txCtr;
    static string _relayKey = "";
    static volatile bool _keyOk;

    static readonly byte[] CryptoSalt = Encoding.ASCII.GetBytes("BedrockVoiceChat-v1-kdf0");

    static ECDomainParameters BuildDomain()
    {
        X9ECParameters c = ECNamedCurveTable.GetByName("secp256r1");
        return new ECDomainParameters(c.Curve, c.G, c.N, c.H, c.GetSeed());
    }

    static SecureRandom MakeRandom()
    {
        DigestRandomGenerator drg = new(new Sha256Digest());
        drg.AddSeedMaterial(RandomNumberGenerator.GetBytes(64));
        return new SecureRandom(drg);
    }

    static void NewKeyPair()
    {
        try
        {
            ECKeyPairGenerator gen = new();
            gen.Init(new ECKeyGenerationParameters(BcDomain, BcRandom));
            AsymmetricCipherKeyPair kp = gen.GenerateKeyPair();
            ECPublicKeyParameters pub = (ECPublicKeyParameters)kp.Public;
            ECPoint q = pub.Q.Normalize();
            byte[] x = q.AffineXCoord.GetEncoded();
            byte[] y = q.AffineYCoord.GetEncoded();
            byte[] p = new byte[64];
            Array.Copy(x, 0, p, 32 - x.Length, x.Length);
            Array.Copy(y, 0, p, 64 - y.Length, y.Length);
            _priv = (ECPrivateKeyParameters)kp.Private;
            _dhPub = p;
            _keyOk = true;
        }
        catch (Exception ex)
        {
            _keyOk = false;
            Log.Write("net: keypair failed: " + ex);
        }
    }

    static void ResetCrypto()
    {
        lock (_txLock)
        {
            _txKey = null;
            _txCtr = 0;
        }
        _rxKey = null;
    }

    static bool DeriveSession(byte[] relayPub)
    {
        ECPrivateKeyParameters? priv = _priv;
        if (priv == null)
        {
            return false;
        }
        try
        {
            BigInteger rx = new(1, relayPub[..32]);
            BigInteger ry = new(1, relayPub[32..64]);
            ECPoint peerPoint = BcDomain.Curve.CreatePoint(rx, ry);
            ECPublicKeyParameters peer = new(peerPoint, BcDomain);

            ECDHBasicAgreement agree = new();
            agree.Init(priv);
            BigInteger z = agree.CalculateAgreement(peer);
            byte[] shared = BigIntegers.AsUnsignedByteArray(32, z);

            byte[] salt = _relayKey.Length > 0 ? SHA256.HashData(Encoding.UTF8.GetBytes(_relayKey)) : CryptoSalt;
            byte[] info = new byte[128];
            Array.Copy(_dhPub, 0, info, 0, 64);
            Array.Copy(relayPub, 0, info, 64, 64);

            HkdfBytesGenerator hkdf = new(new Sha256Digest());
            hkdf.Init(new HkdfParameters(shared, salt, info));
            byte[] okm = new byte[64];
            hkdf.GenerateBytes(okm, 0, 64);

            byte[] tx = okm[..32];
            byte[] rxk = okm[32..64];
            lock (_txLock)
            {
                _txKey = tx;
                _txCtr = 0;
            }
            _rxKey = rxk;
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("net: derive failed: " + ex);
            return false;
        }
    }

    static int GcmSeal(byte[] key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plain, byte[] outBuf, int outOff)
    {
        GcmBlockCipher gcm = new(new AesEngine());
        gcm.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce.ToArray()));
        byte[] pt = plain.ToArray();
        byte[] ct = new byte[gcm.GetOutputSize(pt.Length)];
        int len = gcm.ProcessBytes(pt, 0, pt.Length, ct, 0);
        len += gcm.DoFinal(ct, len);
        Array.Copy(ct, 0, outBuf, outOff, len);
        return len;
    }

    static byte[]? GcmOpen(byte[] key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ctTag)
    {
        try
        {
            GcmBlockCipher gcm = new(new AesEngine());
            gcm.Init(false, new AeadParameters(new KeyParameter(key), 128, nonce.ToArray()));
            byte[] input = ctTag.ToArray();
            byte[] outp = new byte[gcm.GetOutputSize(input.Length)];
            int len = gcm.ProcessBytes(input, 0, input.Length, outp, 0);
            len += gcm.DoFinal(outp, len);
            if (len == outp.Length)
            {
                return outp;
            }
            byte[] trimmed = new byte[len];
            Array.Copy(outp, trimmed, len);
            return trimmed;
        }
        catch
        {
            return null;
        }
    }

    static int SealTx(ReadOnlySpan<byte> plain, byte[] outBuf)
    {
        lock (_txLock)
        {
            byte[]? key = _txKey;
            if (key == null || plain.Length + 29 > outBuf.Length)
            {
                return -1;
            }
            ulong ctr = _txCtr++;
            outBuf[0] = PktEnc;
            Span<byte> nonce = outBuf.AsSpan(1, 12);
            nonce.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(nonce.Slice(4), ctr);
            int len = GcmSeal(key, nonce, plain, outBuf, 13);
            return 13 + len;
        }
    }

    static int OpenRx(byte[] pkt, int n, byte[] outPlain)
    {
        byte[]? key = _rxKey;
        if (key == null || n < 29)
        {
            return -1;
        }
        int ctLen = n - 29;
        if (ctLen > outPlain.Length)
        {
            return -1;
        }
        byte[]? plain = GcmOpen(key, pkt.AsSpan(1, 12), pkt.AsSpan(13, ctLen + 16));
        if (plain == null)
        {
            return -1;
        }
        Array.Copy(plain, 0, outPlain, 0, plain.Length);
        return plain.Length;
    }
}
