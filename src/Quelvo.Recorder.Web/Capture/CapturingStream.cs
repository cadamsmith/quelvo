// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
namespace Quelvo.Recorder.Web;

/// <summary>
/// A response filter that passes every byte through to the next stream unchanged and keeps a copy of the first
/// <c>maxCapturedBytes</c> of them. It counts every byte, so the recording can say how long the body really was.
/// </summary>
public sealed class CapturingStream : Stream
{
    private readonly Stream inner;
    private readonly int maxCapturedBytes;
    private readonly MemoryStream captured = new MemoryStream();

    public CapturingStream(Stream inner, int maxCapturedBytes)
    {
        if (maxCapturedBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapturedBytes));
        }

        this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        this.maxCapturedBytes = maxCapturedBytes;
    }

    /// <summary>Every byte written, including those past the cap.</summary>
    public long TotalBytes { get; private set; }

    /// <summary>True when more bytes were written than were kept.</summary>
    public bool Truncated => TotalBytes > captured.Length;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>A copy of the kept bytes.</summary>
    public byte[] GetCapturedBytes() => captured.ToArray();

    public override void Write(byte[] buffer, int offset, int count)
    {
        inner.Write(buffer, offset, count);

        var room = maxCapturedBytes - (int)captured.Length;
        if (room > 0)
        {
            captured.Write(buffer, offset, Math.Min(room, count));
        }

        TotalBytes += count;
    }

    public override void Flush() => inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
