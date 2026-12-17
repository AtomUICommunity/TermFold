using TermFold.Protocol;

namespace TermFold.Tests;

public sealed class WireTests
{
    private static async Task<List<Message>> RoundTrip(params Message[] messages)
    {
        using var stream = new MemoryStream();
        using (var writer = Wire.Writer(stream))
            foreach (var message in messages) await Wire.WriteAsync(writer, message, default);
        stream.Position = 0;
        using var reader = Wire.Reader(stream);
        var read = new List<Message>();
        while (await Wire.ReadAsync(reader, default) is { } message) read.Add(message);
        return read;
    }

    private static byte[] Bytes(int length, int seed) => Enumerable.Range(0, length).Select(i => (byte)(i * 31 + seed)).ToArray();

    [Fact]
    public async Task Small_large_and_small_messages_keep_their_bytes_and_order()
    {
        // The large frame grows the reader's buffers past what it keeps; the frame after it must still be exact.
        var frames = new[] { Bytes(10, 1), Bytes(1_048_576, 2), Bytes(16 * 1024, 3), Bytes(0, 4) };
        var read = await RoundTrip(frames.Select((f, i) => Message.Create(null, "output", new OutputFrame(i, f))).ToArray());
        Assert.Equal(frames.Length, read.Count);
        for (var i = 0; i < frames.Length; i++)
        {
            var frame = read[i].Get<OutputFrame>();
            Assert.Equal(i, frame.Offset);
            Assert.Equal(frames[i], frame.Data);
        }
    }

    [Fact]
    public async Task Multibyte_text_survives_whatever_the_line_length()
    {
        // CJK, an emoji (a surrogate pair) and accents, both in a short line and in one that outgrows the buffers.
        var text = "終端 TermFold 😀 café";
        var long_ = string.Concat(Enumerable.Repeat(text, 20_000));
        var read = await RoundTrip(Message.Create("a", "rename", new RenameRequest("s", text)), Message.Create("b", "rename", new RenameRequest("s", long_)));
        Assert.Equal(text, read[0].Get<RenameRequest>().Name);
        Assert.Equal(long_, read[1].Get<RenameRequest>().Name);
    }

    [Fact]
    public async Task A_line_over_the_limit_is_refused()
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string('x', Wire.MaxLineCharacters + 1) + "\n"));
        using var reader = Wire.Reader(stream);
        await Assert.ThrowsAsync<InvalidDataException>(() => Wire.ReadAsync(reader, default));
    }
}
