using Avalonia;
using Avalonia.Data;
using Avalonia.Markup.Xaml;

namespace Rigvet.App.Localization;

/// <summary>
/// <c>{l:Tr Key}</c>: a localized string that updates live when the language changes.
/// Returns an observable-backed binding, so it works the same with compiled bindings and needs no reflection.
/// </summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key) => Key = key;

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        Localizer.Instance.Observe(Key).ToBinding();
}
