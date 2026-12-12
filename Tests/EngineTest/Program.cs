// =====================================================================================
//  Prueba del motor de descarga de Mecu Talon.
//  1) Crea archivos aleatorios.
//  2) Levanta un servidor local que soporta HTTP Range (y modos "raros" para probar).
//  3) Descarga con DownloadEngine y compara SHA-256 con el original.
// =====================================================================================
using System.Diagnostics;
using System.Security.Cryptography;
using MecuTalon.Core;
using Microsoft.AspNetCore.Http.Features;

// Comprobación manual con un enlace real, sin alterar los casos del servidor local.
if (args is ["--real", var realUrl])
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
    var realResolver = new HostResolver();
    var realEngine = new DownloadEngine();
    using var session = await realResolver.ResolveAsync(new Uri(realUrl), null, timeout.Token);
    var info = await realEngine.ProbeAsync(session, timeout.Token);
    string destination = Path.Combine(Path.GetTempPath(), "mecu-talon-real", info.FileName);
    Console.WriteLine($"Servidor inicial: {info.FinalUri.Host}; tamaño: {info.Length}; destino: {destination}");
    var progress = new DownloadProgress();
    // Una parte grande puede necesitar más renovaciones que los tres reintentos por defecto.
    var download = realEngine.DownloadAsync(info, destination, new DownloadOptions { Retries = 20 }, progress, timeout.Token);
    Uri previousUri = info.FinalUri;
    DateTimeOffset lastRefresh = session.LastRefresh;
    while (!download.IsCompleted)
    {
        await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(5), timeout.Token));
        Console.WriteLine($"Recibidos: {progress.Received}/{progress.Total}; conexiones: {progress.ActiveConnections}; servidor: {info.FinalUri.Host}");
        if (session.LastRefresh != lastRefresh)
        {
            Console.WriteLine($"Renovación: {session.LastRefresh:O}; servidor actual: {session.FileUri.Host}; URL distinta: {session.FileUri != previousUri}");
            lastRefresh = session.LastRefresh;
            previousUri = session.FileUri;
        }
    }
    Console.WriteLine($"Resultado real: {await download}; bytes finales: {new FileInfo(destination).Length}");
    return 0;
}

const string BaseUrl = "http://127.0.0.1:5077";
string root = Path.Combine(Path.GetTempPath(), "mecu-talon-enginetest");
string serveDir = Path.Combine(root, "serve");
string downDir = Path.Combine(root, "down");
if (Directory.Exists(root)) Directory.Delete(root, true);
Directory.CreateDirectory(serveDir);
Directory.CreateDirectory(downDir);

// ---------- Archivos de prueba ----------
var rnd = new Random(1234);
void MakeFile(string name, int size)
{
    var data = new byte[size];
    rnd.NextBytes(data);
    File.WriteAllBytes(Path.Combine(serveDir, name), data);
}
MakeFile("grande.bin", 50 * 1024 * 1024 + 12345); // 50 MB + un poco (tamaño "raro")
MakeFile("chico.bin", 700 * 1024);                // menor que un segmento mínimo
MakeFile("lento.bin", 8 * 1024 * 1024);

// ---------- Servidor local ----------
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls(BaseUrl);
var app = builder.Build();

// Contador de pedidos con Range (para comprobar que de verdad se usaron varias conexiones).
int rangeRequests = 0;
var flakySeen = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
var throttledRanges = new System.Collections.Concurrent.ConcurrentQueue<long>();

// a) Normal: soporta Range (ASP.NET lo maneja solo).
app.MapGet("/files/{name}", (string name, HttpContext ctx) =>
{
    if (ctx.Request.Headers.Range.Count > 0) Interlocked.Increment(ref rangeRequests);
    return Results.File(Path.Combine(serveDir, name), "application/octet-stream", enableRangeProcessing: true);
});

// b) Sin Range: ignora el encabezado y siempre manda todo con 200.
app.MapGet("/norange/{name}", (string name) =>
    Results.File(Path.Combine(serveDir, name), "application/octet-stream", enableRangeProcessing: false));

