using System.Runtime.InteropServices;

namespace Rigvet.Core.Benchmark;

/// <summary>
/// A pinned byte buffer whose start address is a multiple of <see cref="Alignment"/>, as unbuffered I/O requires. Lives on
/// the pinned object heap, so its address never changes; no unsafe code needed.
/// </summary>
public sealed class AlignedBuffer
{
    private readonly byte[] _array;
    private readonly int _offset;

    public AlignedBuffer(int length, int alignment)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        if (alignment <= 0 || (alignment & (alignment - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(alignment), "Alignment must be a power of two.");
        }

        _array = GC.AllocateUninitializedArray<byte>(length + alignment, pinned: true);
        var address = (long)Marshal.UnsafeAddrOfPinnedArrayElement(_array, 0);
        _offset = (int)((alignment - (address & (alignment - 1))) & (alignment - 1));
        Length = length;
        Alignment = alignment;
    }

    public int Length { get; }
    public int Alignment { get; }

    public Memory<byte> Memory => _array.AsMemory(_offset, Length);

    /// <summary>A slice; <paramref name="start"/> must be a multiple of <see cref="Alignment"/> to stay aligned.</summary>
    public Memory<byte> Slice(int start, int length) => Memory.Slice(start, length);

    /// <summary>Address of the first byte (for tests).</summary>
    internal long Address => (long)Marshal.UnsafeAddrOfPinnedArrayElement(_array, _offset);
}
