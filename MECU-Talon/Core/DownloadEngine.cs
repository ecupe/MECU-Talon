using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MecuTalon.Core;

// =====================================================================================
//  MOTOR DE DESCARGA
//  No sabe nada de la interfaz: recibe una URL, descarga y va sumando bytes en un objeto
//  DownloadProgress que la interfaz lee cada ~500 ms con un timer.
// =====================================================================================

/// <summary>Lo que averiguamos del archivo remoto antes de descargarlo.</summary>
public sealed class RemoteFileInfo
{
    public required Uri OriginalUri { get; init; }
    /// <summary>URL final después de seguir redirecciones (se usa para descargar).</summary>
    public required Uri FinalUri { get; init; }
    /// <summary>Tamaño en bytes, o null si el servidor no lo dice.</summary>
    public long? Length { get; init; }
    /// <summary>¿El servidor acepta pedir trozos con HTTP Range?</summary>
    public bool AcceptsRanges { get; init; }
    public required string FileName { get; init; }
    public string? ContentType { get; init; }
}

/// <summary>Contadores compartidos entre el motor (escribe) y la interfaz (lee).</summary>
public sealed class DownloadProgress
{
    private long _received;
    private int _connections;

    /// <summary>Bytes recibidos hasta ahora (thread-safe).</summary>
    public long Received => Interlocked.Read(ref _received);

    /// <summary>Tamaño total o -1 si no se conoce.</summary>
    public long Total { get; internal set; } = -1;

    /// <summary>Conexiones abiertas en este momento.</summary>
    public int ActiveConnections => Volatile.Read(ref _connections);

    internal void Add(long bytes) => Interlocked.Add(ref _received, bytes);
    internal void Set(long bytes) => Interlocked.Exchange(ref _received, bytes);
    internal void ConnectionOpened() => Interlocked.Increment(ref _connections);
    internal void ConnectionClosed() => Interlocked.Decrement(ref _connections);
}

/// <summary>Opciones de una descarga.</summary>
public sealed class DownloadOptions
{
    /// <summary>Conexiones (segmentos) por archivo.</summary>
    public int Connections { get; init; } = 8;
    /// <summary>Reintentos por segmento antes de rendirse.</summary>
    public int Retries { get; init; } = 3;
    /// <summary>Tamaño del buffer de cada conexión (~1 MB).</summary>
    public int BufferSize { get; init; } = 1024 * 1024;
    /// <summary>No partimos en trozos más chicos que esto (no vale la pena).</summary>
    public long MinSegmentSize { get; init; } = 1024 * 1024;
    /// <summary>Si no llega ningún dato en este tiempo, se considera cortado y se reintenta.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

public enum DownloadOutcome
{
    Completed,
    /// <summary>El archivo ya existía completo: no se descargó.</summary>
    Skipped,
}

/// <summary>
/// Un único HttpClient para todo el programa. Crear uno por descarga agota los sockets,
/// por eso se comparte (es thread-safe).
/// </summary>
public static class Http
{
    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            // Sin descompresión automática: con Range necesitamos los bytes exactos del archivo.
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            // Renueva conexiones cada tanto (por si cambia el DNS del servidor).
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 256,
        };

        var client = new HttpClient(handler)
        {
            // Sin timeout global: una descarga grande puede durar horas.
            // Los cortes se detectan con StallTimeout (sin datos durante X segundos).
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MECU-Talon/1.0");
        return client;
    }
}

