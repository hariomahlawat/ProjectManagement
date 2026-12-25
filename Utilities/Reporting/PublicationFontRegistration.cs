using System.Security.Cryptography;
using QuestPDF.Drawing;

namespace ProjectManagement.Utilities.Reporting;

/// <summary>
/// The only place PRISM adds fonts to QuestPDF. QuestPDF keeps one native font collection for the
/// whole process, and adding to it from two threads at once can crash the process with an access
/// violation, which no catch block can handle. A lock held by one <see cref="PublicationFontService"/>
/// is not enough, because a process can hold several (the tests start many application hosts).
/// </summary>
internal static class PublicationFontRegistration
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Registered = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds the font file under <paramref name="familyName"/>. The same font is added once per
    /// process, wherever it is read from. Returns whether this call added it.
    /// </summary>
    public static bool Register(string familyName, string path)
    {
        var bytes = File.ReadAllBytes(path);
        var key = $"{familyName}|{Convert.ToHexString(SHA256.HashData(bytes))}";
        lock (Gate)
        {
            if (Registered.Contains(key))
            {
                return false;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            FontManager.RegisterFontWithCustomName(familyName, stream);
            Registered.Add(key); // only once it succeeded, so a failure can be tried again
            return true;
        }
    }
}
