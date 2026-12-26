using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace SkyWright.Engine;

/// <summary>A plugin file held open together with the hash of its bytes, taken through the same handle. From <see cref="Hold"/> until
/// this is disposed no other program can write, move, replace or delete the file (they can read it), so the hash stays true of the
/// bytes on disk; whatever is kept under a plugin's hash takes this, never a bare hash. The hold is a lock on the modder's plugin:
/// its owner disposes it however its work ends. In an access scan the owner is AccessPluginReads, which holds each plugin from the first
/// setup that needs its hash until the run returns, after its results are written. A held plugin costs one file handle and no buffer.</summary>
public sealed class HeldPlugin : IDisposable
{
    readonly SafeFileHandle _hold;
    readonly string _path, _sha;
    bool _letGo;

    HeldPlugin(string path, SafeFileHandle hold)
    {
        (_path, _hold) = (path, hold);
        _sha = Hash(hold);
        Length = RandomAccess.GetLength(hold);
        WrittenUtc = File.GetLastWriteTimeUtc(path);
    }

    /// <summary>Open the plugin at <paramref name="path"/>, hold it and hash it. A file that cannot be opened or read throws what the
    /// system says of it, and is not held.</summary>
    public static HeldPlugin Hold(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        var hold = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        try { return new HeldPlugin(full, hold); }
        catch { hold.Dispose(); throw; }
    }

    static string Hash(SafeFileHandle file)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);   // given back for the next plugin
        try
        {
            long at = 0;
            for (int n; (n = RandomAccess.Read(file, buffer, at)) > 0; at += n) sha.AppendData(buffer, 0, n);
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>The file's full path.</summary>
    public string Path => _path;
    /// <summary>The sha256 of the file's bytes, lower-case hex. Refused once the file was let go: it may have changed since.</summary>
    public string ContentSha { get { ObjectDisposedException.ThrowIf(_letGo, this); return _sha; } }
    /// <summary>The file's length and last write time when it was hashed.</summary>
    public long Length { get; }
    public DateTime WrittenUtc { get; }

    public void Dispose() { _letGo = true; _hold.Dispose(); }
}
