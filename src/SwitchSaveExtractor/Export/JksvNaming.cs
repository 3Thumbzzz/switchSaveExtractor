using System.Text;

namespace SwitchSaveExtractor.Export;

/// <summary>
/// Port of JKSV's stringutil::sanitize_string_for_path (rewrite branch), so the folder names
/// we create are the ones JKSV looks for.
/// </summary>
public static class JksvNaming
{
    /// <summary>JKSV TitleInfo::SIZE_PATH_SAFE.</summary>
    public const int TitlePathSize = 0x200;

    /// <summary>JKSV User nickname buffer size.</summary>
    public const int NicknamePathSize = 0x20;

    private static readonly HashSet<int> Forbidden =
        [',', '/', 0x5C /* backslash */, '<', '>', ':', '"', '|', '?', '*', 0x2122 /* ™ */, 0x00A9 /* © */, 0x00AE /* ® */];

    private static readonly Dictionary<int, string> Replacements = BuildTable();

    /// <summary>Returns the sanitized string, or null when JKSV would fall back to an ID.</summary>
    public static string? Sanitize(string input, int outputSize)
    {
        var sb = new StringBuilder();
        int outOffset = 0;

        foreach (Rune rune in input.EnumerateRunes())
        {
            int count = rune.Utf8SequenceLength;
            if (outOffset + count >= outputSize) return null;

            int cp = rune.Value;
            if (Forbidden.Contains(cp)) continue;

            if (Replacements.TryGetValue(cp, out string? rep))
            {
                sb.Append(rep);
                outOffset += rep.Length;
                continue;
            }

            if (cp < 0x20 || cp >= 0x7F) return null;

            sb.Append((char)cp);
            outOffset += 1;
        }

        // Trim trailing spaces and periods (JKSV never trims the first character).
        int len = sb.Length;
        while (len > 1 && (sb[len - 1] == ' ' || sb[len - 1] == '.')) len--;
        sb.Length = len;
        return sb.ToString();
    }

    /// <summary>Folder name JKSV uses for a title: sanitized name, or the 16-digit hex ID.</summary>
    public static string TitleFolder(string? titleName, ulong applicationId)
    {
        string? safe = titleName == null ? null : Sanitize(titleName, TitlePathSize);
        return string.IsNullOrEmpty(safe) ? $"{applicationId:X16}" : safe;
    }

    /// <summary>Path-safe nickname as JKSV computes it, falling back to the UID hex.</summary>
    public static string NicknameFolder(string? nickname, string uidHex)
    {
        string? safe = nickname == null ? null : Sanitize(nickname, NicknamePathSize);
        return string.IsNullOrEmpty(safe) ? uidHex : safe;
    }

    /// <summary>JKSV's default backup name: "[nickname] - YYYY-MM-DD_HH-MM-SS".</summary>
    public static string BackupFolder(string safeNickname, DateTime time) =>
        $"{safeNickname} - {time:yyyy-MM-dd_HH-mm-ss}";

