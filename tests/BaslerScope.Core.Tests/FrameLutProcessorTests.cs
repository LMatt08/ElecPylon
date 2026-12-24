using System.Runtime.InteropServices;
using BaslerScope.Core;
using Xunit;

namespace BaslerScope.Core.Tests;

public sealed class FrameLutProcessorTests
{
    [Fact]
    public void DefaultLut_IsIdentityGrayscale_WithOpaqueAlpha()
    {
        var lut = new FrameLutProcessor();

        Assert.Equal(1.0, lut.Gamma);
        Assert.False(lut.ZebraEnabled);
        Assert.Equal(1, lut.LutRebuildCount);

        for (int i = 0; i < 256; i++)
        {
            uint expected = 0xFF000000u | ((uint)i << 16) | ((uint)i << 8) | (uint)i;
            Assert.Equal(expected, lut.Lookup((byte)i));
        }
    }

    [Theory]
    [InlineData(0.1, FrameLutProcessor.MinGamma)]
    [InlineData(-5.0, FrameLutProcessor.MinGamma)]
    [InlineData(0.3, 0.3)]
    [InlineData(1.0, 1.0)]
    [InlineData(2.0, 2.0)]
    [InlineData(9.5, FrameLutProcessor.MaxGamma)]
    public void Gamma_ClampsToAllowedBounds_AndMatchesRoundedPowerFormula(double inputGamma, double expectedGamma)
    {
        var lut = new FrameLutProcessor();
        lut.Gamma = inputGamma;

        Assert.Equal(expectedGamma, lut.Gamma);
        Assert.Equal(0xFF000000u, lut.Lookup(0));
        Assert.Equal(0xFFFFFFFFu, lut.Lookup(255));

        for (int i = 1; i < 255; i++)
        {
            uint v = (uint)Math.Clamp((int)Math.Round(Math.Pow(i / 255.0, expectedGamma) * 255.0), 0, 255);
            uint expected = 0xFF000000u | (v << 16) | (v << 8) | v;
            Assert.Equal(expected, lut.Lookup((byte)i));
        }
    }

    [Fact]
    public void Gamma_UnderOne_BrightensShadows_AndOverOne_DarkensMidtones()
    {
        var brightShadows = new FrameLutProcessor(initialGamma: 0.3);
        var darkMidtones = new FrameLutProcessor(initialGamma: 2.0);

        byte shadowOut = (byte)(brightShadows.Lookup(24) & 0xFF);
        byte midOut = (byte)(darkMidtones.Lookup(128) & 0xFF);

        Assert.True(shadowOut > 24);
        Assert.True(midOut < 128);
    }

