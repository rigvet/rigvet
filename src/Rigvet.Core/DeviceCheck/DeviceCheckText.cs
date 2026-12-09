using System.Globalization;

namespace Rigvet.Core.DeviceCheck;

/// <summary>
/// English names and explanation templates of every check (used in the export). The app has the same keys in its resources as
/// <c>Check_N_&lt;Id&gt;</c> and <c>Check_R_&lt;ReasonKey&gt;</c>; a test keeps them in sync. Templates use {0}, {1} placeholders.
/// </summary>
public static class DeviceCheckText
{
    public static IReadOnlyDictionary<string, string> Names { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Model"] = "Manufacturer and model",
        ["SerialNumber"] = "Serial number",
        ["Firmware"] = "BIOS / UEFI firmware",
        ["Os"] = "Windows edition",
        ["Activation"] = "Windows activation",
        ["SpecsCpu"] = "Processor",
        ["SpecsMemory"] = "Memory",
        ["SpecsGpu"] = "Graphics",
        ["SpecsStorage"] = "Storage",
        ["SpecsDisplay"] = "Display",
        ["Tpm"] = "TPM",
        ["SecureBoot"] = "Secure Boot",
        ["BatteryWear"] = "Battery capacity",
        ["BatteryCycles"] = "Charge cycles",
        ["BatteryTrend"] = "Capacity history",
        ["BatteryPower"] = "Charge and power source",
        ["DiskHealth"] = "Drive health (SMART)",
        ["DiskWear"] = "Drive wear",
        ["DiskUsage"] = "Drive usage",
        ["DiskTemperature"] = "Drive temperature",
        ["FreeSpace"] = "Free space on the Windows drive",
        ["DiskSpeed"] = "Drive speed (sequential)",
        ["DiskSpeedRandom"] = "Drive speed (small random)",
        ["CpuClock"] = "Clock under load",
        ["CpuTemperature"] = "Temperature under load",
        ["MemorySize"] = "Memory size",
        ["MemoryChannels"] = "Memory modules and channels",
        ["MemorySpeed"] = "Memory speed",
        ["Gpu"] = "Graphics adapter",
        ["Display"] = "Display",
        ["Wifi"] = "Wi-Fi",
        ["Usb"] = "USB",
        ["BlueScreens"] = "Blue screens",
        ["Shutdowns"] = "Unexpected shutdowns",
        ["AppCrashes"] = "App crashes",
        ["Startup"] = "Startup programs",
        ["DeadPixels"] = "Dead pixels",
        ["Keyboard"] = "Keyboard",
        ["Speakers"] = "Speakers",
        ["Touchpad"] = "Touchpad and buttons",
        ["Webcam"] = "Webcam",
        ["Microphone"] = "Microphone",
    };

