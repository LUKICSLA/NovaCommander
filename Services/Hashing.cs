using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace NovaCommander.Services;

public enum HashAlgo { CRC32, MD5, SHA1, SHA256, SHA512, XXH64 }

public interface IHasher
{
    void Append(ReadOnlySpan<byte> data);
    byte[] Finish();
}

public static class Hashing
{
    public static readonly HashAlgo[] All = Enum.GetValues<HashAlgo>();

    public static IHasher Create(HashAlgo a) => a switch
    {
        HashAlgo.CRC32 => new Crc32Hasher(),
        HashAlgo.XXH64 => new XxHash64Hasher(),
        HashAlgo.MD5 => new IncHasher(HashAlgorithmName.MD5),
        HashAlgo.SHA1 => new IncHasher(HashAlgorithmName.SHA1),
        HashAlgo.SHA256 => new IncHasher(HashAlgorithmName.SHA256),
        _ => new IncHasher(HashAlgorithmName.SHA512),
    };

    public static string ToHex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    public static string Extension(HashAlgo a) => a switch
    {
        HashAlgo.CRC32 => ".sfv",
        HashAlgo.MD5 => ".md5",
        HashAlgo.SHA1 => ".sha1",
        HashAlgo.SHA256 => ".sha256",
        HashAlgo.SHA512 => ".sha512",
        _ => ".xxh64",
    };

    public static HashAlgo? FromExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".sfv" or ".crc32" => HashAlgo.CRC32,
        ".md5" => HashAlgo.MD5,
        ".sha1" => HashAlgo.SHA1,
        ".sha256" => HashAlgo.SHA256,
        ".sha512" => HashAlgo.SHA512,
        ".xxh64" or ".xxh" => HashAlgo.XXH64,
        _ => null
    };

    public static HashAlgo? FromLength(int hexLen) => hexLen switch
    {
        8 => HashAlgo.CRC32,
        16 => HashAlgo.XXH64,
        32 => HashAlgo.MD5,
        40 => HashAlgo.SHA1,
        64 => HashAlgo.SHA256,
        128 => HashAlgo.SHA512,
        _ => null
    };

    public static bool IsChecksumFile(string path) => FromExtension(Path.GetExtension(path)) is not null;

    /// <summary>xxHash64 of a whole file</summary>
    public static ulong XxHashFile(string path, CancellationToken ct, long maxBytes = long.MaxValue)
    {
        var h = new XxHash64Hasher();
        var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
            long left = maxBytes;
            int n;
            while (left > 0 && (n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left))) > 0)
            {
                ct.ThrowIfCancellationRequested();
                h.Append(buf.AsSpan(0, n));
                left -= n;
            }
            return h.FinishValue();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
    }

    /// <summary>xxHash64 read straight from disk, bypassing the cache (falls back to a cached read)</summary>
    public static unsafe ulong XxHashFileUncached(string path, CancellationToken ct)
    {
        const FileOptions NoBuffering = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING
        const int Size = 1 << 20; // multiple of any sector size
        SafeFileHandle handle;
        try { handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, NoBuffering | FileOptions.SequentialScan); }
        catch { return XxHashFile(path, ct); }

        void* mem = System.Runtime.InteropServices.NativeMemory.AlignedAlloc(Size, 4096);
        try
        {
            using (handle)
            {
                var h = new XxHash64Hasher();
                var buf = new Span<byte>(mem, Size);
                long offset = 0;
                int n;
                while ((n = RandomAccess.Read(handle, buf, offset)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    h.Append(buf[..n]);
                    offset += n;
                }
                return h.FinishValue();
            }
        }
        catch (IOException) { return XxHashFile(path, ct); } // device without unbuffered support
        finally { System.Runtime.InteropServices.NativeMemory.AlignedFree(mem); }
    }
}

internal sealed class IncHasher : IHasher
{
    private readonly IncrementalHash _h;
    public IncHasher(HashAlgorithmName n) => _h = IncrementalHash.CreateHash(n);
    public void Append(ReadOnlySpan<byte> data) => _h.AppendData(data);
    public byte[] Finish() { var r = _h.GetHashAndReset(); _h.Dispose(); return r; }
}

/// <summary>CRC-32 (IEEE 802.3), slice-by-8</summary>
public sealed class Crc32Hasher : IHasher
{
    private static readonly uint[] T = Build();
    private uint _crc = 0xFFFFFFFF;

    private static uint[] Build()
    {
        var t = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        for (int i = 0; i < 256; i++)
            for (int k = 1; k < 8; k++)
                t[k * 256 + i] = (t[(k - 1) * 256 + i] >> 8) ^ t[t[(k - 1) * 256 + i] & 0xFF];
        return t;
    }