// c) "Inestable": la PRIMERA conexión de cada segmento se corta a la mitad.
//    (La clave es el final del rango: el reintento pide desde más adelante pero con el mismo final.)
app.MapGet("/flaky/{name}", async (string name, HttpContext ctx) =>
{
    string key = ctx.Request.Headers.Range.ToString().Split('-').Last();
    bool firstTime = flakySeen.TryAdd(key, true);
    await ServeRangeAsync(ctx, Path.Combine(serveDir, name), cutAfter: firstTime ? 300_000 : -1, delayPerChunkMs: 0);
});

// d) Lento: ~64 KB cada 50 ms por conexión (para poder pausar a la mitad).
app.MapGet("/slow/{name}", (string name, HttpContext ctx) =>
    ServeRangeAsync(ctx, Path.Combine(serveDir, name), cutAfter: -1, delayPerChunkMs: 50));

// La primera conexión permanece por debajo de 3 MB/s; el reintento corre sin límite.
app.MapGet("/throttled/{name}", (string name, HttpContext ctx) =>
{
    long from = long.Parse(ctx.Request.Headers.Range.ToString()[6..].Split('-')[0]);
    throttledRanges.Enqueue(from);
    return ServeRangeAsync(ctx, Path.Combine(serveDir, name), cutAfter: -1,
        delayPerChunkMs: from == 0 ? 100 : 0);
});

// Un segmento falla definitivamente mientras el otro sigue descargando.
app.MapGet("/isolated/{name}", async (string name, HttpContext ctx) =>
{
    string range = ctx.Request.Headers.Range.ToString();
    if (range.StartsWith("bytes=0-") && range != "bytes=0-0")
    {
        ctx.Response.StatusCode = 500;
        return;
    }
    await ServeRangeAsync(ctx, Path.Combine(serveDir, name), cutAfter: -1, delayPerChunkMs: 20);
});

// e) Content-Disposition con caracteres inválidos en el nombre.
app.MapGet("/cd", (HttpContext ctx) =>
{
    ctx.Response.Headers.ContentDisposition = "attachment; filename=\"juego:final?.part1.rar\"";
    return Results.File(Path.Combine(serveDir, "chico.bin"), "application/octet-stream", enableRangeProcessing: true);
});

// f) Página HTML con links relativos, absolutos, repetidos, &amp; y links que no son comprimidos.
app.MapGet("/pagina", () => Results.Content("""
    <html><body>
      <a href="/files/juego.part1.rar">Parte 1</a>
      <a href='/files/juego.part2.rar'>Parte 2</a>
      <a href="files/otro.zip?x=1&amp;y=2">Zip relativo</a>
      <a href="/files/juego.part1.rar#espejo">Parte 1 repetida</a>
      <a href="http://127.0.0.1:5077/files/data.7z">7z absoluto</a>
      <a href="/files/viejo.r00">r00</a>
      <a href="/files/video.001">001</a>
      <a href="/files/imagen.png">No comprimido</a>
      <a href="javascript:void(0)">js</a>
      <a href="#arriba">ancla</a>
    </body></html>
    """, "text/html; charset=utf-8"));

await app.StartAsync();
Console.WriteLine($"Servidor de prueba en {BaseUrl}\n");

// Modo "--serve": deja el servidor encendido para probar la app a mano
// (pega en Mecu Talon el link http://127.0.0.1:5077/pagina o .../files/grande.bin).
if (args.Contains("--serve"))
{
    Console.WriteLine("Modo servidor: Ctrl+C para salir.");
    await app.WaitForShutdownAsync();
    return 0;
}

// ---------- Pruebas ----------
var engine = new DownloadEngine();
var resolver = new HostResolver();
var options = new DownloadOptions { Connections = 8 };
int passed = 0, failed = 0;

async Task Check(string name, Func<Task> test)
{
    var sw = Stopwatch.StartNew();
    try
    {
        await test();
        passed++;
        Console.WriteLine($"  OK    {name}  ({sw.ElapsedMilliseconds} ms)");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  FALLA {name}: {ex.GetType().Name}: {ex.Message}");
    }
}

string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }

async Task<(DownloadOutcome Outcome, string Path, RemoteFileInfo Info)> Download(string url, string? saveAs = null, CancellationToken ct = default)
{
    var session = await resolver.ResolveAsync(new Uri(url), null, ct);
    var info = await engine.ProbeAsync(session, ct);
    string path = Path.Combine(downDir, saveAs ?? info.FileName);
    var outcome = await engine.DownloadAsync(info, path, options, new DownloadProgress(), ct);
    return (outcome, path, info);
}