    [Fact]
    public void Gamma_NaN_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameLutProcessor(double.NaN));

        var lut = new FrameLutProcessor();
        Assert.Throws<ArgumentOutOfRangeException>(() => lut.Gamma = double.NaN);
    }

    [Fact]
    public void Zebra_ColorsOnlyPixel255InBrightRed_Leaving254Gray_AndCleanLookupOmitsZebra()
    {
        var lut = new FrameLutProcessor(initialGamma: 1.0, initialZebraEnabled: true);

        Assert.Equal(0xFFFEFEFEu, lut.Lookup(254, includeZebra: true));
        Assert.Equal(FrameLutProcessor.ZebraColorBgra32, lut.Lookup(255, includeZebra: true));
        Assert.Equal(0xFFFFFFFFu, lut.Lookup(255, includeZebra: false));

        lut.ZebraEnabled = false;
        Assert.Equal(0xFFFFFFFFu, lut.Lookup(255, includeZebra: true));
    }

    [Fact]
    public void Apply_RespectsSourceAndDestinationStrides_AndPreservesPadding()
    {
        var lut = new FrameLutProcessor(initialGamma: 0.5, initialZebraEnabled: true);

        const int width = 3;
        const int height = 2;
        const int srcStride = 5;
        const int dstStrideUints = 5;
        const int dstStrideBytes = dstStrideUints * sizeof(uint);
        const uint dstSentinel = 0xDEADBEEFu;

        byte[] src = new byte[srcStride * height];
        // Le padding source est rempli avec 255 : s'il était lu par erreur, Zebra écrirait du rouge.
        Array.Fill(src, (byte)255);

        src[0] = 0;
        src[1] = 254;
        src[2] = 255;

        src[srcStride + 0] = 64;
        src[srcStride + 1] = 128;
        src[srcStride + 2] = 255;

        uint[] dstLive = new uint[dstStrideUints * height];
        Array.Fill(dstLive, dstSentinel);

        GCHandle liveHandle = GCHandle.Alloc(dstLive, GCHandleType.Pinned);
        try
        {
            lut.Apply(src, width, height, srcStride, liveHandle.AddrOfPinnedObject(), dstStrideBytes, includeZebra: true);
        }
        finally
        {
            liveHandle.Free();
        }

        Assert.Equal(lut.Lookup(0), dstLive[0]);
        Assert.Equal(lut.Lookup(254), dstLive[1]);
        Assert.Equal(FrameLutProcessor.ZebraColorBgra32, dstLive[2]);
        Assert.Equal(dstSentinel, dstLive[3]);
        Assert.Equal(dstSentinel, dstLive[4]);

        Assert.Equal(lut.Lookup(64), dstLive[dstStrideUints + 0]);
        Assert.Equal(lut.Lookup(128), dstLive[dstStrideUints + 1]);
        Assert.Equal(FrameLutProcessor.ZebraColorBgra32, dstLive[dstStrideUints + 2]);
        Assert.Equal(dstSentinel, dstLive[dstStrideUints + 3]);
        Assert.Equal(dstSentinel, dstLive[dstStrideUints + 4]);

        // Mode export propre (includeZebra: false) : 255 redevient blanc.
        uint[] dstClean = new uint[dstStrideUints * height];
        GCHandle cleanHandle = GCHandle.Alloc(dstClean, GCHandleType.Pinned);
        try
        {
            lut.Apply(src, width, height, srcStride, cleanHandle.AddrOfPinnedObject(), dstStrideBytes, includeZebra: false);
        }
        finally
        {
            cleanHandle.Free();
        }

        Assert.Equal(0xFFFFFFFFu, dstClean[2]);
        Assert.Equal(0xFFFFFFFFu, dstClean[dstStrideUints + 2]);
    }

    [Fact]
    public void Apply_DoesNotRebuildLut_AndSameAssignmentsAreNoOps()
    {
        var lut = new FrameLutProcessor(initialGamma: 1.0, initialZebraEnabled: false);
        Assert.Equal(1, lut.LutRebuildCount);

        lut.Gamma = 1.0;
        lut.ZebraEnabled = false;
        Assert.Equal(1, lut.LutRebuildCount);

        byte[] src = [0, 128, 255];
        uint[] dst = new uint[3];
        GCHandle dstHandle = GCHandle.Alloc(dst, GCHandleType.Pinned);
        try
        {
            nint dstPtr = dstHandle.AddrOfPinnedObject();
            lut.Apply(src, 3, 1, 3, dstPtr, 3 * sizeof(uint));
            lut.Apply(src, 3, 1, 3, dstPtr, 3 * sizeof(uint));
        }
        finally
        {
            dstHandle.Free();
        }

        Assert.Equal(1, lut.LutRebuildCount);

        lut.Gamma = 0.8;
        Assert.Equal(2, lut.LutRebuildCount);

        lut.ZebraEnabled = true;
        Assert.Equal(3, lut.LutRebuildCount);
    }

    [Fact]
    public void Apply_InvalidPreconditions_ThrowBeforeUnsafeAccess()
    {
        var lut = new FrameLutProcessor();
        byte[] src = new byte[16];
        uint[] dst = new uint[16];

        GCHandle dstHandle = GCHandle.Alloc(dst, GCHandleType.Pinned);
        try
        {
            nint validPtr = dstHandle.AddrOfPinnedObject();

            Assert.Throws<ArgumentOutOfRangeException>(() => lut.Apply(src, 0, 2, 4, validPtr, 16));
            Assert.Throws<ArgumentOutOfRangeException>(() => lut.Apply(src, 4, 0, 4, validPtr, 16));
            Assert.Throws<ArgumentOutOfRangeException>(() => lut.Apply(src, 4, 2, 3, validPtr, 16));
            Assert.Throws<ArgumentOutOfRangeException>(() => lut.Apply(src, 4, 2, 4, validPtr, 12));
            Assert.Throws<ArgumentNullException>(() => lut.Apply(src, 4, 2, 4, 0, 16));
            Assert.Throws<ArgumentException>(() => lut.Apply(src.AsSpan(0, 7), 4, 2, 4, validPtr, 16));
        }
        finally
        {
            dstHandle.Free();
        }
    }
}
