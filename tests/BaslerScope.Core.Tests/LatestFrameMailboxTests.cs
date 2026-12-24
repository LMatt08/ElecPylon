using BaslerScope.Core;
using Xunit;

namespace BaslerScope.Core.Tests;

public sealed class LatestFrameMailboxTests
{
    [Fact]
    public void TryAcquireLatest_WhenEmpty_ReturnsFalse()
    {
        var mailbox = new LatestFrameMailbox();

        bool acquired = mailbox.TryAcquireLatest(out LatestFrameView frame);

        Assert.False(acquired);
        Assert.True(frame.Pixels.IsEmpty);
        Assert.False(mailbox.TryGetCurrent(out _));
        Assert.Equal(0, mailbox.PublishedFrames);
        Assert.Equal(0, mailbox.OverwrittenFrames);
    }

    [Fact]
    public void TryGetCurrent_WhenConsumerIsFrozen_KeepsHeldSlotWithoutConsumingNewFrames()
    {
        var mailbox = new LatestFrameMailbox();
        byte[] buffer = new byte[16];

        Array.Fill(buffer, (byte)11);
        var first = new FrameView(buffer, 4, 4, 4, frameNumber: 1, timestampTicks: 100);
        mailbox.Publish(in first);

        Assert.True(mailbox.TryAcquireLatest(out LatestFrameView frozen));
        Assert.Equal(1, frozen.FrameNumber);
        Assert.Equal((byte)11, frozen.Pixels[0]);

        // Le producteur continue de publier pendant que le consommateur est en Freeze.
        for (int i = 2; i <= 6; i++)
        {
            Array.Fill(buffer, (byte)(i * 10));
            var next = new FrameView(buffer, 4, 4, 4, frameNumber: i, timestampTicks: i * 100);
            mailbox.Publish(in next);
        }

        // TryGetCurrent relit le slot gelé sans le corrompre ni consommer la trame 6 en attente.
        Assert.True(mailbox.TryGetCurrent(out LatestFrameView held1));
        Assert.Equal(1, held1.FrameNumber);
        Assert.All(held1.Pixels.ToArray(), b => Assert.Equal((byte)11, b));

        Assert.True(mailbox.TryGetCurrent(out LatestFrameView held2));
        Assert.Equal(1, held2.FrameNumber);

        // Sortie du Freeze : TryAcquireLatest récupère immédiatement la toute dernière trame (6).
        Assert.True(mailbox.TryAcquireLatest(out LatestFrameView resumed));
        Assert.Equal(6, resumed.FrameNumber);
        Assert.All(resumed.Pixels.ToArray(), b => Assert.Equal((byte)60, b));
    }