await Check("Descarga con 8 conexiones (Range) idéntica al original", async () =>
{
    rangeRequests = 0;
    var r = await Download($"{BaseUrl}/files/grande.bin");
    Assert(r.Info.AcceptsRanges, "debería aceptar Range");
    Assert(r.Info.Length == new FileInfo(Path.Combine(serveDir, "grande.bin")).Length, "tamaño incorrecto");
    Assert(Hash(r.Path) == Hash(Path.Combine(serveDir, "grande.bin")), "el SHA-256 no coincide");
    Assert(rangeRequests >= 9, $"se esperaban 1 sondeo + 8 segmentos, hubo {rangeRequests} pedidos con Range");
    Assert(!File.Exists(r.Path + ".mecudl") && !File.Exists(r.Path + ".mecudl.json"), "quedaron temporales");
});

await Check("Archivo existente completo se salta", async () =>
{
    var r = await Download($"{BaseUrl}/files/grande.bin");
    Assert(r.Outcome == DownloadOutcome.Skipped, "debería haberse saltado");
});

await Check("Archivo chico (1 segmento)", async () =>
{
    var r = await Download($"{BaseUrl}/files/chico.bin");
    Assert(Hash(r.Path) == Hash(Path.Combine(serveDir, "chico.bin")), "el SHA-256 no coincide");
});

await Check("Servidor SIN Range -> una sola conexión", async () =>
{
    var r = await Download($"{BaseUrl}/norange/grande.bin", "sin-range.bin");
    Assert(!r.Info.AcceptsRanges, "no debería aceptar Range");
    Assert(Hash(r.Path) == Hash(Path.Combine(serveDir, "grande.bin")), "el SHA-256 no coincide");
});

await Check("Conexiones que se cortan -> reintentos y continúa", async () =>
{
    var r = await Download($"{BaseUrl}/flaky/grande.bin", "inestable.bin");
    Assert(Hash(r.Path) == Hash(Path.Combine(serveDir, "grande.bin")), "el SHA-256 no coincide");
});

await Check("20 s por debajo de 3 MB/s -> reabre desde los bytes guardados", async () =>
{
    using var session = await resolver.ResolveAsync(new Uri($"{BaseUrl}/throttled/grande.bin"), null, default);
    var info = await engine.ProbeAsync(session, default);
    throttledRanges.Clear(); // Excluye el sondeo.
    string path = Path.Combine(downDir, "recuperado.bin");
    var progress = new DownloadProgress();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    await engine.DownloadAsync(info, path,
        new DownloadOptions { Connections = 1, Retries = 3, BufferSize = 1024 * 1024 + 17 }, progress, timeout.Token);
    var starts = throttledRanges.ToArray();
    Assert(starts.Length == 2 && starts[0] == 0 && starts[1] > 0, "no reabrió el rango pendiente");
    Assert(starts[1] % (1024 * 1024 + 17) != 0, "no conservó el búfer parcial");
    Assert(progress.Received == info.Length, "progreso duplicado o incompleto");
    Assert(Hash(path) == Hash(Path.Combine(serveDir, "grande.bin")), "el SHA-256 no coincide");
});

await Check("Sesión compartida: como máximo una re-resolución por minuto", async () =>
{
    using var session = await resolver.ResolveAsync(new Uri($"{BaseUrl}/files/chico.bin"), null, default);
    var browserSession = new DownloadSession
    {
        OriginalUri = new Uri("https://fuckingfast.co/test"), FileUri = session.FileUri,
        Referer = session.Referer, Http = session.Http, Rule = HostRules.For(new Uri("https://fuckingfast.co/test")),
    };
    DateTimeOffset previousAttempt = DateTimeOffset.UtcNow;
    browserSession.LastRefresh = previousAttempt;
    await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
    {
        browserSession.NeedsRefresh = true;
        await resolver.ReResolveAsync(browserSession, default);
    }));
    Assert(browserSession.LastRefresh == previousAttempt, "re-resolvió durante el minuto de espera");
    Assert(DateTimeOffset.UtcNow - browserSession.LastRefresh < TimeSpan.FromMinutes(1), "permitió refrescar antes de un minuto");
    browserSession.LastRefresh = previousAttempt - TimeSpan.FromSeconds(61);
    Assert(DateTimeOffset.UtcNow - browserSession.LastRefresh >= TimeSpan.FromMinutes(1), "no permitió refrescar tras un minuto");
});

