using System.ComponentModel;
using System.Globalization;
using System.Resources;
using SmartFormat;
using SmartFormat.Extensions;

namespace Rigvet.App.Localization;

/// <summary>
/// Live-switchable UI strings from <c>Localization/Strings{,.de,.ru}.resx</c>.
/// Switching language sets the thread and default cultures, so numbers and dates format per locale,
/// and pushes new text to every <see cref="TrExtension"/> binding without a restart.
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    /// <summary>Manifest name of the neutral (English) resources: RootNamespace + folder + file name.</summary>
    internal const string ResourceBaseName = "Rigvet.App.Localization.Strings";

    public static readonly IReadOnlyList<string> SupportedLanguages = ["en", "de", "ru"];

    private static readonly CultureInfo OsCulture = CultureInfo.CurrentCulture;

    private readonly ResourceManager _resources = new(ResourceBaseName, typeof(Localizer).Assembly);
    private readonly SmartFormatter _formatter;
    private readonly List<Subscription> _subscriptions = [];
    private int _addsSincePrune;

    public static Localizer Instance { get; } = new();

    private Localizer()
    {
        // Only the extensions we need: no reflection-based sources, so this stays trim-friendly.
        _formatter = new SmartFormatter();
        _formatter.AddExtensions(new DefaultSource());
        _formatter.AddExtensions(new PluralLocalizationFormatter(), new DefaultFormatter());
        Culture = CultureFor("en");
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed and all <see cref="TrExtension"/> targets were updated.</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>Culture used for strings and for number/date formatting.</summary>
    public CultureInfo Culture { get; private set; }

    /// <summary>"en", "de" or "ru".</summary>
    public string Language { get; private set; } = "en";

    /// <summary>The localized string for <paramref name="key"/>; falls back to English, then to the key in brackets.</summary>
    public string this[string key] =>
        _resources.GetString(key, Culture) ?? $"[{key}]";

    /// <summary>Formats a localized pattern with SmartFormat (plural-aware, e.g. <c>{0:plural:file|files}</c>) in the current culture.</summary>
    public string Format(string key, params object?[] args) => FormatPattern(this[key], args);

    public string FormatPattern(string pattern, params object?[] args)
    {
        try
        {
            return _formatter.Format(Culture, pattern, args);
        }
        catch (Exception ex) when (ex is FormatException or SmartFormat.Core.Formatting.FormattingException or SmartFormat.Core.Parsing.ParsingErrors)
        {
            return pattern;
        }
    }

    public void SetLanguage(string language)
    {
        language = language?.ToLowerInvariant() switch
        {
            "de" => "de",
            "ru" => "ru",
            _ => "en",
        };

        var culture = CultureFor(language);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        if (language == Language && Equals(culture, Culture))
        {
            return;
        }

        Language = language;
        Culture = culture;

        Push();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The OS regional culture when it matches the chosen language (keeps e.g. de-AT or en-GB formats),
    /// otherwise a sensible default for the language.
    /// </summary>
    private static CultureInfo CultureFor(string language)
    {
        if (OsCulture.TwoLetterISOLanguageName == language && !OsCulture.IsNeutralCulture)
        {
            return OsCulture;
        }

        return CultureInfo.GetCultureInfo(language switch
        {
            "de" => "de-DE",
            "ru" => "ru-RU",
            _ => "en-US",
        });
    }

    /// <summary>
    /// An observable of the string for <paramref name="key"/> that emits again whenever the language changes.
    /// Subscribers are held weakly, so released pages are not kept alive by the localizer.
    /// </summary>
    public IObservable<string> Observe(string key) => new KeyObservable(this, key);

    private void Push()
    {
        for (var i = _subscriptions.Count - 1; i >= 0; i--)
        {
            var sub = _subscriptions[i];
            if (sub.Observer.TryGetTarget(out var observer))
            {
                observer.OnNext(this[sub.Key]);
            }
            else
            {
                _subscriptions.RemoveAt(i);
            }
        }
    }

    private void Add(Subscription subscription)
    {
        _subscriptions.Add(subscription);
        if (++_addsSincePrune >= 256)
        {
            _addsSincePrune = 0;
            _subscriptions.RemoveAll(s => !s.Observer.TryGetTarget(out _));
        }
    }

    /// <summary>Number of live <see cref="Observe"/> subscriptions (for tests).</summary>
    internal int LiveSubscriptionCount => _subscriptions.Count(s => s.Observer.TryGetTarget(out _));

    private sealed class Subscription(string key, IObserver<string> observer) : IDisposable
    {
        public string Key { get; } = key;
        public WeakReference<IObserver<string>> Observer { get; } = new(observer);
        public Localizer? Owner { get; set; }

        public void Dispose()
        {
            Owner?._subscriptions.Remove(this);
            Owner = null;
        }
    }

    private sealed class KeyObservable(Localizer owner, string key) : IObservable<string>
    {
        public IDisposable Subscribe(IObserver<string> observer)
        {
            var sub = new Subscription(key, observer) { Owner = owner };
            owner.Add(sub);
            observer.OnNext(owner[key]);
            return sub;
        }
    }
}
