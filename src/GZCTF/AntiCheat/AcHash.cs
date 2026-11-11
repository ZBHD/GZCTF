using System.Security.Cryptography;
using System.Text;

namespace GZCTF.AntiCheat;

/// <summary>
/// Flag 归一化与哈希。所有比对只走哈希，明文不落 ac.* 任何表。
/// </summary>
public static class AcHash
{
    private static readonly (string Prefix, string Suffix)[] Wrappers =
    [
        ("flag{", "}"), ("ctf{", "}"), ("gzctf{", "}"), ("FLAG{", "}"), ("CTF{", "}")
    ];

    /// <summary>
    /// 全角转半角 → 去外层包裹 → 去空白 → 小写 → SHA256(hex, lowercase)
    /// </summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            var c = ch;
            if (c >= 0xFF01 && c <= 0xFF5E)
                c = (char)(c - 0xFEE0);
            else if (c == 0x3000)
                c = ' ';

            if (!char.IsWhiteSpace(c))
                sb.Append(char.ToLowerInvariant(c));
        }

        var s = sb.ToString();
        foreach (var (prefix, suffix) in Wrappers)
        {
            if (s.Length > prefix.Length + suffix.Length && s.StartsWith(prefix, StringComparison.Ordinal) &&
                s.EndsWith(suffix, StringComparison.Ordinal))
            {
                s = s[prefix.Length..^suffix.Length];
                break;
            }
        }

        if (s.Length == 0)
            return string.Empty;

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    }
}
