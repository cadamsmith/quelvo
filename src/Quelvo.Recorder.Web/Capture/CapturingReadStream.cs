// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
namespace Quelvo.Recorder.Web;

/// <summary>
/// A request filter that passes every byte read from the next stream through unchanged and keeps a copy of the first
/// <c>maxCapturedBytes</c> of them. ASP.NET reads the whole request body through the filter once, when the body is
/// first needed, so the copy survives the app disposing <c>Request.InputStream</c> afterwards (ADR 0022).
/// </summary>
public sealed class CapturingReadStream : Stream
{
    private readonly Stream inner;
    private readonly int maxCapturedBytes;
    private readonly MemoryStream captured = new MemoryStream();

    public CapturingReadStream(Stream inner, int maxCapturedBytes)
    {
        if (maxCapturedBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapturedBytes));
        }

        this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        this.maxCapturedBytes = maxCapturedBytes;
    }

    /// <summary>Every byte read, including those past the cap.</summary>
    public long TotalBytes { get; private set; }

    /// <summary>True once the inner stream has reported its end: the whole body went through the filter.</summary>
    public bool ReachedEnd { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => throw new NotSupportedException();
    }

    /// <summary>A copy of the kept bytes.</summary>
    public byte[] GetCapturedBytes() => captured.ToArray();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, count);
        if (read == 0 && count > 0)
        {
            ReachedEnd = true;
            return 0;
        }

        var room = maxCapturedBytes - (int)captured.Length;
        if (room > 0)
        {
            captured.Write(buffer, offset, Math.Min(room, read));
        }

        TotalBytes += read;
        return read;
    }

    public override void Flush()
    {
    }

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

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
