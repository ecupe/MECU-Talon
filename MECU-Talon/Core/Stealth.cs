using System.Net;

namespace MecuTalon.Core;

/// <summary>Cabeceras de un Chrome real de Windows. El UA debe coincidir con el del navegador
/// que resolvió el link: cf_clearance está atada a IP + UA.</summary>
public static class ChromeProfile
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36";

    public const string AcceptHtml =
        "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8";
    public const string AcceptFile = "*/*";
    public const string AcceptLanguage = "es-ES,es;q=0.9,en-US;q=0.8,en;q=0.7";

    public static void Apply(HttpRequestMessage req, string accept, string? referer, string? origin, bool navigation)
    {
        var h = req.Headers;
        h.TryAddWithoutValidation("User-Agent", UserAgent);
        h.TryAddWithoutValidation("Accept", accept);
        h.TryAddWithoutValidation("Accept-Language", AcceptLanguage);
        h.TryAddWithoutValidation("Accept-Encoding", "identity"); // con Range queremos los bytes exactos
        h.TryAddWithoutValidation("sec-ch-ua", "\"Chromium\";v=\"141\", \"Not?A_Brand\";v=\"24\", \"Google Chrome\";v=\"141\"");
        h.TryAddWithoutValidation("sec-ch-ua-mobile", "?0");
        h.TryAddWithoutValidation("sec-ch-ua-platform", "\"Windows\"");
        h.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        h.TryAddWithoutValidation("sec-fetch-dest", navigation ? "document" : "empty");
        h.TryAddWithoutValidation("sec-fetch-mode", navigation ? "navigate" : "cors");
        h.TryAddWithoutValidation("sec-fetch-site", navigation ? "none" : "same-origin");
        if (navigation) h.TryAddWithoutValidation("sec-fetch-user", "?1");
        h.TryAddWithoutValidation("Priority", navigation ? "u=0, i" : "u=1, i");
        if (referer != null) h.TryAddWithoutValidation("Referer", referer);
        if (origin != null) h.TryAddWithoutValidation("Origin", origin);
    }
}

/// <summary>Un "navegador" propio por descarga: cookies, cabeceras y Referer.
/// Nada se comparte entre descargas para que una cookie no se filtre a otro host.</summary>
public sealed class StealthSession : IDisposable
{
    public string UserAgent { get; }
    public Uri? Referer { get; set; }
    public string? Origin => Referer is null ? null : Referer.GetLeftPart(UriPartial.Authority);
    public CookieContainer Cookies { get; } = new();
    public SocketsHttpHandler Handler { get; }
    public HttpClient Client { get; }

    public StealthSession(string? userAgent = null)
    {
        UserAgent = userAgent ?? ChromeProfile.UserAgent;
        Handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 256,
            UseCookies = true,
            CookieContainer = Cookies,
            EnableMultipleHttp2Connections = true,
        };
        Client = new HttpClient(Handler) { Timeout = Timeout.InfiniteTimeSpan };
        Client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
    }

    public void AddCookies(IEnumerable<Cookie> cookies)
    {
        foreach (var c in cookies)
            try { Cookies.Add(new Cookie(c.Name, c.Value, "/", c.Domain.TrimStart('.'))); } catch { }
    }

    /// <summary>Petición ya vestida. navigation=true para páginas, false para archivos.</summary>
    public HttpRequestMessage Request(HttpMethod method, Uri uri, bool navigation = false)
    {
        var req = new HttpRequestMessage(method, uri);
        ChromeProfile.Apply(req, navigation ? ChromeProfile.AcceptHtml : ChromeProfile.AcceptFile,
                            Referer?.AbsoluteUri, Origin, navigation);
        return req;
    }

    public void Dispose()
    {
        Client.Dispose();
        Handler.Dispose();
    }
}