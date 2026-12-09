namespace Rigvet.Core.Updates;

/// <summary>Reads a <c>SHA256SUMS</c> file in <c>sha256sum</c> format: <c>&lt;64 hex&gt;  name</c> or <c>&lt;64 hex&gt; *name</c> per line.</summary>
public static class Sha256Sums
{
    /// <summary>Finds the hash for exactly <paramref name="fileName"/>. False when it is missing, listed twice with different hashes, or malformed.</summary>
    public static bool TryFind(string text, string fileName, out byte[] hash)
    {
        hash = [];
        byte[]? found = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 66)
            {
                continue;
            }

            var hex = line[..64];
            var sep = line[64];
            if (sep is not (' ' or '\t'))
            {
                continue;
            }

            var name = line[65..];
            if (name.StartsWith(' ') || name.StartsWith('*'))
            {
                name = name[1..];
            }

            if (!string.Equals(name, fileName, StringComparison.Ordinal))
            {
                continue;
            }

            byte[] parsed;
            try
            {
                parsed = Convert.FromHexString(hex);
            }
            catch (FormatException)
            {
                return false;
            }

            if (found is not null && !found.AsSpan().SequenceEqual(parsed))
            {
                return false;
            }

            found = parsed;
        }

        if (found is null)
        {
            return false;
        }

        hash = found;
        return true;
    }
}
