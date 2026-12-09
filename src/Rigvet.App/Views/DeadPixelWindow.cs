using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Rigvet.App.Views;

/// <summary>
/// Full-screen solid colours for spotting dead or stuck pixels. A click or any key shows the next colour; Esc (or the end of the
/// list) closes it. The colours are the test itself, not theme colours.
/// </summary>
public sealed class DeadPixelWindow : Window
{
    /// <summary>Black shows stuck (lit) pixels, white and the primaries show dead or stuck sub-pixels.</summary>
    internal static readonly IReadOnlyList<Color> TestColors = [Colors.Black, Colors.White, Colors.Red, Colors.Lime, Colors.Blue, Colors.Gray];

    private int _index;

    public DeadPixelWindow()
    {
        Title = "Rigvet";
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        WindowState = WindowState.FullScreen;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = new Cursor(StandardCursorType.None);
        Background = new SolidColorBrush(TestColors[0]);
        PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Next();
        };
        KeyDown += (_, e) =>
        {
            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                Close();
            }
            else
            {
                Next();
            }
        };
    }

    internal int ColorIndex => _index;

    internal void Next()
    {
        _index++;
        if (_index >= TestColors.Count)
        {
            Close();
            return;
        }

        Background = new SolidColorBrush(TestColors[_index]);
    }
}
