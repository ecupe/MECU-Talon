using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MecuTalon.Core;

/// <summary>Un link encontrado y la página de la que salió (para mandar el Referer correcto).</summary>
public sealed record ExtractedLink(Uri Url, Uri? Referer);

/// <summary>
/// Convierte el texto pegado por el usuario en una lista de links de descarga.
/// - Link directo a un comprimido (.rar, .zip, .7z, .001...): se agrega tal cual.
/// - Link a una página web: se descarga el HTML y se buscan los href que apunten a comprimidos.
/// </summary>
public static partial class LinkExtractor
{
    [GeneratedRegex(@"href\s*=\s*(?:""(?<u>[^""]*)""|'(?<u>[^']*)'|(?<u>[^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();

    [GeneratedRegex(@"<base\s[^>]*href\s*=\s*[""']?(?<u>[^""'\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BaseRegex();

    private const int MaxHtmlBytes = 5 * 1024 * 1024;

    /// <summary>La misma URL sin #fragmento: dos links que solo cambian en el ancla son el mismo archivo.</summary>
    public static string DedupeKey(Uri uri) => new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;

    public sealed record LineResult(string Line, List<ExtractedLink> Links, string? Error);

    public static async Task<(List<ExtractedLink> Links, List<LineResult> Details)> ExtractAsync(string text, CancellationToken ct)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unique = new List<ExtractedLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<LineResult>();

        foreach (string line in lines)
        {
            if (!Uri.TryCreate(line, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                details.Add(new LineResult(line, new(), "No es un link http/https válido."));
                continue;
            }

            List<ExtractedLink> found;
            string? error = null;
            try
            {
                found = FileNameHelper.LooksLikeArchive(uri)
                    ? new List<ExtractedLink> { new(uri, null) }
                    : await FromPageAsync(uri, ct);
                if (found.Count == 0)
                    error = "La página no tiene links a archivos comprimidos.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                found = new();
                error = ex.Message;
            }

            foreach (var link in found)
                if (seen.Add(DedupeKey(link.Url)))
                    unique.Add(link);

            details.Add(new LineResult(line, found, error));
        }

        return (unique, details);
    }

    private static async Task<List<ExtractedLink>> FromPageAsync(Uri pageUri, CancellationToken ct)
    {
        // Navegación con perfil de navegador y Referer propio: sin esto muchos hosts dan 403.
        using var session = new StealthSession { Referer = pageUri };
        using var request = session.Request(HttpMethod.Get, pageUri, navigation: true);

        using var response = await session.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} al abrir la página.");

        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        bool isHtml = mediaType != null && (mediaType.Contains("html") || mediaType.Contains("xml"));

        if (!isHtml)
            return new List<ExtractedLink> { new(pageUri, null) };

        string html = await ReadLimitedAsync(response, ct);
        Uri baseUri = response.RequestMessage?.RequestUri ?? pageUri;

        var baseMatch = BaseRegex().Match(html);
        if (baseMatch.Success && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(baseMatch.Groups["u"].Value), out Uri? declaredBase))
            baseUri = declaredBase;

        var result = new List<ExtractedLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in HrefRegex().Matches(html))
        {
            string raw = WebUtility.HtmlDecode(m.Groups["u"].Value).Trim();
            if (raw.Length == 0 || raw.StartsWith('#') || raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!Uri.TryCreate(baseUri, raw, out Uri? link)) continue;
            if (link.Scheme != Uri.UriSchemeHttp && link.Scheme != Uri.UriSchemeHttps) continue;
            if (!FileNameHelper.LooksLikeArchive(link)) continue;

            if (seen.Add(DedupeKey(link)))
                result.Add(new ExtractedLink(link, pageUri));
        }
        return result;
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            memory.Write(buffer, 0, read);
            if (memory.Length > MaxHtmlBytes) break;
        }

        Encoding encoding = Encoding.UTF8;
        try
        {
            string? charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
            if (!string.IsNullOrEmpty(charset)) encoding = Encoding.GetEncoding(charset);
        }
        catch { }
        return encoding.GetString(memory.ToArray());
    }
}