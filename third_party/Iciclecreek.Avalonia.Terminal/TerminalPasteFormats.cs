using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using XT = global::XTerm;

namespace Iciclecreek.Terminal;

/// <summary>A single-use paste after host approval, bound to the original terminal session.</summary>
public sealed class PreparedPaste
{
    private readonly Func<bool> _current;
    private Func<Task>? _send;

    internal PreparedPaste(Func<bool> current, Func<Task> send) => (_current, _send) = (current, send);

    public bool CanCommit => _send != null && _current();

    /// <summary>Call on the terminal's UI thread. A stale or consumed paste sends nothing.</summary>
    public Task CommitAsync()
    {
        var send = _send;
        _send = null;
        return send != null && _current() ? send() : Task.CompletedTask;
    }
}

/// <summary>The formats an announced paste offers, by MIME type.</summary>
public sealed class TerminalPasteFormats
{
    private readonly List<string> _mimes = new();
    private readonly Dictionary<string, byte[]> _data = new();

    public void Add(string mime, byte[] bytes)
    {
        if (_data.ContainsKey(mime))
            return;
        _mimes.Add(mime);
        _data[mime] = bytes;
    }

    public bool Has(string mime) => _data.ContainsKey(mime);

    public bool IsEmpty => _mimes.Count == 0;

    public string? Text => _data.TryGetValue("text/plain", out var bytes)
        ? System.Text.Encoding.UTF8.GetString(bytes)
        : null;

    /// <summary>The same formats with <c>text/plain</c> set to <paramref name="text"/>, or dropped when it is empty.</summary>
    internal TerminalPasteFormats WithText(string text)
    {
        var copy = new TerminalPasteFormats();
        foreach (var mime in _mimes)
        {
            if (mime != "text/plain")
                copy.Add(mime, _data[mime]);
        }
        if (text.Length > 0)
            copy.Add("text/plain", System.Text.Encoding.UTF8.GetBytes(text));
        return copy;
    }

    internal XT.TerminalPaste? ToPaste() => IsEmpty
        ? null
        : new XT.TerminalPaste(_mimes, mime => _data.TryGetValue(mime, out var bytes) ? bytes : null);

    /// <summary>Collect formats before the clipboard is released. A bad optional format does not
    /// discard an otherwise usable paste. Preserve native MIME data including text/plain.</summary>
    public static async Task<TerminalPasteFormats> ReadAsync(IAsyncDataTransfer data)
    {
        var formats = new TerminalPasteFormats();
        bool failed = false;
        foreach (var format in data.Formats)
        {
            var id = format.Identifier;
            if (!id.Contains('/') && !id.Equals("PNG", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var bytes = await data.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(id));
                if (bytes is not { Length: > 0 }) continue;
                if (IsPngFormat(id))
                {
                    if (IsPng(bytes)) formats.Add("image/png", bytes);
                    else failed = true;
                }
                else formats.Add(id, bytes);
            }
            catch { failed = true; }
        }

        try
        {
            if (!formats.Has("text/plain") && await data.TryGetTextAsync() is { Length: > 0 } text)
                formats.Add("text/plain", Encoding.UTF8.GetBytes(text));
        }
        catch { failed = true; }
        try
        {
            if (!formats.Has("text/uri-list") && await data.TryGetFilesAsync() is { Length: > 0 } files)
                formats.Add("text/uri-list", Encoding.UTF8.GetBytes(string.Join('\n', files.Select(f => f.Path.AbsoluteUri))));
        }
        catch { failed = true; }
        try
        {
            if (!formats.Has("image/png") && await EncodeBitmapAsync(data) is { } png)
                formats.Add("image/png", png);
        }
        catch { failed = true; }
        if (formats.IsEmpty && (failed || data.Contains(DataFormat.Bitmap)))
            throw new InvalidDataException("No usable clipboard format.");
        return formats;
    }

    private static bool IsPngFormat(string id) =>
        id.Equals("image/png", StringComparison.OrdinalIgnoreCase) || id.Equals("PNG", StringComparison.OrdinalIgnoreCase);

    private static bool IsPng(byte[] bytes) =>
        bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

    private static async Task<byte[]?> EncodeBitmapAsync(IAsyncDataTransfer data)
    {
        using var bitmap = await data.TryGetBitmapAsync();
        if (bitmap == null) return null;
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    /// <summary>Read only image formats for a host that handles images separately.</summary>
    public static async Task<byte[]?> ReadPngAsync(IAsyncDataTransfer data)
    {
        var failed = false;
        foreach (var format in data.Formats.Where(f => IsPngFormat(f.Identifier)))
        {
            try
            {
                if (await data.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(format.Identifier)) is { } bytes
                    && IsPng(bytes)) return bytes;
            }
            catch { }
            failed = true;
        }
        var png = await EncodeBitmapAsync(data);
        if (png == null && (failed || data.Contains(DataFormat.Bitmap)))
            throw new InvalidDataException("Clipboard image conversion failed.");
        return png;
    }
}
