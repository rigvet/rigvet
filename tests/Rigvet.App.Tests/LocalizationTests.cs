using System.Collections;
using System.Globalization;
using System.Resources;
using Avalonia.Controls;
using Rigvet.App.Localization;
using Xunit;

// The localizer and theme are process-wide; run tests one at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Rigvet.App.Tests;

public sealed class LocalizationTests
{
    private static readonly ResourceManager Resources = new(Localizer.ResourceBaseName, typeof(Localizer).Assembly);

    private static HashSet<string> KeysFor(CultureInfo culture)
    {
        var set = Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}'.");
        return set.Cast<DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
    }

    [Theory]
    [InlineData("de")]
    [InlineData("ru")]
    public void Satellite_has_every_neutral_key(string language)
    {
        var neutral = KeysFor(CultureInfo.InvariantCulture);
        Assert.NotEmpty(neutral);
        var translated = KeysFor(CultureInfo.GetCultureInfo(language));
        Assert.Empty(neutral.Except(translated));
    }

    [Fact]
    public void Russian_plurals_use_three_forms()
    {
        Ui.Run(() =>
        {
            var l = Localizer.Instance;
            try
            {
                l.SetLanguage("ru");
                Assert.Equal("1 диск", l.Format("Storage_DiskCount", 1));
                Assert.Equal("2 диска", l.Format("Storage_DiskCount", 2));
                Assert.Equal("5 дисков", l.Format("Storage_DiskCount", 5));
                Assert.Equal("21 диск", l.Format("Storage_DiskCount", 21));

                l.SetLanguage("de");
                Assert.Equal("1 Modul", l.Format("Memory_ModulesFormat", 1));
                Assert.Equal("2 Module", l.Format("Memory_ModulesFormat", 2));

                l.SetLanguage("en");
                Assert.Equal("1 disk", l.Format("Storage_DiskCount", 1));
                Assert.Equal("3 disks", l.Format("Storage_DiskCount", 3));
            }
            finally
            {
                l.SetLanguage("en");
            }
        });
    }

    [Theory]
    [InlineData("en", "1.5 GB")]
    [InlineData("de", "1,5 GB")]
    [InlineData("ru", "1,5 ГБ")]
    public void Byte_sizes_follow_language(string language, string expected)
    {
        Ui.Run(() =>
        {
            try
            {
                Localizer.Instance.SetLanguage(language);
                Assert.Equal(expected, Fmt.Bytes(1_610_612_736));
                Assert.Equal(language, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            }
            finally
            {
                Localizer.Instance.SetLanguage("en");
            }
        });
    }

    [Fact]
    public void Tr_binding_updates_live_and_does_not_keep_controls_alive()
    {
        Ui.Run(() =>
        {
            var l = Localizer.Instance;
            l.SetLanguage("en");

            var block = new TextBlock();
            block.Bind(TextBlock.TextProperty, new TrExtension("Nav_Storage").ProvideValue(null!) as Avalonia.Data.BindingBase
                ?? throw new InvalidOperationException());
            Assert.Equal("Storage", block.Text);

            l.SetLanguage("de");
            Assert.Equal("Speicher", block.Text);

            // Force a GC: the still-referenced control keeps its subscription alive and keeps updating.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            l.SetLanguage("ru");
            Assert.Equal("Накопители", block.Text);

            var weak = CreateUnreferencedBlock();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(weak.TryGetTarget(out _), "Localizer must not keep released controls alive.");

            l.SetLanguage("en");
            GC.KeepAlive(block);
        });
    }

    private static WeakReference<TextBlock> CreateUnreferencedBlock()
    {
        var b = new TextBlock();
        b.Bind(TextBlock.TextProperty, (Avalonia.Data.BindingBase)new TrExtension("Nav_Dashboard").ProvideValue(null!));
        return new WeakReference<TextBlock>(b);
    }

    [Fact]
    public void Usb_speeds_are_formatted()
    {
        Ui.Run(() =>
        {
            Localizer.Instance.SetLanguage("en");
            Assert.Equal("480 Mb/s", Fmt.UsbSpeed(Core.Models.UsbSpeed.High));
            Assert.Equal("10 Gb/s", Fmt.UsbSpeed(Core.Models.UsbSpeed.SuperPlus));
        });
    }
}
