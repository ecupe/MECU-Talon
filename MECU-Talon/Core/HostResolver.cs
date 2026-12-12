using System.Net;

namespace MecuTalon.Core;

/// <summary>Todo lo necesario para bajar un link ya resuelto: URL firmada, cookies, Referer y límites.</summary>
public sealed class DownloadSession : IDisposable
{
    public required Uri OriginalUri { get; init; }
    public required Uri Referer { get; init; }
    public required StealthSession Http { get; init; }
    public required HostRule Rule { get; init; }
    public required Uri FileUri { get; set; }

    public DateTimeOffset LastResolve { get; set; } = DateTimeOffset.Now;

    /// <summary>Lo pone el motor al caducar el enlace o mantener una velocidad baja.</summary>
    public bool NeedsRefresh { get; set; }

    /// <summary>Último intento de renovar el enlace, compartido por todos los segmentos.</summary>
    public DateTimeOffset LastRefresh { get; set; } = DateTimeOffset.MinValue;

    /// <summary>Evita que 8 segmentos re-resuelvan a la vez.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public void Dispose() => Http.Dispose();
}

public sealed class HostResolver
{
    private static readonly TimeSpan BrowserTimeout = TimeSpan.FromSeconds(75);

    public async Task<DownloadSession> ResolveAsync(Uri link, Uri? referer, CancellationToken ct)
    {
        var rule = HostRules.For(link);

        if (rule.Resolution == Resolution.Browser)
        {
            if (!link.Host.EndsWith("fuckingfast.co", StringComparison.OrdinalIgnoreCase))
                throw new HttpRequestException($"Aún no hay resolver para {link.Host}.");

            var resolved = await BrowserResolver.ResolveFuckingFastAsync(link, BrowserTimeout, ct);
            var session = new StealthSession(resolved.UserAgent) { Referer = new Uri(rule.RefererRoot) };
            session.AddCookies(resolved.Cookies);
            return new DownloadSession
            {
                OriginalUri = link, FileUri = resolved.FileUri, Referer = session.Referer!,
                Http = session, Rule = rule,
            };
        }

        var plain = new StealthSession { Referer = referer ?? new Uri(rule.RefererRoot) };
        return new DownloadSession
        {
            OriginalUri = link, FileUri = link, Referer = plain.Referer!, Http = plain, Rule = rule,
        };
    }

    /// <summary>Pide una URL firmada nueva. Varios segmentos pueden llamar: el primero resuelve,
    /// los demás salen sin hacer nada.</summary>
    public async Task ReResolveAsync(DownloadSession session, CancellationToken ct)
    {
        await session.Gate.WaitAsync(ct);
        try
        {
            if (!session.NeedsRefresh) return;
            session.NeedsRefresh = false;

            if (HostRules.For(session.OriginalUri).Resolution != Resolution.Browser) return;
            if (DateTimeOffset.UtcNow - session.LastRefresh < TimeSpan.FromMinutes(1)) return;

            // Cuenta también los intentos fallidos y se comprueba dentro del semáforo.
            session.LastRefresh = DateTimeOffset.UtcNow;

            var resolved = await BrowserResolver.ResolveFuckingFastAsync(session.OriginalUri, BrowserTimeout, ct);
            session.Http.AddCookies(resolved.Cookies);
            session.FileUri = resolved.FileUri;
            session.LastResolve = DateTimeOffset.Now;
        }
        finally
        {
            session.Gate.Release();
        }
    }
}
