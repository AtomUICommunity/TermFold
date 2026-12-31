using System.Text.RegularExpressions;

namespace TermFold.Data;

/// <summary>
/// Takes credentials out of addresses before text reaches a log or an exported file. <see cref="SecretRedactor"/> masks
/// the many other forms a credential takes in terminal output.
/// </summary>
public static partial class AddressRedactor
{
    /// <summary>Hides the user info and the query values of every address in <paramref name="text"/>.</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }
        text = UserInfo().Replace(text, "${start}***@");
        return Query().Replace(text, "${address}?***");
    }

    /// <summary>The address alone, without user info and query: what a settings file may carry to another computer.</summary>
    public static string WithoutCredentials(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return "";
        }
        var text = UserInfo().Replace(address.Trim(), "${start}");
        return Query().Replace(text, "${address}");
    }

    // "user:password@" also counts without a scheme, the way proxies are often written.
    [GeneratedRegex(@"(?<start>\b[a-z][a-z0-9+.\-]*://)[^\s/@""'<>]+@|(?<start>(?<![\w/:.@\-]))[^\s/:@""'<>=]+:[^\s/@""'<>]+@(?=[\w\[])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"(?<address>\b[a-z][a-z0-9+.\-]*://[^\s?""'<>]+)\?[^\s""'<>]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Query();
}