public sealed class DownloadEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    // ---------------------------------------------------------------------------------
    //  1) SONDEO: averiguar tamaño, nombre y si acepta Range
    // ---------------------------------------------------------------------------------

    /// <summary>
    /// Pide solo el primer byte (Range: bytes=0-0). Si responde 206 sabemos que acepta Range
    /// y el tamaño total viene en Content-Range. Si responde 200, no acepta Range.
    /// </summary>
    public async Task<RemoteFileInfo> ProbeAsync(Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(0, 0);

        // ResponseHeadersRead = no descargar el cuerpo, solo leer las cabeceras.
        using var response = await Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"El servidor respondió HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);

        Uri finalUri = response.RequestMessage?.RequestUri ?? uri;
        var headers = response.Content.Headers;

        long? length;
        bool acceptsRanges;
        if (response.StatusCode == HttpStatusCode.PartialContent && headers.ContentRange?.Length is long total)
        {
            length = total;
            acceptsRanges = true;
        }
        else
        {
            length = headers.ContentLength;
            acceptsRanges = false;
        }

        return new RemoteFileInfo
        {
            OriginalUri = uri,
            FinalUri = finalUri,
            Length = length,
            AcceptsRanges = acceptsRanges,
            FileName = FileNameHelper.GetFileName(headers.ContentDisposition, finalUri),
            ContentType = headers.ContentType?.MediaType,
        };
    }

    // ---------------------------------------------------------------------------------
    //  2) DESCARGA
    // ---------------------------------------------------------------------------------

    /// <summary>
    /// Descarga el archivo a <paramref name="finalPath"/>. Mientras tanto usa "archivo.ext.mecudl"
    /// y al terminar lo renombra. Si se cancela, deja el .mecudl para poder reanudar.
    /// </summary>
    public async Task<DownloadOutcome> DownloadAsync(RemoteFileInfo info, string finalPath, DownloadOptions options,
                                                     DownloadProgress progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);

        // ¿Ya existe completo? Entonces lo saltamos.
        if (File.Exists(finalPath))
        {
            long existing = new FileInfo(finalPath).Length;
            if (info.Length is null || existing == info.Length)
            {
                progress.Total = existing;
                progress.Set(existing);
                return DownloadOutcome.Skipped;
            }
            // Si el tamaño no coincide, se vuelve a descargar y se reemplaza al final.
        }

        string tempPath = finalPath + ".mecudl";
        string statePath = tempPath + ".json";

        if (info.AcceptsRanges && info.Length is long total && total > 0)
            await DownloadSegmentedAsync(info, total, tempPath, statePath, options, progress, ct);
        else
            await DownloadSingleAsync(info, tempPath, options, progress, ct);

        // Todo bien: el temporal pasa a ser el archivo final.
        File.Move(tempPath, finalPath, overwrite: true);
        TryDelete(statePath);
        return DownloadOutcome.Completed;
    }

    // ----- Descarga en varios segmentos (HTTP Range) -----------------------------------

    /// <summary>Un trozo del archivo: [Start, End] (End incluido) y cuánto ya está escrito en disco.</summary>
    private sealed class Segment
    {
        public long Start { get; set; }
        public long End { get; set; }
        public long Written { get; set; }
        public long Length => End - Start + 1;
        public bool IsDone => Written >= Length;
    }

    /// <summary>Lo que se guarda en "archivo.mecudl.json" para poder reanudar.</summary>
    private sealed class ResumeState
    {
        public string Url { get; set; } = "";
        public long Length { get; set; }
        public List<Segment> Segments { get; set; } = new();
    }

    private async Task DownloadSegmentedAsync(RemoteFileInfo info, long total, string tempPath, string statePath,
                                              DownloadOptions options, DownloadProgress progress, CancellationToken ct)
    {
        // Si hay una descarga a medias del mismo archivo, la retomamos.
        ResumeState state = LoadState(statePath, tempPath, info, total) ?? CreateState(info, total, options);

        progress.Total = total;
        progress.Set(state.Segments.Sum(s => s.Written));

        // Abrimos el archivo una sola vez. RandomAccess.WriteAsync permite que cada segmento
        // escriba en su posición sin pisarse con los demás.
        using SafeFileHandle handle = File.OpenHandle(tempPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                                      FileShare.Read, FileOptions.Asynchronous);
        if (RandomAccess.GetLength(handle) != total)
            RandomAccess.SetLength(handle, total); // reserva el espacio de una vez

        // Si un segmento falla del todo, cancelamos los demás con este token.
        using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Guardado periódico del progreso (cada 2 s) para no perder mucho si se cierra el programa.
        using var saverCts = new CancellationTokenSource();
        Task saver = PeriodicSaveAsync(state, statePath, saverCts.Token);

        var tasks = state.Segments
            .Where(s => !s.IsDone)
            .Select(s => RunSegmentAsync(info, s, handle, options, progress, failCts))
            .ToList();

        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // Si hubo un error "de verdad" (no una cancelación), mostramos ese y no el genérico.
            var realError = tasks.Where(t => t.IsFaulted)
                                 .SelectMany(t => t.Exception!.InnerExceptions)
                                 .FirstOrDefault(e => e is not OperationCanceledException);
            if (realError != null && !ct.IsCancellationRequested)
                throw realError;
            throw;
        }
        finally
        {
            saverCts.Cancel();
            try { await saver; } catch { /* ignorar */ }
            SaveState(state, statePath); // guarda el estado final (útil si se pausó)
        }

        if (state.Segments.Any(s => !s.IsDone))
            throw new IOException("La descarga terminó incompleta.");
    }

    /// <summary>Descarga un segmento con reintentos automáticos (continúa desde donde se cortó).</summary>
    private async Task RunSegmentAsync(RemoteFileInfo info, Segment seg, SafeFileHandle handle, DownloadOptions options,
                                       DownloadProgress progress, CancellationTokenSource failCts)
    {
        CancellationToken token = failCts.Token;
        int attempt = 0;
        while (true)
        {
            try
            {
                await DownloadSegmentOnceAsync(info, seg, handle, options, progress, token);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw; // el usuario pausó/detuvo (o falló otro segmento): no reintentar
            }
            catch (Exception) when (attempt < options.Retries)
            {
                attempt++;
                // Espera un poco más en cada intento (1 s, 2 s, 3 s) y vuelve a pedir desde Start + Written.
                await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }
            catch
            {
                failCts.Cancel(); // agotamos los reintentos: paramos los demás segmentos
                throw;
            }
        }
    }

    private static async Task DownloadSegmentOnceAsync(RemoteFileInfo info, Segment seg, SafeFileHandle handle,
                                                       DownloadOptions options, DownloadProgress progress, CancellationToken token)
    {
        long from = seg.Start + seg.Written;
        if (from > seg.End) return;

        // stallCts se "reinicia" antes de cada lectura: si pasan X segundos sin datos, se cancela.
        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        stallCts.CancelAfter(options.StallTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, info.FinalUri);
        request.Headers.Range = new RangeHeaderValue(from, seg.End);

        using var response = await Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stallCts.Token);
        if (response.StatusCode != HttpStatusCode.PartialContent)
            throw new IOException($"Se esperaba HTTP 206 (Range) y llegó {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentRange?.From is long gotFrom && gotFrom != from)
            throw new IOException("El servidor devolvió un rango distinto al pedido.");

        progress.ConnectionOpened();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(options.BufferSize);
        int filled = 0;  // bytes en el buffer que todavía no se escribieron a disco
        long pos = from; // posición en el archivo donde va el inicio del buffer
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(stallCts.Token);

            while (true)
            {
                long remaining = seg.End - (pos + filled) + 1;
                if (remaining <= 0) break;

                int toRead = (int)Math.Min(buffer.Length - filled, remaining);
                stallCts.CancelAfter(options.StallTimeout);
                int read = await stream.ReadAsync(buffer.AsMemory(filled, toRead), stallCts.Token);
                if (read == 0) break; // el servidor cerró la conexión

                filled += read;
                progress.Add(read);

                // Escribimos a disco cuando el buffer (~1 MB) se llena: menos escrituras = más rápido.
                if (filled == buffer.Length)
                {
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, filled), pos, token);
                    pos += filled;
                    seg.Written += filled;
                    filled = 0;
                }
            }

            if (filled > 0)
            {
                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, filled), pos, token);
                seg.Written += filled;
                filled = 0;
            }
        }
        catch
        {
            // Se cortó (pausa, error o conexión caída). Lo que ya está en el buffer son bytes
            // válidos: los guardamos para no volver a bajarlos al reanudar o reintentar.
            if (filled > 0)
            {
                try
                {
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, filled), pos, CancellationToken.None);
                    seg.Written += filled;
                }
                catch
                {
                    progress.Add(-filled); // no se pudo escribir: se descuenta y se vuelve a pedir
                }
            }
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            progress.ConnectionClosed();
        }

        if (!seg.IsDone)
            throw new IOException("La conexión se cortó antes de terminar el segmento.");
    }

    // ----- Descarga con una sola conexión (servidor sin Range o tamaño desconocido) -----

    private static async Task DownloadSingleAsync(RemoteFileInfo info, string tempPath, DownloadOptions options,
                                                  DownloadProgress progress, CancellationToken ct)
    {
        progress.Total = info.Length ?? -1;
        int attempt = 0;
        while (true)
        {
            try
            {
                // Sin Range no se puede continuar a la mitad: cada intento empieza de cero.
                progress.Set(0);
                await DownloadSingleOnceAsync(info, tempPath, options, progress, ct);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception) when (attempt < options.Retries)
            {
                attempt++;
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }

    private static async Task DownloadSingleOnceAsync(RemoteFileInfo info, string tempPath, DownloadOptions options,
                                                      DownloadProgress progress, CancellationToken ct)
    {
        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stallCts.CancelAfter(options.StallTimeout);

        using var response = await Http.Client.GetAsync(info.FinalUri, HttpCompletionOption.ResponseHeadersRead, stallCts.Token);
        response.EnsureSuccessStatusCode();

        progress.ConnectionOpened();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(options.BufferSize);
        long written = 0;
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(stallCts.Token);
            // bufferSize: 1 = sin buffer interno de FileStream (ya tenemos el nuestro de ~1 MB).
            await using var file = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.Asynchronous);

            int filled = 0;
            while (true)
            {
                stallCts.CancelAfter(options.StallTimeout);
                int read = await stream.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), stallCts.Token);
                if (read == 0) break;
                filled += read;
                progress.Add(read);

                if (filled == buffer.Length)
                {
                    await file.WriteAsync(buffer.AsMemory(0, filled), ct);
                    written += filled;
                    filled = 0;
                }
            }
            if (filled > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, filled), ct);
                written += filled;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            progress.ConnectionClosed();
        }

        if (info.Length is long expected && written != expected)
            throw new IOException($"Se recibieron {written} de {expected} bytes.");
        progress.Total = written;
    }

    // ----- Estado para reanudar ---------------------------------------------------------

    private static ResumeState CreateState(RemoteFileInfo info, long total, DownloadOptions options)
    {
        // Cantidad de segmentos: las conexiones pedidas, pero sin trozos menores a MinSegmentSize.
        long maxByMinSize = Math.Max(1, total / options.MinSegmentSize);
        int count = (int)Math.Clamp(maxByMinSize, 1, Math.Max(1, options.Connections));

        var state = new ResumeState { Url = info.OriginalUri.ToString(), Length = total };
        long size = total / count;
        for (int i = 0; i < count; i++)
        {
            long start = i * size;
            long end = i == count - 1 ? total - 1 : start + size - 1;
            state.Segments.Add(new Segment { Start = start, End = end });
        }
        return state;
    }

    private static ResumeState? LoadState(string statePath, string tempPath, RemoteFileInfo info, long total)
    {
        try
        {
            if (!File.Exists(statePath) || !File.Exists(tempPath)) return null;
            var state = JsonSerializer.Deserialize<ResumeState>(File.ReadAllText(statePath), JsonOpts);
            // Solo se reanuda si es el mismo link y el mismo tamaño.
            if (state == null || state.Length != total || state.Url != info.OriginalUri.ToString() || state.Segments.Count == 0)
                return null;
            return state;
        }
        catch
        {
            return null; // archivo de estado dañado: se empieza de cero
        }
    }

    private static void SaveState(ResumeState state, string statePath)
    {
        try
        {
            // Se escribe a un temporal y se reemplaza, para no dejar el JSON a medias.
            string tmp = statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts));
            File.Move(tmp, statePath, overwrite: true);
        }
        catch { /* no es grave: como mucho se re-descarga un poco */ }
    }

    private static async Task PeriodicSaveAsync(ResumeState state, string statePath, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct))
            SaveState(state, statePath);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