    private static Dictionary<int, string> BuildTable()
    {
        // Generated from JKSV source/stringutil.cpp get_replacement_table().
        (int, string)[] pairs =
        [
        (0x00C1, "A"), (0x00C0, "A"), (0x00C2, "A"), (0x00C4, "A"), (0x00C3, "A"), (0x00C5, "A"), (0x0100, "A"), (0x0102, "A"),
        (0x0104, "A"), (0x01CD, "A"), (0x01FA, "A"), (0x0200, "A"), (0x0202, "A"), (0x01DE, "A"), (0x01E0, "A"), (0x00E1, "a"),
        (0x00E0, "a"), (0x00E2, "a"), (0x00E4, "a"), (0x00E3, "a"), (0x00E5, "a"), (0x0101, "a"), (0x0103, "a"), (0x0105, "a"),
        (0x01CE, "a"), (0x01FB, "a"), (0x0201, "a"), (0x0203, "a"), (0x01DF, "a"), (0x01E1, "a"), (0x00C6, "AE"), (0x00E6, "ae"),
        (0x01E2, "AE"), (0x01E3, "ae"), (0x0181, "B"), (0x0180, "b"), (0x0182, "B"), (0x0183, "b"), (0x00C7, "C"), (0x00E7, "c"),
        (0x0106, "C"), (0x0107, "c"), (0x0108, "C"), (0x0109, "c"), (0x010A, "C"), (0x010B, "c"), (0x010C, "C"), (0x010D, "c"),
        (0x0187, "C"), (0x0188, "c"), (0x010E, "D"), (0x010F, "d"), (0x0110, "D"), (0x0111, "d"), (0x0189, "D"), (0x018C, "d"),
        (0x1E10, "D"), (0x1E11, "d"), (0x1E12, "D"), (0x1E13, "d"), (0x00C9, "E"), (0x00C8, "E"), (0x00CA, "E"), (0x00CB, "E"),
        (0x0112, "E"), (0x0114, "E"), (0x0116, "E"), (0x0118, "E"), (0x011A, "E"), (0x0204, "E"), (0x0206, "E"), (0x00E9, "e"),
        (0x00E8, "e"), (0x00EA, "e"), (0x00EB, "e"), (0x0113, "e"), (0x0115, "e"), (0x0117, "e"), (0x0119, "e"), (0x011B, "e"),
        (0x0205, "e"), (0x0207, "e"), (0x011C, "G"), (0x011E, "G"), (0x0120, "G"), (0x0122, "G"), (0x01F4, "G"), (0x01E6, "G"),
        (0x01E4, "G"), (0x011D, "g"), (0x011F, "g"), (0x0121, "g"), (0x0123, "g"), (0x01F5, "g"), (0x01E7, "g"), (0x01E5, "g"),
        (0x0124, "H"), (0x0126, "H"), (0x021E, "H"), (0x1E28, "H"), (0x1E29, "h"), (0x0125, "h"), (0x0127, "h"), (0x021F, "h"),
        (0x00CD, "I"), (0x00CC, "I"), (0x00CE, "I"), (0x00CF, "I"), (0x012A, "I"), (0x012C, "I"), (0x012E, "I"), (0x0130, "I"),
        (0x01CF, "I"), (0x0208, "I"), (0x020A, "I"), (0x00ED, "i"), (0x00EC, "i"), (0x00EE, "i"), (0x00EF, "i"), (0x012B, "i"),
        (0x012D, "i"), (0x012F, "i"), (0x0131, "i"), (0x01D0, "i"), (0x0209, "i"), (0x020B, "i"), (0x0134, "J"), (0x0135, "j"),
        (0x0136, "K"), (0x0137, "k"), (0x01E8, "K"), (0x01E9, "k"), (0x0139, "L"), (0x013B, "L"), (0x013D, "L"), (0x013F, "L"),
        (0x0141, "L"), (0x013A, "l"), (0x013C, "l"), (0x013E, "l"), (0x0140, "l"), (0x0142, "l"), (0x00D1, "N"), (0x0143, "N"),
        (0x0145, "N"), (0x0147, "N"), (0x01F8, "N"), (0x00F1, "n"), (0x0144, "n"), (0x0146, "n"), (0x0148, "n"), (0x01F9, "n"),
        (0x00D3, "O"), (0x00D2, "O"), (0x00D4, "O"), (0x00D6, "O"), (0x00D5, "O"), (0x00D8, "O"), (0x014C, "O"), (0x014E, "O"),
        (0x0150, "O"), (0x01D1, "O"), (0x020C, "O"), (0x020E, "O"), (0x01EA, "O"), (0x01EC, "O"), (0x00F3, "o"), (0x00F2, "o"),
        (0x00F4, "o"), (0x00F6, "o"), (0x00F5, "o"), (0x00F8, "o"), (0x014D, "o"), (0x014F, "o"), (0x0151, "o"), (0x01D2, "o"),
        (0x020D, "o"), (0x020F, "o"), (0x01EB, "o"), (0x01ED, "o"), (0x0152, "OE"), (0x0153, "oe"), (0x0154, "R"), (0x0156, "R"),
        (0x0158, "R"), (0x0155, "r"), (0x0157, "r"), (0x0159, "r"), (0x015A, "S"), (0x015C, "S"), (0x015E, "S"), (0x0160, "S"),
        (0x015B, "s"), (0x015D, "s"), (0x015F, "s"), (0x0161, "s"), (0x1E9E, "Ss"), (0x00DF, "ss"), (0x0162, "T"), (0x0164, "T"),
        (0x0166, "T"), (0x0163, "t"), (0x0165, "t"), (0x0167, "t"), (0x00DA, "U"), (0x00D9, "U"), (0x00DB, "U"), (0x00DC, "U"),
        (0x016A, "U"), (0x016C, "U"), (0x016E, "U"), (0x0170, "U"), (0x0172, "U"), (0x01D3, "U"), (0x01D5, "U"), (0x01D7, "U"),
        (0x01D9, "U"), (0x01DB, "U"), (0x0214, "U"), (0x0216, "U"), (0x00FA, "u"), (0x00F9, "u"), (0x00FB, "u"), (0x00FC, "u"),
        (0x016B, "u"), (0x016D, "u"), (0x016F, "u"), (0x0171, "u"), (0x0173, "u"), (0x01D4, "u"), (0x01D6, "u"), (0x01D8, "u"),
        (0x01DA, "u"), (0x01DC, "u"), (0x0215, "u"), (0x0217, "u"), (0x0174, "W"), (0x1E80, "W"), (0x1E82, "W"), (0x1E84, "W"),
        (0x0175, "w"), (0x1E81, "w"), (0x1E83, "w"), (0x1E85, "w"), (0x00DD, "Y"), (0x0178, "Y"), (0x0176, "Y"), (0x0232, "Y"),
        (0x00FD, "y"), (0x00FF, "y"), (0x0177, "y"), (0x0233, "y"), (0x0179, "Z"), (0x017B, "Z"), (0x017D, "Z"), (0x017A, "z"),
        (0x017C, "z"), (0x017E, "z"), (0x2010, "-"), (0x2013, "-"), (0x2014, "-"), (0x2015, "-"), (0x2018, "'"), (0x2019, "'"),
        (0x201B, "'"), (0x2032, "'"), (0x02BC, "'"), (0x203B, "*"), (0x00D7, "x"), (0x0020, " "), (0x2009, " "), (0x0020, " "),
        (0x2160, "I"), (0x2161, "II"), (0x2162, "III"), (0x2163, "IV"), (0x2164, "V"), (0x2165, "VI"), (0x2166, "VII"), (0x2167, "VIII"),
        (0x2168, "IX"), (0x2169, "X"), (0x201C, "\""), (0x201D, "\""), (0x201E, "\""), (0x2033, "\""),
        ];
        var d = new Dictionary<int, string>();
        foreach (var (cp, rep) in pairs) d.TryAdd(cp, rep); // upstream table has a duplicate key
        return d;
    }
}
