namespace MecuTalon.Core;

public enum Resolution { Direct, Browser }

public sealed record HostRule(Resolution Resolution, string RefererRoot, bool SingleConnection, int MaxConnections);

public static class HostRules
{
    private static readonly Dictionary<string, HostRule> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        // Resolución con navegador (Cloudflare / Turnstile / links firmados).
        ["fuckingfast.co"] = new(Resolution.Browser, "https://fuckingfast.co/", false, 32),
        ["datanodes.to"]   = new(Resolution.Browser, "https://datanodes.to/", false, 8),
        // Resolución directa: bastaba con el perfil de cabeceras.
        ["1fichier.com"]    = new(Resolution.Direct, "https://1fichier.com/", true, 4),
        ["mediafire.com"]   = new(Resolution.Direct, "https://www.mediafire.com/", false, 8),
        ["buzzheavier.com"] = new(Resolution.Direct, "https://buzzheavier.com/", false, 8),
        ["krakenfiles.com"] = new(Resolution.Direct, "https://krakenfiles.com/", false, 8),
        ["pixeldrain.com"]  = new(Resolution.Direct, "https://pixeldrain.com/", false, 8),
    };

    public static HostRule For(Uri uri)
    {
        if (Rules.TryGetValue(uri.Host, out var exact)) return exact;
        foreach (var (key, rule) in Rules)
            if (uri.Host.EndsWith("." + key, StringComparison.OrdinalIgnoreCase)) return rule;
        return new(Resolution.Direct, uri.GetLeftPart(UriPartial.Authority) + "/", false, 8);
    }
}