    public void Append(ReadOnlySpan<byte> s)
    {
        uint c = _crc;
        var t = T;
        while (s.Length >= 8)
        {
            uint one = BinaryPrimitives.ReadUInt32LittleEndian(s) ^ c;
            uint two = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]);
            c = t[7 * 256 + (one & 0xFF)] ^ t[6 * 256 + ((one >> 8) & 0xFF)] ^
                t[5 * 256 + ((one >> 16) & 0xFF)] ^ t[4 * 256 + (one >> 24)] ^
                t[3 * 256 + (two & 0xFF)] ^ t[2 * 256 + ((two >> 8) & 0xFF)] ^
                t[1 * 256 + ((two >> 16) & 0xFF)] ^ t[two >> 24];
            s = s[8..];
        }
        foreach (byte b in s) c = t[(c ^ b) & 0xFF] ^ (c >> 8);
        _crc = c;
    }

    public uint FinishValue() => ~_crc;

    public byte[] Finish()
    {
        var r = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(r, FinishValue());
        return r;
    }
}

/// <summary>xxHash64 (seed 0)</summary>
public sealed class XxHash64Hasher : IHasher
{
    private const ulong P1 = 11400714785074694791UL, P2 = 14029467366897019727UL, P3 = 1609587929392839161UL,
                        P4 = 9650029242287828579UL, P5 = 2870177450012600261UL;

    private ulong _v1 = unchecked(P1 + P2), _v2 = P2, _v3 = 0, _v4 = unchecked(0 - P1);
    private readonly byte[] _buf = new byte[32];
    private int _bufLen;
    private ulong _total;

    private static ulong Round(ulong acc, ulong input)
    {
        unchecked
        {
            acc += input * P2;
            acc = BitOperations.RotateLeft(acc, 31);
            return acc * P1;
        }
    }

    private static ulong Merge(ulong acc, ulong val)
    {
        unchecked
        {
            acc ^= Round(0, val);
            return acc * P1 + P4;
        }
    }

    public void Append(ReadOnlySpan<byte> s)
    {
        _total += (ulong)s.Length;
        if (_bufLen > 0)
        {
            int take = Math.Min(32 - _bufLen, s.Length);
            s[..take].CopyTo(_buf.AsSpan(_bufLen));
            _bufLen += take;
            s = s[take..];
            if (_bufLen < 32) return;
            Stripe(_buf);
            _bufLen = 0;
        }
        while (s.Length >= 32)
        {
            Stripe(s);
            s = s[32..];
        }
        if (s.Length > 0)
        {
            s.CopyTo(_buf);
            _bufLen = s.Length;
        }
    }

    private void Stripe(ReadOnlySpan<byte> s)
    {
        _v1 = Round(_v1, BinaryPrimitives.ReadUInt64LittleEndian(s));
        _v2 = Round(_v2, BinaryPrimitives.ReadUInt64LittleEndian(s[8..]));
        _v3 = Round(_v3, BinaryPrimitives.ReadUInt64LittleEndian(s[16..]));
        _v4 = Round(_v4, BinaryPrimitives.ReadUInt64LittleEndian(s[24..]));
    }

    public ulong FinishValue()
    {
        unchecked
        {
            ulong h;
            if (_total >= 32)
            {
                h = BitOperations.RotateLeft(_v1, 1) + BitOperations.RotateLeft(_v2, 7) +
                    BitOperations.RotateLeft(_v3, 12) + BitOperations.RotateLeft(_v4, 18);
                h = Merge(h, _v1); h = Merge(h, _v2); h = Merge(h, _v3); h = Merge(h, _v4);
            }
            else h = P5;
            h += _total;

            ReadOnlySpan<byte> r = _buf.AsSpan(0, _bufLen);
            while (r.Length >= 8)
            {
                h ^= Round(0, BinaryPrimitives.ReadUInt64LittleEndian(r));
                h = BitOperations.RotateLeft(h, 27) * P1 + P4;
                r = r[8..];
            }
            if (r.Length >= 4)
            {
                h ^= BinaryPrimitives.ReadUInt32LittleEndian(r) * P1;
                h = BitOperations.RotateLeft(h, 23) * P2 + P3;
                r = r[4..];
            }
            foreach (byte b in r)
            {
                h ^= b * P5;
                h = BitOperations.RotateLeft(h, 11) * P1;
            }
            h ^= h >> 33; h *= P2; h ^= h >> 29; h *= P3; h ^= h >> 32;
            return h;
        }
    }

    public byte[] Finish()
    {
        var r = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(r, FinishValue());
        return r;
    }
}
