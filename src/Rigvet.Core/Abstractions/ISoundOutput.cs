namespace Rigvet.Core.Abstractions;

/// <summary>Plays a short in-memory WAV clip (the device check's speaker test). Never touches the network or files.</summary>
public interface ISoundOutput
{
    bool IsSupported { get; }

    /// <summary>Starts playing <paramref name="wav"/> asynchronously, replacing any clip still playing. False if it couldn't start.</summary>
    bool Play(byte[] wav);

    /// <summary>Stops the clip that is playing, if any.</summary>
    void Stop();
}

public sealed class UnsupportedSoundOutput : ISoundOutput
{
    public static UnsupportedSoundOutput Instance { get; } = new();

    public bool IsSupported => false;

    public bool Play(byte[] wav) => false;

    public void Stop()
    {
    }
}
