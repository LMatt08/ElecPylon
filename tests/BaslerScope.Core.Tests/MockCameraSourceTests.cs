using BaslerScope.Core;
using Xunit;

namespace BaslerScope.Core.Tests;

public sealed class MockCameraSourceTests
{
    [Fact]
    public void Constructor_UsesAcA1600Defaults()
    {
        using var source = new MockCameraSource();

        Assert.Equal(CameraConnectionState.Disconnected, source.State);
        Assert.NotNull(source.Capabilities);
        Assert.Equal(1626, source.Capabilities.MaxWidth);
        Assert.Equal(1236, source.Capabilities.MaxHeight);
        Assert.Equal(20.0, source.Capabilities.NominalFps);
        Assert.True(source.Capabilities.SupportsAutoExposureOnce);
    }

    [Theory]
    [InlineData(0, 100, 20.0)]
    [InlineData(100, 0, 20.0)]
    [InlineData(100, 100, 0.0)]
    [InlineData(100, 100, -5.0)]
    [InlineData(100, 100, double.NaN)]
    public void Constructor_InvalidArguments_Throws(int width, int height, double fps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MockCameraSource(width, height, fps));
    }

    [Fact]
    public async Task StartAsync_EmitsValidMono8Frames_WithGradientAndSaturatedZone()
    {
        using var source = new MockCameraSource(width: 320, height: 240, targetFps: 60.0);
        var frameReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        int width = 0;
        int height = 0;
        int stride = 0;
        int length = 0;
        long frameNumber = 0;
        long timestamp = 0;
        byte minPixel = 255;
        byte maxPixel = 0;
        bool hasSaturated255 = false;
        bool hasMidTone = false;

        source.FrameReceived += (in FrameView frame) =>
        {
            if (frameReceived.Task.IsCompleted)
            {
                return;
            }

            width = frame.Width;
            height = frame.Height;
            stride = frame.Stride;
            length = frame.Pixels.Length;
            frameNumber = frame.FrameNumber;
            timestamp = frame.TimestampTicks;

            foreach (byte p in frame.Pixels)
            {
                if (p < minPixel)
                {
                    minPixel = p;
                }

                if (p > maxPixel)
                {
                    maxPixel = p;
                }

                if (p == 255)
                {
                    hasSaturated255 = true;
                }
                else if (p is >= 64 and <= 192)
                {
                    hasMidTone = true;
                }
            }

            frameReceived.TrySetResult(true);
        };

        await source.StartAsync();
        await frameReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(CameraConnectionState.Grabbing, source.State);
        Assert.Equal(320, width);
        Assert.Equal(240, height);
        Assert.Equal(320, stride);
        Assert.Equal(320 * 240, length);
        Assert.Equal(1, frameNumber);
        Assert.True(timestamp > 0);
        Assert.Equal(0, minPixel);
        Assert.Equal(255, maxPixel);
        Assert.True(hasSaturated255);
        Assert.True(hasMidTone);

        await source.StopAsync();
        Assert.Equal(CameraConnectionState.Connected, source.State);
    }

    [Fact]
    public async Task ConsecutiveFrames_AreAnimatedAndMonotonic()
    {
        using var source = new MockCameraSource(width: 256, height: 128, targetFps: 120.0);
        var twoFrames = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        byte[]? first = null;
        byte[]? second = null;
        long firstNumber = 0;
        long secondNumber = 0;
        long firstTimestamp = 0;
        long secondTimestamp = 0;

        source.FrameReceived += (in FrameView frame) =>
        {
            if (first is null)
            {
                first = frame.Pixels.ToArray();
                firstNumber = frame.FrameNumber;
                firstTimestamp = frame.TimestampTicks;
            }
            else if (second is null)
            {
                second = frame.Pixels.ToArray();
                secondNumber = frame.FrameNumber;
                secondTimestamp = frame.TimestampTicks;
                twoFrames.TrySetResult(true);
            }
        };

        await source.StartAsync();
        await twoFrames.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await source.StopAsync();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.True(secondNumber > firstNumber);
        Assert.True(secondTimestamp >= firstTimestamp);
        Assert.False(first.AsSpan().SequenceEqual(second));
    }

    [Fact]
    public void ExposureUs_IsClampedToCapabilities_AndAutoOnceNotifiesExposureChanged()
    {
        using var source = new MockCameraSource();
        CameraCapabilities caps = source.Capabilities!;
        double? notifiedExposure = null;
        source.ExposureChanged += value => notifiedExposure = value;

        Assert.Equal(0, source.TransportErrorCount);

        source.ExposureUs = -10.0;
        Assert.Equal(caps.MinExposureUs, source.ExposureUs);

        source.ExposureUs = double.MaxValue;
        Assert.Equal(caps.MaxExposureUs, source.ExposureUs);

        source.TriggerAutoExposureOnce();
        Assert.InRange(source.ExposureUs, caps.MinExposureUs, caps.MaxExposureUs);
        Assert.Equal(source.ExposureUs, notifiedExposure);
    }

    [Fact]
    public async Task StartStop_AreIdempotent_AndDisposeTransitionsToDisconnected()
    {
        var source = new MockCameraSource(width: 64, height: 64, targetFps: 30.0);

        await source.StartAsync();
        await source.StartAsync();
        Assert.Equal(CameraConnectionState.Grabbing, source.State);

        await source.StopAsync();
        await source.StopAsync();
        Assert.Equal(CameraConnectionState.Connected, source.State);

        source.Dispose();
        source.Dispose();
        Assert.Equal(CameraConnectionState.Disconnected, source.State);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => source.StartAsync());
    }
}
