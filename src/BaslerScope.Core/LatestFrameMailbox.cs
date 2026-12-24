using System.Runtime.CompilerServices;

namespace BaslerScope.Core;

/// <summary>
/// Vue en lecture seule sur la trame détenue par le consommateur de <see cref="LatestFrameMailbox"/>.
/// Tant que le consommateur n'appelle pas à nouveau <see cref="LatestFrameMailbox.TryAcquireLatest"/>,
/// le tampon sous-jacent reste sa propriété exclusive (utile notamment pour un futur mode Freeze).
/// </summary>
public readonly ref struct LatestFrameView
{
    public ReadOnlySpan<byte> Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public long FrameNumber { get; }
    public long TimestampTicks { get; }

    internal LatestFrameView(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        long frameNumber,
        long timestampTicks)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        FrameNumber = frameNumber;
        TimestampTicks = timestampTicks;
    }
}

/// <summary>
/// Mailbox triple-buffer lock-free avec politique <c>LatestImageOnly</c> et zéro allocation par trame en régime permanent.
/// </summary>
/// <remarks>
/// <para><b>Contrat SPSC strict (Single-Producer / Single-Consumer)</b> :</para>
/// <list type="bullet">
///   <item><see cref="Publish"/> doit être appelé par un seul thread producteur (acquisition caméra).</item>
///   <item><see cref="TryAcquireLatest"/> doit être appelé par un seul thread consommateur (thread UI).</item>
/// </list>
/// Les trois slots forment en permanence une permutation de <c>{0, 1, 2}</c> entre le producteur, le consommateur
/// et le slot d'échange atomique (<c>_shared</c>). Le producteur ne peut donc jamais écraser le slot en cours de
/// lecture par le consommateur, même pendant un ralentissement UI ou un mode Freeze qui cesse d'appeler
/// <see cref="TryAcquireLatest"/>.
/// </remarks>
public sealed class LatestFrameMailbox
{
    private const int IndexMask = 0x3;
    private const int DirtyFlag = 0x4;

    private readonly FrameSlot[] _slots =
    [
        new FrameSlot(),
        new FrameSlot(),
        new FrameSlot()
    ];

    // Partitionnement initial des 3 slots : producteur = 0, consommateur = 1, échange (propre) = 2.
    private int _writeIndex = 0;
    private int _readIndex = 1;
    private int _shared = 2;
    private bool _hasReadFrame;

    private long _publishedFrames;
    private long _overwrittenFrames;

    /// <summary>Nombre total de trames publiées par le producteur.</summary>
    public long PublishedFrames => Interlocked.Read(ref _publishedFrames);

    /// <summary>Nombre de trames en attente écrasées par une trame plus récente avant lecture UI.</summary>
    public long OverwrittenFrames => Interlocked.Read(ref _overwrittenFrames);

    /// <summary>
    /// Copie la trame reçue dans le slot exclusif du producteur puis la publie en remplaçant toute trame non encore lue.
    /// À appeler exclusivement depuis l'unique thread producteur (contrat SPSC).
    /// </summary>
    public void Publish(in FrameView frame)
    {
        int width = frame.Width;
        int height = frame.Height;
        int stride = frame.Stride;
        int requiredBytes = checked(width * height);

        FrameSlot slot = _slots[_writeIndex];

        // Branche froide : réallocation uniquement au premier frame de ce slot ou si la résolution change.
        if (slot.Buffer.Length != requiredBytes)
        {
            slot.Buffer = new byte[requiredBytes];
        }

        ReadOnlySpan<byte> src = frame.Pixels;
        Span<byte> dst = slot.Buffer.AsSpan(0, requiredBytes);

        if (stride == width)
        {
            src[..requiredBytes].CopyTo(dst);
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                src.Slice(y * stride, width).CopyTo(dst.Slice(y * width, width));
            }
        }

        slot.Width = width;
        slot.Height = height;
        slot.FrameNumber = frame.FrameNumber;
        slot.TimestampTicks = frame.TimestampTicks;

        int previous = Interlocked.Exchange(ref _shared, _writeIndex | DirtyFlag);
        _writeIndex = previous & IndexMask;

        if ((previous & DirtyFlag) != 0)
        {
            Interlocked.Increment(ref _overwrittenFrames);
        }

        Interlocked.Increment(ref _publishedFrames);
    }

    /// <summary>
    /// Si une trame plus récente est disponible, échange le slot de lecture courant avec le slot d'échange
    /// et expose la trame en lecture seule sans copie supplémentaire.
    /// À appeler exclusivement depuis l'unique thread consommateur (contrat SPSC).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryAcquireLatest(out LatestFrameView frame)
    {
        if ((Volatile.Read(ref _shared) & DirtyFlag) == 0)
        {
            frame = default;
            return false;
        }

        int previous = Interlocked.Exchange(ref _shared, _readIndex);
        _readIndex = previous & IndexMask;

        if ((previous & DirtyFlag) == 0)
        {
            frame = default;
            return false;
        }

        _hasReadFrame = true;
        FrameSlot slot = _slots[_readIndex];
        frame = new LatestFrameView(
            slot.Buffer.AsSpan(0, checked(slot.Width * slot.Height)),
            slot.Width,
            slot.Height,
            slot.FrameNumber,
            slot.TimestampTicks);
        return true;
    }

    /// <summary>
    /// Retourne en lecture seule la dernière trame acquise par le consommateur sans interroger ni modifier
    /// le slot d'échange partagé (utilisé en mode Freeze, pour réappliquer la LUT ou exporter l'image courante).
    /// À appeler exclusivement depuis l'unique thread consommateur (contrat SPSC).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetCurrent(out LatestFrameView frame)
    {
        if (!_hasReadFrame)
        {
            frame = default;
            return false;
        }

        FrameSlot slot = _slots[_readIndex];
        frame = new LatestFrameView(
            slot.Buffer.AsSpan(0, checked(slot.Width * slot.Height)),
            slot.Width,
            slot.Height,
            slot.FrameNumber,
            slot.TimestampTicks);
        return true;
    }

    private sealed class FrameSlot
    {
        public byte[] Buffer = [];
        public int Width;
        public int Height;
        public long FrameNumber;
        public long TimestampTicks;
    }
}
