using Rigvet.Core.Helper;

namespace Rigvet.Platform.Windows.Tests.Sandbox;

/// <summary>Collects what a helper handler reports, in place of the pipe back to the app.</summary>
internal sealed class FlashTestReporter : IHelperReporter
{
    public List<string> Logs { get; } = [];
    public List<(double Fraction, string? Text)> Progress { get; } = [];

    void IHelperReporter.Progress(double fraction, string? text)
    {
        lock (Progress)
        {
            Progress.Add((fraction, text));
        }
    }

    void IHelperReporter.Log(string text)
    {
        lock (Logs)
        {
            Logs.Add(text);
        }
    }
}
