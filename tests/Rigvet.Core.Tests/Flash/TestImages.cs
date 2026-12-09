using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Rigvet.Core.Tests.Flash;

/// <summary>Tiny synthetic images built in memory (no fixture files needed).</summary>
internal static class TestImages
{
    /// <summary>Pseudo-random bytes (fixed seed) with optional MBR / GPT / ISO 9660 markers.</summary>
    public static byte[] Make(int size, bool mbr = false, bool gpt = false, bool iso = false, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        if (size >= 512)
        {
            data[510] = 0;
            data[511] = 0;
            data.AsSpan(446, 64).Clear();
        }

        if (size >= 520)
        {
            data.AsSpan(512, 8).Clear();
        }

        if (size >= 0x8006)
        {
            data.AsSpan(0x8001, 5).Clear();
        }

        if (mbr || gpt)
        {
            data[510] = 0x55;
            data[511] = 0xAA;
            data[446] = 0x80;
            data[446 + 4] = gpt ? (byte)0xEE : (byte)0x0C;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(446 + 12), 2048);
        }

        if (gpt)
        {
            Encoding.ASCII.GetBytes("EFI PART").CopyTo(data, 512);
        }

        if (iso)
        {
            data[0x8000] = 1;
            Encoding.ASCII.GetBytes("CD001").CopyTo(data, 0x8001);
        }

        return data;
    }

    public static byte[] Gzip(byte[] content)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write(content);
        }

        return ms.ToArray();
    }

    public static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var s = e.Open();
                s.Write(content);
            }
        }

        return ms.ToArray();
    }
}