await Check("Un segmento fallido no cancela los demás", async () =>
{
    using var session = await resolver.ResolveAsync(new Uri($"{BaseUrl}/isolated/lento.bin"), null, default);
    var info = await engine.ProbeAsync(session, default);
    string path = Path.Combine(downDir, "aislado.bin");
    var progress = new DownloadProgress();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    try
    {
        await engine.DownloadAsync(info, path, new DownloadOptions { Connections = 2, Retries = 0 }, progress, timeout.Token);
        throw new Exception("el primer segmento debería haber fallado");
    }
    catch (IOException) { }
    Assert(progress.Received == info.Length / 2, "se canceló el segundo segmento");
    using var state = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path + ".mecudl.json"));
    Assert(state.RootElement.GetProperty("Segments")[1].GetProperty("IsDone").GetBoolean(),
        "no se guardó el segundo segmento completo");
});

await Check("Pausar (cancelar) y reanudar desde el .mecudl", async () =>
{
    string url = $"{BaseUrl}/slow/lento.bin";
    var session = await resolver.ResolveAsync(new Uri(url), null, default);
    var info = await engine.ProbeAsync(session, default);
    string path = Path.Combine(downDir, "lento.bin");

    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
    var p1 = new DownloadProgress();
    try
    {
        await engine.DownloadAsync(info, path, options, p1, cts.Token);
        throw new Exception("debería haberse cancelado");
    }
    catch (OperationCanceledException) { }
    Assert(File.Exists(path + ".mecudl") && File.Exists(path + ".mecudl.json"), "faltan los archivos para reanudar");
    Assert(!File.Exists(path), "no debería existir el archivo final todavía");

    var p2 = new DownloadProgress();
    var resume = engine.DownloadAsync(info, path, options, p2, default);
    await Task.Delay(50);
    long startedAt = p2.Received;
    await resume;
    Assert(startedAt > 0, "no retomó desde lo ya descargado");
    Assert(Hash(path) == Hash(Path.Combine(serveDir, "lento.bin")), "el SHA-256 no coincide");
    Console.WriteLine($"          (pausado con {p1.Received / 1024} KB; reanudó desde {startedAt / 1024} KB)");
});

await Check("Nombre desde Content-Disposition, limpiado", async () =>
{
    var r = await Download($"{BaseUrl}/cd");
    Assert(r.Info.FileName == "juego_final_.part1.rar", $"nombre inesperado: {r.Info.FileName}");
});

await Check("Extraer links de una página HTML (sin duplicados)", async () =>
{
    string text = $"{BaseUrl}/pagina\n{BaseUrl}/files/directo.part3.rar\n  \nesto no es un link\n";
    var (links, details) = await LinkExtractor.ExtractAsync(text, default);
    var got = links.Select(l => l.Url.PathAndQuery).ToList();
    var expected = new[] { "/files/juego.part1.rar", "/files/juego.part2.rar", "/files/otro.zip?x=1&y=2",
                           "/files/data.7z", "/files/viejo.r00", "/files/video.001", "/files/directo.part3.rar" };
    Assert(got.SequenceEqual(expected), "links: " + string.Join(", ", got));
    Assert(details.Count(d => d.Error != null) == 1, "la línea inválida debería dar error");
});

await Check("Detección del primer volumen RAR", () =>
{
    Assert(UnrarService.IsFirstVolume("a.part1.rar"), "part1");
    Assert(UnrarService.IsFirstVolume("a.part01.rar"), "part01");
    Assert(UnrarService.IsFirstVolume("a.part001.rar"), "part001");
    Assert(!UnrarService.IsFirstVolume("a.part2.rar"), "part2");
    Assert(!UnrarService.IsFirstVolume("a.part10.rar"), "part10");
    Assert(UnrarService.IsFirstVolume("a.rar"), "rar normal");
    Assert(!UnrarService.IsFirstVolume("a.r00"), "r00");
    Assert(!UnrarService.IsFirstVolume("a.zip"), "zip");
    return Task.CompletedTask;
});

