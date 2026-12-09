using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>
/// A throwaway VHDX attached as a real disk, the only kind of disk destructive code may be tested against
/// (see tests/disk-sandbox/README.md). Needs administrator rights and <c>RIGVET_DISK_SANDBOX=1</c>; tests call
/// <see cref="RequireSandbox"/> first, which skips them otherwise. Disposing detaches and deletes the file.
/// </summary>
/// <summary>See <see cref="VirtualDisk.ReadLayout"/>.</summary>
internal sealed record DiskLayout(long PartitionOffset, byte[] Bytes)
{
    /// <summary>Fails with the first differing offset and where it lies, so a real write is easy to tell from noise.</summary>
    public void AssertUnchanged(DiskLayout after)
    {
        Assert.Equal(PartitionOffset, after.PartitionOffset);
        var length = Math.Min(Bytes.Length, after.Bytes.Length);
        for (var i = 0; i < length; i++)
        {
            if (Bytes[i] != after.Bytes[i])
            {
                var where = i < 512 ? "MBR" : i < PartitionOffset ? "partition table area / gap" : "partition boot area";
                Assert.Fail($"Disk changed at offset {i} ({where}; first partition at {PartitionOffset}): {Bytes[i]} -> {after.Bytes[i]}.");
            }
        }

        Assert.Equal(Bytes.Length, after.Bytes.Length);
    }
}

internal sealed partial class VirtualDisk : IDisposable
{
    public const string EnvVar = "RIGVET_DISK_SANDBOX";

    private VirtualDisk(string path, int number, long sizeBytes)
    {
        Path = path;
        Number = number;
        SizeBytes = sizeBytes;
    }

    /// <summary>The .vhdx file.</summary>
    public string Path { get; }

    /// <summary>Windows disk number while attached (\\.\PhysicalDrive{Number}).</summary>
    public int Number { get; }

    public long SizeBytes { get; }

    public static bool IsAvailable =>
        Environment.GetEnvironmentVariable(EnvVar) == "1" && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Skips the calling test unless the sandbox can run (elevated, opted in).</summary>
    public static void RequireSandbox() =>
        Assert.SkipUnless(IsAvailable, $"Disk sandbox off: run elevated with {EnvVar}=1 (CI does).");

    /// <summary>Creates and attaches a VHDX of <paramref name="sizeMb"/> MiB.</summary>
    /// <param name="fileSystem">If set ("fat32", "exfat", "ntfs"), the disk gets an MBR partition with that file system and a drive letter;
    /// otherwise it stays raw and uninitialized.</param>
    public static VirtualDisk Create(int sizeMb = 256, string? fileSystem = null, string label = "SANDBOX")
    {
        RequireSandbox();
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rigvet-disk-sandbox");
        Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, $"sandbox-{Guid.NewGuid():N}.vhdx");

        var script = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"create vdisk file=\"{path}\" maximum={sizeMb} type=expandable")
            .AppendLine(CultureInfo.InvariantCulture, $"select vdisk file=\"{path}\"")
            .AppendLine("attach vdisk");
        if (fileSystem is not null)
        {
            script.AppendLine("convert mbr")
                .AppendLine("create partition primary")
                .AppendLine(CultureInfo.InvariantCulture, $"format quick fs={fileSystem} label=\"{label}\"");
        }

        script.AppendLine("detail vdisk");
        string output;
        try
        {
            output = DiskPart(script.ToString());
        }
        catch (InvalidOperationException)
        {
            TryDetach(path);
            throw;
        }

        var m = DiskNumberRegex().Match(output);
        if (!m.Success)
        {
            TryDetach(path);
            throw new InvalidOperationException("diskpart did not report a disk number:\n" + output);
        }

        if (fileSystem is not null)
        {
            TryAssignLetter(path);
        }

        return new VirtualDisk(path, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), sizeMb * 1024L * 1024);
    }

    /// <summary>Reads the first <paramref name="count"/> bytes of the attached disk (to verify a flash or a format).</summary>
    public byte[] ReadStart(int count)
    {
        using var fs = new FileStream($@"\\.\PhysicalDrive{Number}", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[(count + 511) / 512 * 512];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = fs.Read(buffer, read, buffer.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return buffer[..Math.Min(count, read)];
    }

    /// <summary>
    /// The layout a format rewrites before anything else: everything in front of the first partition (MBR or protective
    /// MBR, GPT header and entries, the gap) plus the first 8 KiB of that partition (boot sector and its backup area).
    /// The rest of a mounted volume is left out on purpose: Windows writes there on its own (journal, metadata) at any
    /// time, which made byte-for-byte checks of the whole first MiB flaky. Any real format still changes this region.
    /// </summary>
    public DiskLayout ReadLayout()
    {
        var mbr = ReadStart(512);
        // First MBR partition entry at 0x1BE; its start LBA is the little-endian uint32 at +8. 0 = no partition.
        var lba = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(0x1BE + 8, 4));
        var partitionOffset = lba == 0 ? 1024L * 1024 : lba * 512L;
        var length = (int)Math.Min(partitionOffset + 8192, 4L * 1024 * 1024);
        return new DiskLayout(partitionOffset, ReadStart(length));
    }

    /// <summary>Reads <paramref name="count"/> bytes at a sector-aligned <paramref name="offset"/>.</summary>
    public byte[] ReadAt(long offset, int count)
    {
        using var fs = new FileStream($@"\\.\PhysicalDrive{Number}", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        fs.Position = offset;
        var buffer = new byte[(count + 511) / 512 * 512];
        fs.ReadExactly(buffer);
        return buffer[..count];
    }

    /// <summary>Writes a sector-aligned pattern to a raw (unpartitioned) sandbox disk, to see later whether it was overwritten.</summary>
    public void WriteAt(long offset, byte[] data)
    {
        using var fs = new FileStream($@"\\.\PhysicalDrive{Number}", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        fs.Position = offset;
        fs.Write(data);
    }

    public void Dispose()
    {
        TryDetach(Path);
        try
        {
            File.Delete(Path);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// A drive letter is a convenience (tests find volumes by GUID path or disk number), so assigning one is best-effort.
    /// Windows may auto-mount the new volume at the same moment, and VDS then reports "the specified drive letter is not
    /// free"; retry a few times, then go on without one.
    /// </summary>
    private static void TryAssignLetter(string path)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                DiskPart($"select vdisk file=\"{path}\"\r\nselect partition 1\r\nassign\r\n");
                return;
            }
            catch (InvalidOperationException)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static void TryDetach(string path)
    {
        try
        {
            DiskPart($"select vdisk file=\"{path}\"\r\ndetach vdisk\r\n");
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>diskpart runs one at a time: parallel tests otherwise race for drive letters and VDS locks.</summary>
    private static readonly Lock DiskPartGate = new();

    private static string DiskPart(string script)
    {
        lock (DiskPartGate)
        {
            return DiskPartCore(script);
        }
    }

    private static string DiskPartCore(string script)
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"rigvet-diskpart-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, script);
        try
        {
            var psi = new ProcessStartInfo("diskpart.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add(file);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("diskpart did not start.");
            var stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(120_000);
            return p.ExitCode == 0 ? stdout : throw new InvalidOperationException($"diskpart exit {p.ExitCode}:\n{stdout}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    // English: "Associated disk#: 3". diskpart on CI runners is English; localized systems print other words but the same "#: N".
    [GeneratedRegex(@"#\s*:\s*(\d+)")]
    private static partial Regex DiskNumberRegex();
}
