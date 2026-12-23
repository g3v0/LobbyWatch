namespace Wc3.Mpq;

// Delivers plaintext from one packed chunk. Refills end on word boundaries
// except at the very end, independent of the decoder's requested read sizes.
internal sealed class MpqChunkInput(Stream source, long length, uint? key) : Stream
{
    private readonly byte[] buffer = new byte[(int)Math.Min(8192, length)];
    private MpqCrypto.Cipher cipher = new(key.GetValueOrDefault());
    private long remaining = length;
    private int start;
    private int end;

    private readonly bool encrypted = key.HasValue;

    public override long Length { get; } = length;
    public override bool CanRead => true;
    public override bool CanWrite => false;
    public override bool CanSeek => false;

    public override long Position
    {
        get => Length - remaining - (end - start);
        set => throw new NotSupportedException();
    }

    private void Fill()
    {
        if (start < end)
            return;
        // A decoder must stop at its format end marker. In particular ZLibStream
        // can otherwise interpret a physical EOF as success on a missing trailer.
        if (remaining == 0)
            throw new EndOfStreamException("Truncated packed chunk.");
        end = (int)Math.Min(remaining, buffer.Length);
        source.ReadExactly(buffer.AsSpan(0, end));
        if (encrypted)
            cipher.Decrypt(buffer.AsSpan(0, end));
        remaining -= end;
        start = 0;
    }

    public override int ReadByte()
    {
        Fill();
        return buffer[start++];
    }

    public override int Read(Span<byte> destination)
    {
        if (destination.IsEmpty)
            return 0;
        Fill();
        int count = Math.Min(destination.Length, end - start);
        buffer.AsSpan(start, count).CopyTo(destination);
        start += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
