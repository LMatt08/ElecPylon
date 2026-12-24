namespace BaslerScope.Core;

public readonly ref struct FrameView
{
    public ReadOnlySpan<byte> Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public long FrameNumber { get; }
    public long TimestampTicks { get; }

    public FrameView(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int stride,
        long frameNumber,
        long timestampTicks)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (stride < width)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), "Stride must be greater than or equal to width.");
        }

        long requiredBytes = (long)stride * height;
        if (pixels.Length < requiredBytes)
        {
            throw new ArgumentException("Pixel buffer is smaller than stride * height.", nameof(pixels));
        }

        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
        FrameNumber = frameNumber;
        TimestampTicks = timestampTicks;
    }
}

public delegate void FrameReceivedHandler(in FrameView frame);
