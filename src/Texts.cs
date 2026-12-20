using System.Runtime.InteropServices;

namespace EasyPDM.MitCad;

// What the person reads, in the language of their system: English, Polish or German, each text
// beside its translations where it is used.
static class Texts
{
    static readonly string Language = Detect();

    public static string T(string en, string pl, string de) => Language switch { "pl" => pl, "de" => de, _ => en };

    // The program runs without ICU (InvariantGlobalization), so .NET's own culture is always the
    // invariant one and the system is asked directly.
    static string Detect()
    {
        if (OperatingSystem.IsWindows())
            return (GetUserDefaultUILanguage() & 0x3ff) switch { 0x15 => "pl", 0x07 => "de", _ => "en" };
        foreach (var name in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 1 } v)
                return v[..2].ToLowerInvariant();
        return "en";
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();
}

// A failure the person is told about in these words, without a stack trace.
sealed class UserException(string message) : Exception(message);
