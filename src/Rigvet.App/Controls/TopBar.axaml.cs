using Avalonia.Controls;

namespace Rigvet.App.Controls;

/// <summary>Slim header above the page: tagline left, language and theme switches right. Pages are in <see cref="SideNav"/>.</summary>
public sealed partial class TopBar : UserControl
{
    public TopBar() => InitializeComponent();
}
