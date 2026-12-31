using System.Text.RegularExpressions;

namespace TermFold.Data;

/// <summary>
/// Masks credentials in terminal output before it leaves the app, e.g. for an AI command. It recognizes common
/// formats only, so it lowers the risk of sending a secret but cannot rule it out.
/// </summary>
public static class SecretRedactor
{
    public const string Mask = "[REDACTED]";

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;

    // "tokens" and "secrets" are ordinary words in output ("max_tokens: 512"), so a plural does not count as a name.
    private const string SecretWord =
        @"(?:password|passwd|passphrase|pwd|secret|token|credential|api[_-]?key|access[_-]?key|private[_-]?key|account[_-]?key)(?:key|value)?(?![a-z])";

    // The lookbehind lets a match start only at the beginning of a name, which keeps very long lines linear.
    private const string SecretName = @"(?<![\w.-])[\w.-]*" + SecretWord + @"[\w.-]*";

    private const string Value = @"(?:\\""[^""\r\n]*""?|""(?:\\.|[^""\\\r\n])*""?|'[^'\r\n]*'?|[^\s""'&;]+)";

    // The last lines of output can begin inside a key or end before its END line.
    private static readonly Regex PrivateKey = new(
        @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----(?=[ \t]*(?:\r?\n|\\[rn]|[a-z0-9+/]{16}|\z)).*?(?:-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----|\z)",
        Options | RegexOptions.Singleline);

    private static readonly Regex PrivateKeyEnd = new(
        @"(?:^[ \t]*[a-z0-9+/=]+[ \t]*\r?\n)+[ \t]*-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----",
        Options | RegexOptions.Multiline);

    private static readonly Regex KnownToken = new(
        @"\b(?:sk-[\w-]{16,}|[sr]k_(?:live|test)_\w{16,}|gh[pousr]_[a-z0-9]{20,}|github_pat_\w{20,}|glpat-[\w-]{16,}|xox[abeprs]-[\w-]{10,}|(?-i:(?:AKIA|ASIA)[A-Z0-9]{16})|AIza[\w-]{35}|npm_[a-z0-9]{36}|(?-i:eyJ)[\w-]{8,}\.[\w-]{8,}\.[\w-]*)",
        Options);

    private static readonly Regex AuthorizationHeader = new(
        @"(\bauthorization\\?[""']?[ \t]*[:=][ \t]*\\?[""']?(?:(?:basic|bearer|digest|token|negotiate)[ \t]+)?)[^\s""'\\]+", Options);

    private static readonly Regex Bearer = new(@"(\bbearer[ \t]+)[\w.~+/=-]{8,}", Options);

    private static readonly Regex UrlPassword = new(@"(://[^\s:/@""']*:)[^\s/@""']+(?=@)", Options);

    private static readonly Regex Assignment = new(
        "(" + SecretName + @"\\?[""']?[ \t]*(?:=(?![=>])|:(?![:=]))[ \t]*)" + Value, Options);

    private static readonly Regex Flag = new(
        @"((?<![\w-])--?(?:[a-z0-9]+-)*" + SecretWord + @"[ \t]+)(?!-)" + Value, Options);

    // The distance is bounded so that a long line repeating a program name stays cheap.
    private static readonly Regex ShortFlag = new(
        @"(\b(?:mysql|mysqldump|mysqladmin|mariadb)\b[^\r\n|;&]{0,300}?[ \t]-p|\bsshpass[ \t]+-p[ \t]*|\b(?:docker|podman|helm)[ \t][^\r\n|;&]{0,300}?\blogin\b[^\r\n|;&]{0,300}?[ \t]-p[ \t]*|\bcurl\b[^\r\n|;&]{0,300}?[ \t](?:-u|--user)[ \t]*[""']?[^\s:""']+:)" + Value, Options);

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = PrivateKey.Replace(text, Mask);
        text = PrivateKeyEnd.Replace(text, Mask);
        text = AuthorizationHeader.Replace(text, "$1" + Mask);
        text = Bearer.Replace(text, "$1" + Mask);
        text = UrlPassword.Replace(text, "$1" + Mask);
        text = Assignment.Replace(text, "$1" + Mask);
        text = Flag.Replace(text, "$1" + Mask);
        text = ShortFlag.Replace(text, "$1" + Mask);
        return KnownToken.Replace(text, Mask);
    }
}
