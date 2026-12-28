using System.Text.RegularExpressions;

namespace EasyChat.Services;

public sealed record TextSegment(string Text, Uri? LinkUri)
{
    public bool IsLink => LinkUri is not null;
}

/// <summary>
/// Safely detects and normalizes HTTP/HTTPS/WWW links inside chat messages.
/// </summary>
public static partial class UrlParser
{
    [GeneratedRegex(@"(?<!\S)(?:(?:https?://)|(?:www\.))[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    private static readonly char[] TrailingPunctuation = ['.', ',', ';', ':', '!', '?', ')', ']', '}'];

    public static IReadOnlyList<TextSegment> ParseSegments(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var segments = new List<TextSegment>();
        var currentIndex = 0;

        foreach (Match match in UrlRegex().Matches(text))
        {
            if (match.Index > currentIndex)
            {
                segments.Add(new TextSegment(text[currentIndex..match.Index], null));
            }

            var rawToken = match.Value;
            var trimmedToken = TrimTrailingPunctuation(rawToken, out var trailing);

            if (TryCreateSafeHttpUri(trimmedToken, out var uri))
            {
                segments.Add(new TextSegment(trimmedToken, uri));
                if (!string.IsNullOrEmpty(trailing))
                {
                    segments.Add(new TextSegment(trailing, null));
                }
            }
            else
            {
                segments.Add(new TextSegment(rawToken, null));
            }

            currentIndex = match.Index + match.Length;
        }

        if (currentIndex < text.Length)
        {
            segments.Add(new TextSegment(text[currentIndex..], null));
        }

        return segments;
    }

    public static bool TryCreateSafeHttpUri(string? input, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var candidate = input.Trim();
        if (candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "https://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host) || !parsed.Host.Contains('.'))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static string TrimTrailingPunctuation(string token, out string trailing)
    {
        var end = token.Length;
        while (end > 0 && TrailingPunctuation.Contains(token[end - 1]))
        {
            // Keep balanced closing parenthesis if an opening parenthesis exists inside URL.
            if (token[end - 1] == ')' && token[..end].Count(c => c == '(') >= token[..end].Count(c => c == ')'))
            {
                break;
            }

            end--;
        }

        trailing = token[end..];
        return token[..end];
    }
}