    public static IReadOnlyDictionary<string, string> Reasons { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Generic
        ["NeedsAdmin"] = "Windows only gives this to administrators. Restart Rigvet as administrator to include it.",
        ["NotReported"] = "Not reported on this device.",
        ["ProbeFailed"] = "Could not be read: {0}",

        // Overview
        ["ModelInfo"] = "As the firmware reports it. Compare it with the listing.",
        ["SerialInfo"] = "Should match the sticker on the device and the maker's warranty lookup.",
        ["SerialMissing"] = "The firmware reports no real serial number. Common on self-built PCs, unusual for a branded laptop.",
        ["FirmwareInfo"] = "Released {0}. The maker's support page may have a newer version.",
        ["OsInfo"] = "The installed edition and version.",
        ["ActivationOk"] = "Windows is activated.",
        ["ActivationNone"] = "Windows is not activated. Ask the seller for a valid license.",
        ["ActivationGrace"] = "Windows runs in a grace period and must be activated soon.",
        ["SpecsInfo"] = "Compare with the listing.",

        // Security
        ["TpmOk"] = "TPM {0} is present, as Windows 11 requires.",
        ["TpmOld"] = "Only TPM {0} was found. Windows 11 requires TPM 2.0.",
        ["TpmNone"] = "No TPM found, or it is turned off in the firmware settings. Windows 11 requires TPM 2.0.",
        ["SecureBootOn"] = "Secure Boot is on: only signed boot loaders can start.",
        ["SecureBootOff"] = "Secure Boot is off. It can be turned on in the UEFI settings.",
        ["LegacyBios"] = "The PC starts in legacy BIOS mode, so Secure Boot is not available. Windows 11 requires UEFI.",

        // Battery
        ["NoBattery"] = "No battery found. Normal for a desktop; on a laptop the battery is missing or not detected.",
        ["BatteryWearGood"] = "The battery holds {0} % of its design capacity. Above 80 % is normal wear.",
        ["BatteryWearFair"] = "The battery holds only {0} % of its design capacity. Expect clearly shorter runtime than new.",
        ["BatteryWearPoor"] = "The battery holds only {0} % of its design capacity. Plan for a replacement.",
        ["CyclesLow"] = "Charge cycles so far: {0}. Most laptop batteries are rated for 300 to 1000.",
        ["CyclesHigh"] = "Charge cycles so far: {0}. The battery has been used a lot.",
        ["CyclesVeryHigh"] = "Charge cycles so far: {0}. That is beyond the rated life of most laptop batteries.",
        ["TrendInfo"] = "Capacity went from {0} % to {1} % of design over {2} days.",
        ["TrendFast"] = "Capacity went from {0} % to {1} % of design over {2} days, faster than normal wear.",
        ["TrendNoData"] = "Windows has too little battery history on this device for a trend.",
        ["PowerInfo"] = "Unplug the charger briefly to check that the laptop keeps running on battery.",

        // Storage
        ["DiskHealthy"] = "The drive reports no health problems.",
        ["DiskErrors"] = "Reallocated, pending or media errors reported: {0}. A few can be harmless; a growing number means wear.",
        ["DiskWarning"] = "The drive reports a health warning. Back up the data.",
        ["DiskFailing"] = "The drive reports that it is failing. Back up the data and replace it.",
        ["DiskAdapter"] = "Health is not available through this USB adapter or enclosure.",
        ["DiskHealthUnknown"] = "The drive did not report a health status.",
        ["WearLow"] = "{0} % of the rated write endurance is used.",
        ["WearMid"] = "{0} % of the rated write endurance is used: the drive has been written a lot.",
        ["WearHigh"] = "{0} % of the rated write endurance is used: near the end of its rated life.",
        ["UsageInfo"] = "Shows how much the drive has been used. A new device should show very few hours.",
        ["TempNormal"] = "{0} °C, normal for a drive.",
        ["TempWarm"] = "{0} °C is warm for a drive. Check the cooling.",
        ["TempHot"] = "{0} °C is hot for a drive; it may slow down to protect itself.",
        ["SpaceOk"] = "{0} % free.",
        ["SpaceLow"] = "Only {0} % free. Windows needs room for updates.",
        ["SpeedGood"] = "{0} MB/s read is typical for a {1} drive (rough guide).",
        ["SpeedSlow"] = "{0} MB/s read is slower than typical for a {1} drive (rough guide): a budget model, a slow link or heat.",
        ["SpeedVerySlow"] = "{0} MB/s read is far below a typical {1} drive (rough guide). Check the drive and its connection.",
        ["SpeedInfo"] = "{0} MB/s read. No typical value is known for this kind of drive.",
        ["RandomInfo"] = "Small random reads make the system feel quick. SSDs reach roughly 30 to 90 MB/s here, hard drives about 1 MB/s.",
        ["SpeedFailed"] = "The speed test could not run: {0}",

        // Processor
        ["ClockGood"] = "With all cores busy the CPU ran at {0} % of its base clock on average.",
        ["ClockThrottled"] = "With all cores busy the CPU ran at only {0} % of its base clock on average: it slows down from heat or power limits.",
        ["ClockHeavy"] = "With all cores busy the CPU ran at only {0} % of its base clock on average: strong throttling. Check the cooling and the power plan.",
        ["ClockUnknown"] = "Windows did not report the CPU clock during the test.",
        ["LoadTempOk"] = "Hottest reading under load: {0} °C.",
        ["LoadTempWarm"] = "{0} °C under load is close to where laptops start to throttle.",
        ["LoadTempHot"] = "{0} °C under load: the cooling is struggling. Check the fans and vents.",
        ["TempUnavailable"] = "Windows exposes no temperature sensor on this PC.",
        ["LoadSkippedBattery"] = "Skipped: running on battery below 20 %. Connect the charger and run the thorough check again.",

        // Memory
        ["RamOk"] = "{0} GB of memory.",
        ["RamSmall"] = "{0} GB of memory is tight for Windows 11 with a browser and office apps; 16 GB is comfortable.",
        ["DualChannel"] = "Modules installed: {0}. Most likely dual-channel (a guess from the slots, not measured).",
        ["SingleChannelFreeSlot"] = "One module and a free slot: single-channel, which slows integrated graphics. A second module can be added.",
        ["SingleModule"] = "One module reported. Soldered memory can show up as one module, so the channel mode can't be told from here.",
        ["RamSpeed"] = "Running at {0} MT/s.",
        ["RamBelowRated"] = "Running at {0} MT/s, below the rated {1} MT/s. The processor or a mixed pair of modules can limit it.",

        // Graphics, displays, connectivity
        ["GpuInfo"] = "No display driver resets in the last 30 days.",
        ["GpuResets"] = "Display driver resets in the last 30 days: {0}. Frequent resets point to driver or hardware problems.",
        ["DisplayInfo"] = "Use the dead-pixel test below to look for stuck or dead pixels.",
        ["WifiInfo"] = "Wi-Fi adapter found. The Wi-Fi standard is shown while connected.",
        ["NoWifi"] = "No Wi-Fi adapter found, or it is turned off.",
        ["UsbInfo"] = "Plug a USB stick into each port to check that it works.",
        ["UsbSlowLink"] = "USB devices running slower than they support: {0}. Check the cable or try another port.",

        // Stability
        ["NoBlueScreens"] = "No blue screens in the last {0} days.",
        ["SomeBlueScreens"] = "Blue screens in the last {0} days: {1}. Ask the seller about them.",
        ["ManyBlueScreens"] = "Blue screens in the last {0} days: {1}. The system is unstable.",
        ["NoShutdowns"] = "No unexpected shutdowns in the last {0} days.",
        ["SomeShutdowns"] = "Unexpected shutdowns in the last {0} days: {1} (power loss, hard reset or hang).",
        ["AppCrashesInfo"] = "App crashes or hangs in the last {0} days: {1}.",
        ["StartupOk"] = "Programs that start with Windows: {0}.",
        ["StartupHeavy"] = "Programs that start with Windows: {0}. Many of them slow down the start.",

        // Interactive
        ["ManualPass"] = "You marked this as working.",
        ["ManualFail"] = "You marked this as not working.",
        ["ManualSkipped"] = "Not checked.",
        ["CheckWebcam"] = "Check by hand: open the Camera app and look at the picture.",
        ["CheckMicrophone"] = "Check by hand: record a short clip with the Sound Recorder app and play it back.",
    };

    public static string Name(string id) => Names.TryGetValue(id, out var name) ? name : id;

    /// <summary>The English explanation for a reason key (invariant culture).</summary>
    public static string Explain(string reasonKey, IReadOnlyList<object> args)
    {
        if (!Reasons.TryGetValue(reasonKey, out var template))
        {
            return reasonKey;
        }

        return args.Count == 0 ? template : string.Format(CultureInfo.InvariantCulture, template, [.. args]);
    }
}
