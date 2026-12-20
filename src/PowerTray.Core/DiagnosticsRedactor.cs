using System.Text.RegularExpressions;

namespace PowerTray.Core;

/// <summary>
/// Redacts personal identifiers, usernames, hostnames, and personal paths
/// from user-initiated diagnostic exports.
/// </summary>
public static class DiagnosticsRedactor
{
    private static readonly Regex UsersPathRegex = new(
        @"(?i)([a-z]:\\{1,2}Users\\{1,2})([^\\/:*?""<>|\r\n]+)",
        RegexOptions.Compiled);

    private static readonly Regex SerialLineRegex = new(
        @"(?i)(""?(?:serial(?:number)?|service\s*tag|uuid|mac\s*address)""?\s*[:=]\s*""?)([^"",\r\n;}\]]+)(""?)",
        RegexOptions.Compiled);

    public static string RedactText(string input, string? userName = null, string? machineName = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string result = UsersPathRegex.Replace(input, "$1<REDACTED>");
        result = SerialLineRegex.Replace(result, "$1<REDACTED>$3");

        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 3)
        {
            // Use identifier boundaries so short usernames (e.g. "dev" or "ben") never corrupt normal words like "device".
            result = Regex.Replace(
                result,
                $@"(?<![A-Za-z0-9_]){Regex.Escape(userName)}(?![A-Za-z0-9_])",
                "<USER>",
                RegexOptions.IgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(machineName) && machineName.Length >= 3)
        {
            result = Regex.Replace(
                result,
                $@"(?<![A-Za-z0-9_]){Regex.Escape(machineName)}(?![A-Za-z0-9_])",
                "<HOST>",
                RegexOptions.IgnoreCase);
        }

        return result;
    }

    public static string RedactPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return UsersPathRegex.Replace(path, "$1<REDACTED>");
    }
}
