using System.Net;
using Microsoft.Web.WebView2.Core;

namespace MecuTalon.Core;

public sealed record ResolvedLink(Uri FileUri, string UserAgent, IReadOnlyList<Cookie> Cookies);

/// <summary>Abre la página en un WebView2 real, resuelve el link directo escuchando
/// la respuesta del POST /go y devuelve URL + cookies + UA.</summary>
public static class BrowserResolver
{
    private const int MaxClicks = 4;

    private static string ProfileFolder => Path.Combine(AppSettings.SettingsFolder, "browser");

    /// <summary>Hilo STA propio: se puede llamar desde cualquier parte.</summary>
    public static Task<ResolvedLink> ResolveFuckingFastAsync(Uri link, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<ResolvedLink>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { tcs.TrySetResult(await RunAsync(link, timeout, ct)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
                finally { dispatcher.InvokeShutdown(); }
            });
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true, Name = "TalonBrowser" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    /// <summary>El id es el último tramo de la ruta; el nombre va en el #fragmento y no entra en el id.</summary>
    public static string FileId(Uri link) => link.AbsolutePath.Trim('/').Split('/').Last();

    private static async Task<ResolvedLink> RunAsync(Uri link, TimeSpan timeout, CancellationToken ct)
    {
        string id = FileId(link);
        if (string.IsNullOrWhiteSpace(id))
            throw new HttpRequestException("El link no tiene id.");

        var page = new Uri($"https://fuckingfast.co/{id}");
        string? direct = null;

        var web = new Microsoft.Web.WebView2.Wpf.WebView2();
        var window = new System.Windows.Window
        {
            Width = 1000,
            Height = 760,
            Left = -4000,
            Top = -4000, // fuera de cualquier monitor
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Content = web,
        };
        window.Show();

        try
        {
            Directory.CreateDirectory(ProfileFolder);
            await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, ProfileFolder));
            var core = web.CoreWebView2;

            core.Settings.UserAgent = ChromeProfile.UserAgent; // el mismo que usará el motor
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            // Los anuncios abren pestañas: se cierran solas para no perder el clic.
            core.NewWindowRequested += (_, e) => e.Handled = true;

            // La URL firmada viene en la cabecera hx-redirect de la respuesta de /go.
            core.WebResourceResponseReceived += (_, e) =>
            {
                if (!e.Request.Uri.Contains("/go", StringComparison.Ordinal)) return;
                string? redirect = e.Response.Headers.GetHeader("hx-redirect");
                if (redirect != null && redirect.Contains("/dl/")) direct = redirect.Trim();
            };

            // El archivo no lo baja el navegador: se corta para no gastarlo dos veces.
            core.AddWebResourceRequestedFilter("https://dl.fuckingfast.co/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
                e.Response = core.Environment.CreateWebResourceResponse(
                    null, 200, "OK", "Content-Type: application/octet-stream");

            core.Navigate(page.AbsoluteUri);

            var clock = System.Diagnostics.Stopwatch.StartNew();
            int clicks = 0;
            while (clock.Elapsed < timeout)
            {
                ct.ThrowIfCancellationRequested();
                if (direct != null) break;

                // Turnstile se resuelve solo en un Chromium real; se dispara el htmx y,
                // si el clic se fue a un anuncio, se reintenta.
                if (clicks < MaxClicks && clock.Elapsed > TimeSpan.FromSeconds(3 + clicks * 4))
                {
                    await core.ExecuteScriptAsync("document.querySelector('[hx-post*=\"/go\"]')?.click();");
                    clicks++;
                }
                await Task.Delay(400, ct);
            }

            if (direct == null)
                throw new HttpRequestException("El navegador no obtuvo el link directo (captcha sin resolver o la página cambió).");

            var cookies = new List<Cookie>();
            foreach (var c in await core.CookieManager.GetCookiesAsync("https://fuckingfast.co/"))
                cookies.Add(new Cookie(c.Name, c.Value, "/", "fuckingfast.co"));

            return new ResolvedLink(new Uri(direct), ChromeProfile.UserAgent, cookies);
        }
        finally
        {
            try { web.Dispose(); } catch { }
            try { window.Close(); } catch { }
        }
    }
}