    [Fact]
    public void Publish_WithStridePadding_CopiesOnlyValidPixels()
    {
        var mailbox = new LatestFrameMailbox();
        const int width = 5;
        const int height = 3;
        const int stride = 8;
        byte[] raw = new byte[stride * height];
        Array.Fill(raw, (byte)0xAA); // Sentinel padding bytes

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                raw[(y * stride) + x] = (byte)((y * 10) + x);
            }
        }

        var view = new FrameView(raw, width, height, stride, frameNumber: 7, timestampTicks: 12345);
        mailbox.Publish(in view);

        bool acquired = mailbox.TryAcquireLatest(out LatestFrameView latest);

        Assert.True(acquired);
        Assert.Equal(width, latest.Width);
        Assert.Equal(height, latest.Height);
        Assert.Equal(7, latest.FrameNumber);
        Assert.Equal(12345, latest.TimestampTicks);
        Assert.Equal(width * height, latest.Pixels.Length);

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Assert.Equal((byte)((y * 10) + x), latest.Pixels[(y * width) + x]);
            }
        }
    }

    [Fact]
    public void Publish_MultipleFramesBeforeConsume_KeepsLatestAndCountsExactOverwrites()
    {
        var mailbox = new LatestFrameMailbox();
        byte[] buffer = new byte[16];

        for (int i = 1; i <= 5; i++)
        {
            Array.Fill(buffer, (byte)i);
            var view = new FrameView(buffer, 4, 4, 4, frameNumber: i, timestampTicks: i * 100);
            mailbox.Publish(in view);
        }

        Assert.Equal(5, mailbox.PublishedFrames);
        Assert.Equal(4, mailbox.OverwrittenFrames);

        Assert.True(mailbox.TryAcquireLatest(out LatestFrameView latest));
        Assert.Equal(5, latest.FrameNumber);
        Assert.Equal(500, latest.TimestampTicks);
        Assert.All(latest.Pixels.ToArray(), b => Assert.Equal((byte)5, b));

        // Plus aucune trame neuve : le second appel échoue sans incrémenter OverwrittenFrames.
        Assert.False(mailbox.TryAcquireLatest(out _));
        Assert.Equal(4, mailbox.OverwrittenFrames);
    }

    [Fact]
    public void Publish_DynamicResolutionChange_ReallocatesSlotsCleanly()
    {
        var mailbox = new LatestFrameMailbox();

        byte[] small = new byte[4 * 3];
        Array.Fill(small, (byte)42);
        var smallView = new FrameView(small, 4, 3, 4, frameNumber: 1, timestampTicks: 10);
        mailbox.Publish(in smallView);
        Assert.True(mailbox.TryAcquireLatest(out LatestFrameView f1));
        Assert.Equal(4, f1.Width);
        Assert.Equal(3, f1.Height);
        Assert.Equal((byte)42, f1.Pixels[0]);

        byte[] large = new byte[16 * 12];
        Array.Fill(large, (byte)200);
        var largeView = new FrameView(large, 16, 12, 16, frameNumber: 2, timestampTicks: 20);
        mailbox.Publish(in largeView);
        Assert.True(mailbox.TryAcquireLatest(out LatestFrameView f2));
        Assert.Equal(16, f2.Width);
        Assert.Equal(12, f2.Height);
        Assert.Equal(16 * 12, f2.Pixels.Length);
        Assert.All(f2.Pixels.ToArray(), b => Assert.Equal((byte)200, b));
    }

    [Fact]
    public async Task ConcurrentSpsc_ProducesNoCorruption_AndAccountingMatches()
    {
        var mailbox = new LatestFrameMailbox();
        const int width = 64;
        const int height = 32;
        const int totalFrames = 5_000;

        int producerDone = 0;
        long consumed = 0;
        long lastFrameNumber = 0;
        string? corruptionError = null;

        Task producer = Task.Run(() =>
        {
            byte[] src = new byte[width * height];
            for (int n = 1; n <= totalFrames; n++)
            {
                byte tag = (byte)(n & 0xFF);
                src.AsSpan().Fill(tag);
                // Deuxième empreinte pour détecter toute déchirure entre lignes.
                src[^1] = (byte)((n >> 8) & 0xFF);

                var view = new FrameView(src, width, height, width, frameNumber: n, timestampTicks: n);
                mailbox.Publish(in view);
            }

            Volatile.Write(ref producerDone, 1);
        });

        Task consumer = Task.Run(() =>
        {
            while (true)
            {
                if (mailbox.TryAcquireLatest(out LatestFrameView latest))
                {
                    if (latest.FrameNumber <= lastFrameNumber)
                    {
                        corruptionError = $"Frame number regressed: {latest.FrameNumber} <= {lastFrameNumber}";
                        return;
                    }

                    byte expectedTag = (byte)(latest.FrameNumber & 0xFF);
                    byte expectedHigh = (byte)((latest.FrameNumber >> 8) & 0xFF);
                    ReadOnlySpan<byte> pixels = latest.Pixels;

                    for (int i = 0; i < pixels.Length - 1; i++)
                    {
                        if (pixels[i] != expectedTag)
                        {
                            corruptionError = $"Pixel mismatch at frame {latest.FrameNumber}, idx {i}: got {pixels[i]}, expected {expectedTag}";
                            return;
                        }
                    }

                    if (pixels[^1] != expectedHigh)
                    {
                        corruptionError = $"Trailer byte mismatch at frame {latest.FrameNumber}: got {pixels[^1]}, expected {expectedHigh}";
                        return;
                    }

                    lastFrameNumber = latest.FrameNumber;
                    consumed++;

                    // Pause périodique pour provoquer volontairement des écrasements concurrents.
                    if ((consumed & 0x1F) == 0)
                    {
                        Thread.SpinWait(500);
                    }
                }
                else if (Volatile.Read(ref producerDone) == 1)
                {
                    // On vérifie la trame finale éventuelle via le même chemin de validation.
                    if ((mailbox.PublishedFrames == consumed + mailbox.OverwrittenFrames))
                    {
                        break;
                    }
                }
            }
        });

        await Task.WhenAll(producer, consumer);

        Assert.Null(corruptionError);
        Assert.Equal(totalFrames, mailbox.PublishedFrames);
        Assert.Equal(totalFrames, consumed + mailbox.OverwrittenFrames);
        Assert.Equal(totalFrames, lastFrameNumber);
    }
}
