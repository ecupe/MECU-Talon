using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MecuTalon.Core;

/// <summary>
/// Convierte el texto pegado por el usuario en una lista de links de descarga.
/// - Link directo a un comprimido (.rar, .zip, .7z, .001...): se agrega tal cual.
/// - Link a una página web: se descarga el HTML y se buscan los href que apunten a comprimidos.
/// Importante: solo encuentra links que ya están en la página (lo mismo que verías en el navegador).
/// No resuelve captchas, cuentas premium ni protecciones de hosts.
/// </summary>
public static partial class LinkExtractor
{
    // Busca href="..." o href='...' en el HTML.
    [GeneratedRegex(@"href\s*=\s*(?:""(?<u>[^""]*)""|'(?<u>[^']*)'|(?<u>[^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();

    // <base href="..."> cambia la base para los links relativos.
    [GeneratedRegex(@"<base\s[^>]*href\s*=\s*[""']?(?<u>[^""'\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BaseRegex();

    /// <summary>No leemos páginas de más de 5 MB (no es una página "normal").</summary>
    private const int MaxHtmlBytes = 5 * 1024 * 1024;

    /// <summary>Resultado de procesar una línea.</summary>
    public sealed record LineResult(string Line, List<Uri> Links, string? Error);

    /// <summary>Procesa todas las líneas y devuelve los links únicos (en orden).</summary>
    public static async Task<(List<Uri> Links, List<LineResult> Details)> ExtractAsync(string text, CancellationToken ct)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unique = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<LineResult>();

        foreach (string line in lines)
        {
            if (!Uri.TryCreate(line, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                details.Add(new LineResult(line, new(), "No es un link http/https válido."));
                continue;
            }

            List<Uri> found;
            string? error = null;
            try
            {
                found = FileNameHelper.LooksLikeArchive(uri) ? new List<Uri> { uri } : await FromPageAsync(uri, ct);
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

            foreach (Uri link in found)
                if (seen.Add(link.AbsoluteUri))
                    unique.Add(link);

            details.Add(new LineResult(line, found, error));
        }

        return (unique, details);
    }

    /// <summary>Descarga la página y extrae los links a comprimidos.</summary>
    private static async Task<List<Uri>> FromPageAsync(Uri pageUri, CancellationToken ct)
    {
        using var response = await Http.Client.GetAsync(pageUri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} al abrir la página.");

        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        bool isHtml = mediaType != null && (mediaType.Contains("html") || mediaType.Contains("xml"));

        // Si no es HTML, probablemente es un archivo directo sin extensión reconocible
        // (ej: "descargar.php?id=5" que devuelve un .rar): se agrega como descarga directa.
        if (!isHtml)
            return new List<Uri> { pageUri };

        string html = await ReadLimitedAsync(response, ct);
        Uri baseUri = response.RequestMessage?.RequestUri ?? pageUri;

        // Respeta <base href="..."> si la página lo trae.
        var baseMatch = BaseRegex().Match(html);
        if (baseMatch.Success && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(baseMatch.Groups["u"].Value), out Uri? declaredBase))
            baseUri = declaredBase;

        var result = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in HrefRegex().Matches(html))
        {
            string raw = WebUtility.HtmlDecode(m.Groups["u"].Value).Trim(); // &amp; -> &
            if (raw.Length == 0 || raw.StartsWith('#') || raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                continue;

            // Convierte links relativos ("archivos/juego.part1.rar") en absolutos.
            if (!Uri.TryCreate(baseUri, raw, out Uri? link)) continue;
            if (link.Scheme != Uri.UriSchemeHttp && link.Scheme != Uri.UriSchemeHttps) continue;
            if (!FileNameHelper.LooksLikeArchive(link)) continue;

            // Quitamos el #fragmento: no cambia el archivo y evita duplicados.
            var clean = new UriBuilder(link) { Fragment = "" }.Uri;
            if (seen.Add(clean.AbsoluteUri))
                result.Add(clean);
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

        // Intenta usar el charset que manda el servidor; si no, UTF-8.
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
