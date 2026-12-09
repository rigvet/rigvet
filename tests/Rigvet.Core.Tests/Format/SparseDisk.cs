using Rigvet.Core.Format;

namespace Rigvet.Core.Tests.Format;

/// <summary>An in-memory disk that stores only non-zero sectors, so a plan for a 2 TB disk can be applied and read back.</summary>
internal sealed class SparseDisk(long sizeBytes, int sectorSize)
{
    private readonly Dictionary<long, byte[]> _sectors = [];

    public long SizeBytes { get; } = sizeBytes;
    public int SectorSize { get; } = sectorSize;
    public long BytesWritten { get; private set; }

    public void Apply(FormatPlan plan)
    {
        foreach (var op in plan.Operations)
        {
            Assert.Equal(0, op.Offset % SectorSize);
            Assert.Equal(0, op.Length % SectorSize);
            Assert.True(op.Offset >= 0 && op.Offset + op.Length <= SizeBytes, $"{op.Description} is outside the disk");
            BytesWritten += op.Length;
            var first = op.Offset / SectorSize;
            var last = first + (op.Length / SectorSize);
            if (op.Kind == DiskOpKind.Zero)
            {
                foreach (var key in _sectors.Keys.Where(k => k >= first && k < last).ToList())
                {
                    _sectors.Remove(key);
                }

                continue;
            }

            for (var s = first; s < last; s++)
            {
                var chunk = op.Data.AsSpan((int)((s - first) * SectorSize), SectorSize).ToArray();
                if (chunk.All(b => b == 0))
                {
                    _sectors.Remove(s);
                }
                else
                {
                    _sectors[s] = chunk;
                }
            }
        }
    }

    /// <summary>Fills a few sectors with junk, like an old file system would.</summary>
    public void Scribble(long offset, int sectors)
    {
        for (var i = 0; i < sectors; i++)
        {
            var junk = new byte[SectorSize];
            Array.Fill(junk, (byte)0xA5);
            _sectors[(offset / SectorSize) + i] = junk;
        }
    }

    public byte[] ReadSector(long lba) => _sectors.TryGetValue(lba, out var s) ? (byte[])s.Clone() : new byte[SectorSize];

    public byte[] Read(long offset, int length)
    {
        var buffer = new byte[length];
        for (var done = 0; done < length;)
        {
            var lba = (offset + done) / SectorSize;
            var within = (int)((offset + done) % SectorSize);
            var n = Math.Min(SectorSize - within, length - done);
            ReadSector(lba).AsSpan(within, n).CopyTo(buffer.AsSpan(done));
            done += n;
        }

        return buffer;
    }

    public IEnumerable<long> NonZeroSectors => _sectors.Keys;
}
