namespace Rigvet.Core.Crashes;

/// <summary>Names and short plain-language explanations (English) of common Windows bug check (blue screen) codes.</summary>
public static class BugCheckCodes
{
    public sealed record Info(string Name, string Explanation);

    private static readonly Dictionary<uint, Info> Known = new()
    {
        [0x0A] = new("IRQL_NOT_LESS_OR_EQUAL", "A driver accessed memory it shouldn't have. Usually a faulty or outdated driver, sometimes bad RAM."),
        [0x19] = new("BAD_POOL_HEADER", "Kernel memory bookkeeping was corrupted, usually by a driver; sometimes faulty RAM."),
        [0x1A] = new("MEMORY_MANAGEMENT", "A memory management error. Often faulty RAM (run a memory test), sometimes a driver."),
        [0x1E] = new("KMODE_EXCEPTION_NOT_HANDLED", "A kernel-mode program (usually a driver) caused an error it didn't handle."),
        [0x3B] = new("SYSTEM_SERVICE_EXCEPTION", "An error while running system code, often caused by a graphics or antivirus driver."),
        [0x50] = new("PAGE_FAULT_IN_NONPAGED_AREA", "Invalid memory was referenced. A driver, antivirus software or faulty RAM is the usual cause."),
        [0x7E] = new("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "A system thread hit an error it didn't handle, usually in a driver."),
        [0x9C] = new("MACHINE_CHECK_EXCEPTION", "The processor reported a fatal hardware error (CPU, power or overheating)."),
        [0x9F] = new("DRIVER_POWER_STATE_FAILURE", "A driver didn't handle sleep, wake or power changes correctly. Update chipset, graphics, Wi-Fi and USB drivers."),
        [0xC2] = new("BAD_POOL_CALLER", "A driver made an invalid kernel memory request."),
        [0xD1] = new("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "A driver accessed invalid memory. Often a network, storage or graphics driver."),
        [0xEF] = new("CRITICAL_PROCESS_DIED", "A critical Windows process stopped. Possible system file corruption or a failing disk."),
        [0x124] = new("WHEA_UNCORRECTABLE_ERROR", "The hardware reported a fatal error (CPU, memory, power or overheating; also overclocking)."),
        [0x133] = new("DPC_WATCHDOG_VIOLATION", "A driver or device took too long to respond. Often a storage (SSD firmware) or graphics driver."),
        [0x139] = new("KERNEL_SECURITY_CHECK_FAILURE", "Windows detected corrupted kernel data, usually from an incompatible or faulty driver."),
        [0x7F] = new("UNEXPECTED_KERNEL_MODE_TRAP", "The processor raised an error the kernel couldn't handle, often hardware or overclocking."),
        [0x154] = new("UNEXPECTED_STORE_EXCEPTION", "Error in the memory store (compression); often a failing disk or RAM."),
    };

    /// <summary>All known codes (for tests and translations).</summary>
    public static IReadOnlyCollection<uint> Codes => Known.Keys;

    public static Info? Lookup(uint code) => Known.GetValueOrDefault(code);

    /// <summary>Hex form used in the UI and in resource keys, e.g. <c>0x9F</c>.</summary>
    public static string Format(uint code) => "0x" + code.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
}