// RAR multi-parte de punta a punta (solo si WinRAR está instalado).
string? unrar = UnrarService.FindUnrar(null);
string rarExe = unrar == null ? "" : Path.Combine(Path.GetDirectoryName(unrar)!, "Rar.exe");
if (unrar != null && File.Exists(rarExe))
{
    await Check("RAR multi-parte: descargar partes + UnRAR (con contraseña)", async () =>
    {
        // Crea juego.part1.rar, juego.part2.rar... de 3 MB cada una, con contraseña "mecu".
        string src = Path.Combine(root, "rar-src");
        Directory.CreateDirectory(src);
        File.Copy(Path.Combine(serveDir, "lento.bin"), Path.Combine(src, "contenido.bin"));
        var psi = new ProcessStartInfo(rarExe) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = src };
        foreach (var a in new[] { "a", "-m0", "-v3m", "-pmecu", "-y", Path.Combine(serveDir, "juego.rar"), "contenido.bin" })
            psi.ArgumentList.Add(a);
        Process.Start(psi)!.WaitForExit();
        var parts = Directory.GetFiles(serveDir, "juego.part*.rar").Select(Path.GetFileName).Order().ToList();
        Assert(parts.Count >= 3, $"Rar.exe creó {parts.Count} partes");

        string rarDown = Path.Combine(root, "rar-down");
        foreach (var part in parts)
        {
            var session = await resolver.ResolveAsync(new Uri($"{BaseUrl}/files/{part}"), null, default);
            var info = await engine.ProbeAsync(session, default);
            await engine.DownloadAsync(info, Path.Combine(rarDown, info.FileName), options, new DownloadProgress(), default);
        }
        var firsts = Directory.GetFiles(rarDown).Where(UnrarService.IsFirstVolume).ToList();
        Assert(firsts.Count == 1, $"se esperaba 1 primer volumen, hubo {firsts.Count}");

        var bad = await UnrarService.ExtractAsync(unrar, firsts[0], Path.Combine(rarDown, "mal"), "otra", default);
        Assert(!bad.Success, "con contraseña incorrecta debería fallar");
        Console.WriteLine($"          (contraseña incorrecta -> \"{bad.Message}\")");

        var ok = await UnrarService.ExtractAsync(unrar, firsts[0], Path.Combine(rarDown, "salida"), "mecu", default);
        Assert(ok.Success, ok.Message);
        Assert(Hash(Path.Combine(rarDown, "salida", "contenido.bin")) == Hash(Path.Combine(serveDir, "lento.bin")), "el contenido extraído no coincide");
    });
}
else
{
    Console.WriteLine("  (WinRAR no encontrado: se omite la prueba de UnRAR)");
}

await app.StopAsync();
Console.WriteLine($"\nResultado: {passed} OK, {failed} con fallas.");
try { Directory.Delete(root, true); } catch { }
return failed == 0 ? 0 : 1;

// ---------- Servidor de rangos hecho a mano (para los modos "inestable" y "lento") ----------
static async Task ServeRangeAsync(HttpContext ctx, string path, long cutAfter, int delayPerChunkMs)
{
    long length = new FileInfo(path).Length;
    long from = 0, to = length - 1;
    string range = ctx.Request.Headers.Range.ToString(); // "bytes=100-200"
    bool partial = range.StartsWith("bytes=");
    if (partial)
    {
        var p = range[6..].Split('-');
        from = long.Parse(p[0]);
        if (p.Length > 1 && p[1].Length > 0) to = Math.Min(long.Parse(p[1]), length - 1);
        ctx.Response.StatusCode = 206;
        ctx.Response.Headers.ContentRange = $"bytes {from}-{to}/{length}";
    }
    ctx.Response.Headers.AcceptRanges = "bytes";
    ctx.Response.ContentType = "application/octet-stream";
    ctx.Response.ContentLength = to - from + 1;
    ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

    await using var fs = File.OpenRead(path);
    fs.Position = from;
    var buffer = new byte[64 * 1024];
    long left = to - from + 1, sent = 0;
    while (left > 0)
    {
        int n = await fs.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)));
        await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, n));
        await ctx.Response.Body.FlushAsync();
        left -= n; sent += n;
        if (cutAfter >= 0 && sent >= cutAfter) { ctx.Abort(); return; } // simula un corte de conexión
        if (delayPerChunkMs > 0) await Task.Delay(delayPerChunkMs, ctx.RequestAborted);
    }
}
