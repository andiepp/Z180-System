namespace Z180.Core;

/// <summary>
/// Programs as files for the file manager of the aZ80 VDP card (firmware 1.9.10, Win+Home): Enter on a .hex file
/// sends it to the aZ80 at line speed, so SCM loads and starts the program with the switch on VDP, without the PC.
/// The file is an empty line (it ends whatever was typed at the SCM prompt), the Intel HEX records, then the start
/// command "G 8000". The card waits 100 ms after every line that is not a HEX data record, so SCM has answered
/// before the next line comes (the 6850 holds one byte).
/// </summary>
public static class CardFiles
{
    /// <summary>The file's text: CR between the lines, as SCM gets a download from Z180 Studio.</summary>
    public static string Text(IEnumerable<IntelHex.Segment> image, ushort start) =>
        "\r" + IntelHex.Write(image, 16).Replace("\r\n", "\r").TrimEnd('\r') + "\r" + $"G {start:X4}\r";

    /// <summary>The name on the card: the source's name in capitals, at most 8 letters and digits, and .HEX
    /// (a USB stick shows 8.3 names).</summary>
    public static string FileName(string source)
    {
        string name = new([.. Path.GetFileNameWithoutExtension(source).ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        if (name.Length > 8) name = name[..8];
        return (name.Length == 0 ? "PROGRAM" : name) + ".HEX";
    }
}
