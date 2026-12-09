using System.Buffers.Binary;

namespace Rigvet.Core.DeviceCheck;

public enum SpeakerChannel { Left, Right, Both }

/// <summary>Builds a short stereo sine-tone WAV (16-bit PCM) in memory for the speaker test. No files, no packages.</summary>
public static class ToneGenerator
{
    public const int SampleRate = 44_100;

    /// <param name="frequencyHz">Tone pitch.</param>
    /// <param name="duration">Clip length; short fades at both ends avoid clicks.</param>
    /// <param name="volume">0-1 amplitude.</param>
    public static byte[] Wav(SpeakerChannel channel, double frequencyHz = 440, TimeSpan? duration = null, double volume = 0.5)
    {
        var length = duration ?? TimeSpan.FromSeconds(1.2);
        var frames = (int)(SampleRate * length.TotalSeconds);
        var fade = Math.Min(frames / 4, SampleRate / 50);
        const int channels = 2, bytesPerSample = 2;
        var dataBytes = frames * channels * bytesPerSample;
        var wav = new byte[44 + dataBytes];
        var span = wav.AsSpan();

        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], SampleRate * channels * bytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], channels * bytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);

        var amplitude = Math.Clamp(volume, 0, 1) * short.MaxValue;
        for (var i = 0; i < frames; i++)
        {
            var envelope = i < fade ? (double)i / fade : i >= frames - fade ? (double)(frames - 1 - i) / fade : 1.0;
            var sample = (short)(Math.Sin(2 * Math.PI * frequencyHz * i / SampleRate) * amplitude * envelope);
            var offset = 44 + (i * channels * bytesPerSample);
            BinaryPrimitives.WriteInt16LittleEndian(span[offset..], channel == SpeakerChannel.Right ? (short)0 : sample);
            BinaryPrimitives.WriteInt16LittleEndian(span[(offset + 2)..], channel == SpeakerChannel.Left ? (short)0 : sample);
        }

        return wav;
    }
}
