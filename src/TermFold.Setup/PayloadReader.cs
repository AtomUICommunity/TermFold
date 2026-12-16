using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace TermFold.Setup;

/// <summary>
/// Reads and extracts the solid tar.br payload appended to TermFold.Setup.exe.
/// Trailer layout:
///   [tar.br bytes] [version utf8 bytes] [8B payloadOffset] [8B payloadLength] [4B versionLength] [8B magic "TFSETUP2"]
/// </summary>
internal static class PayloadReader
{
    private static ReadOnlySpan<byte> Magic => "TFSETUP2"u8;
    private const int TrailerFixedBytes = 8 + 8 + 4 + 8; // 28 bytes

    internal sealed record EmbeddedPayloadInfo(long PayloadOffset, long PayloadLength, string Version);

    public static bool TryReadInfo(string exePath, out EmbeddedPayloadInfo? info)
    {
        info = null;
        if (!File.Exists(exePath))
            return false;

        using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < TrailerFixedBytes)
            return false;

        Span<byte> trailer = stackalloc byte[TrailerFixedBytes];
        stream.Seek(-TrailerFixedBytes, SeekOrigin.End);
        if (stream.Read(trailer) != TrailerFixedBytes)
            return false;

        if (!trailer[20..28].SequenceEqual(Magic))
            return false;

        var offset = BinaryPrimitives.ReadInt64LittleEndian(trailer[0..8]);
        var length = BinaryPrimitives.ReadInt64LittleEndian(trailer[8..16]);
        var versionLen = BinaryPrimitives.ReadInt32LittleEndian(trailer[16..20]);

        if (offset <= 0 || length <= 0 || versionLen < 0 || versionLen > 128)
            return false;

        if (offset + length + versionLen + TrailerFixedBytes != stream.Length)
            return false;

        var version = "";
        if (versionLen > 0)
        {
            Span<byte> verBuf = stackalloc byte[versionLen];
            stream.Seek(offset + length, SeekOrigin.Begin);
            if (stream.Read(verBuf) != versionLen)
                return false;
            version = Encoding.UTF8.GetString(verBuf);
        }

        info = new EmbeddedPayloadInfo(offset, length, version);
        return true;
    }

    public static void ExtractTarBrotli(
        string exePath,
        EmbeddedPayloadInfo info,
        string destination,
        Action<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        using var fileStream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var bounded = new BoundedReadStream(fileStream, info.PayloadOffset, info.PayloadLength);
        using var brotli = new BrotliStream(bounded, CompressionMode.Decompress, leaveOpen: true);
        using var tar = new TarReader(brotli, leaveOpen: true);

        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.Name.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(name) || name == ".")
                continue;

            var combined = Path.GetFullPath(Path.Combine(root, name));
            if (!combined.StartsWith(rootPrefix, comparison) && !string.Equals(combined, Path.TrimEndingDirectorySeparator(root), comparison))
                throw new InvalidDataException($"Illegal archive entry path: {entry.Name}");

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(combined);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(combined)!);
                if (entry.DataStream is not null)
                {
                    using var outFile = new FileStream(combined, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
                    entry.DataStream.CopyTo(outFile);
                }
                else
                {
                    using var _ = File.Create(combined);
                }
            }

            if (info.PayloadLength > 0)
                progress?.Invoke(Math.Clamp((double)bounded.Position / info.PayloadLength, 0, 1));
        }

        progress?.Invoke(1.0);
    }

    public static void CreateTarBrotli(string sourceDirectory, string destinationFile)
    {
        using var outStream = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        using var brotli = new BrotliStream(outStream, new BrotliCompressionOptions { Quality = 9 }, leaveOpen: true);
        TarFile.CreateFromDirectory(sourceDirectory, brotli, includeBaseDirectory: false);
    }

    public static void CopyStubExecutable(string exePath, long stubLength, string destinationExePath)
    {
        using var src = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var dst = new FileStream(destinationExePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        var remaining = stubLength;
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = src.Read(buffer, 0, toRead);
            if (read <= 0)
                break;
            dst.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private sealed class BoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _start;
        private readonly long _length;
        private long _pos;

        public BoundedReadStream(Stream inner, long start, long length)
        {
            _inner = inner;
            _start = start;
            _length = length;
            _inner.Seek(start, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _pos;
            if (remaining <= 0) return 0;
            var toRead = (int)Math.Min(count, remaining);
            var read = _inner.Read(buffer, offset, toRead);
            _pos += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
