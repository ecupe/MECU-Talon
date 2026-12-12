using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace MecuTalon.Core;

// =====================================================================================
//  MOTOR DE DESCARGA
//  No sabe nada de la interfaz: recibe una sesión ya resuelta, descarga y va sumando bytes
//  en un DownloadProgress que la interfaz lee cada ~500 ms con un timer.
// =====================================================================================

/// <summary>Lo que averiguamos del archivo remoto antes de descargarlo.</summary>
public sealed class RemoteFileInfo
{
    public required DownloadSession Session { get; init; }
    public required Uri OriginalUri { get; init; }
    /// <summary>URL final (se actualiza si el link firmado caduca y se pide otro).</summary>
    public required Uri FinalUri { get; set; }
    public long? Length { get; init; }
    public bool AcceptsRanges { get; init; }
    public required string FileName { get; init; }
    public string? ContentType { get; init; }
}

/// <summary>Contadores compartidos entre el motor (escribe) y la interfaz (lee).</summary>
public sealed class DownloadProgress
{
    private long _received;
    private int _connections;

    public long Received => Interlocked.Read(ref _received);
    public long Total { get; internal set; } = -1;
    public int ActiveConnections => Volatile.Read(ref _connections);

    internal void Add(long bytes) => Interlocked.Add(ref _received, bytes);
    internal void Set(long bytes) => Interlocked.Exchange(ref _received, bytes);
    internal void ConnectionOpened() => Interlocked.Increment(ref _connections);
    internal void ConnectionClosed() => Interlocked.Decrement(ref _connections);
}

/// <summary>Opciones de una descarga.</summary>
public sealed class DownloadOptions
{
    public int Connections { get; init; } = 8;
    public int Retries { get; init; } = 3;
    public int BufferSize { get; init; } = 1024 * 1024;
    public long MinSegmentSize { get; init; } = 1024 * 1024;
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

public enum DownloadOutcome
{
    Completed,
    Skipped,
}

/// <summary>Cliente genérico para lo que no necesite sesión (compatibilidad).</summary>
public static class Http
{
    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 256,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(ChromeProfile.UserAgent);
        return client;
    }
}

public sealed class DownloadEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    // fuckingfast manda Content-Range mal formado; se lee a mano.
    private static readonly Regex ContentRangeRegex = new(@"bytes\s+(\d+)-(\d+)/(\d+|\*)", RegexOptions.IgnoreCase);

    private readonly HostResolver _resolver = new();

    // ---------------------------------------------------------------------------------
    //  1) SONDEO
    // ---------------------------------------------------------------------------------

    public async Task<RemoteFileInfo> ProbeAsync(DownloadSession session, CancellationToken ct)
    {
        using var request = session.Http.Request(HttpMethod.Get, session.FileUri);
        request.Headers.Range = new RangeHeaderValue(0, 0);

        using var response = await session.Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"El servidor respondió HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);

        var headers = response.Content.Headers;
        long? length = null;
        bool acceptsRanges = false;

        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            acceptsRanges = true;
            var m = ContentRangeRegex.Match(headers.ContentRange?.ToString() ?? "");
            if (m.Success && m.Groups[3].Value != "*" && long.TryParse(m.Groups[3].Value, out long total))
                length = total;
        }
        else
        {
            length = headers.ContentLength;
        }

        return new RemoteFileInfo
        {
            Session = session,
            OriginalUri = session.OriginalUri,
            FinalUri = session.FileUri,
            Length = length,
            AcceptsRanges = acceptsRanges && length is > 0,
            FileName = FileNameHelper.GetFileName(headers.ContentDisposition, session.FileUri, session.OriginalUri),
            ContentType = headers.ContentType?.MediaType,
        };
    }

    // ---------------------------------------------------------------------------------
    //  2) DESCARGA
    // ---------------------------------------------------------------------------------

    public async Task<DownloadOutcome> DownloadAsync(RemoteFileInfo info, string finalPath, DownloadOptions options,
                                                     DownloadProgress progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);

        if (File.Exists(finalPath))
        {
            long existing = new FileInfo(finalPath).Length;
            if (info.Length is null || existing == info.Length)
            {
                progress.Total = existing;
                progress.Set(existing);
                return DownloadOutcome.Skipped;
            }
        }

        string tempPath = finalPath + ".mecudl";
        string statePath = tempPath + ".json";

        // Nunca más conexiones de las que el host tolera.
        int maxConnections = Math.Min(options.Connections, info.Session.Rule.MaxConnections);
        if (info.Session.Rule.SingleConnection) maxConnections = 1;

        if (info.AcceptsRanges && info.Length is long total && total > 0)
            await DownloadSegmentedAsync(info, total, tempPath, statePath, options, maxConnections, progress, ct);
        else
            await DownloadSingleAsync(info, tempPath, options, progress, ct);

        File.Move(tempPath, finalPath, overwrite: true);
        TryDelete(statePath);
        return DownloadOutcome.Completed;
    }

    private sealed class Segment
    {
        public double SpeedBytesPerSecond;
        public long LastReadTimestamp;
        public long Start { get; set; }
        public long End { get; set; }
        public long Written { get; set; }
        public long Length => End - Start + 1;
        public bool IsDone => Written >= Length;
    }

    private sealed class ResumeState
    {
        public string Url { get; set; } = "";
        public long Length { get; set; }
        public List<Segment> Segments { get; set; } = new();
    }

    private async Task DownloadSegmentedAsync(RemoteFileInfo info, long total, string tempPath, string statePath,
                                              DownloadOptions options, int maxConnections, DownloadProgress progress,
                                              CancellationToken ct)
    {
        ResumeState state = LoadState(statePath, tempPath, info, total) ?? CreateState(info, total, options, maxConnections);

        progress.Total = total;
        progress.Set(state.Segments.Sum(s => s.Written));

        using SafeFileHandle handle = File.OpenHandle(tempPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                                      FileShare.Read, FileOptions.Asynchronous);
        if (RandomAccess.GetLength(handle) != total)
            RandomAccess.SetLength(handle, total);

        using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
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
            try { await saver; } catch { }
            SaveState(state, statePath);
        }

        if (state.Segments.Any(s => !s.IsDone))
            throw new IOException("La descarga terminó incompleta.");
    }

    private async Task RunSegmentAsync(RemoteFileInfo info, Segment seg, SafeFileHandle handle, DownloadOptions options,
                                       DownloadProgress progress, CancellationTokenSource failCts)
    {
        CancellationToken token = failCts.Token;
        int attempt = 0;
        while (true)
        {
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                Volatile.Write(ref seg.SpeedBytesPerSecond, 0);
                Interlocked.Exchange(ref seg.LastReadTimestamp, Stopwatch.GetTimestamp());
                long? slowSince = Stopwatch.GetTimestamp();
                Task download = DownloadSegmentOnceAsync(info, seg, handle, options, progress, attemptCts.Token);
                try
                {
                    while (!download.IsCompleted)
                    {
                        await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(1), attemptCts.Token));
                        if (download.IsCompleted) break;
                        token.ThrowIfCancellationRequested();

                        double speed = Stopwatch.GetElapsedTime(Interlocked.Read(ref seg.LastReadTimestamp)) >= TimeSpan.FromSeconds(2)
                            ? 0 : Volatile.Read(ref seg.SpeedBytesPerSecond);
                        if (speed >= 3 * 1024 * 1024)
                        {
                            slowSince = null;
                            continue;
                        }

                        slowSince ??= Stopwatch.GetTimestamp();
                        if (Stopwatch.GetElapsedTime(slowSince.Value) < TimeSpan.FromSeconds(20) ||
                            !info.Session.CanRefresh || seg.IsDone)
                            continue;

                        // Espera al vaciado del búfer antes de reabrir el rango pendiente.
                        attemptCts.Cancel();
                        try { await download; }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                        token.ThrowIfCancellationRequested();
                        info.Session.NeedsRefresh = true;
                        await _resolver.ReResolveAsync(info.Session, token);
                        info.FinalUri = info.Session.FileUri;
                        break;
                    }
                    if (attemptCts.IsCancellationRequested)
                        continue;
                    await download;
                }
                finally
                {
                    attemptCts.Cancel();
                    // No dejar una escritura activa si se cancela el supervisor.
                    try { await download; } catch { }
                }
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception) when (attempt < options.Retries)
            {
                attempt++;
                await Task.Delay(TimeSpan.FromSeconds(attempt), token);
            }
            catch
            {
                failCts.Cancel();
                throw;
            }
        }
    }

    private async Task DownloadSegmentOnceAsync(RemoteFileInfo info, Segment seg, SafeFileHandle handle,
                                                DownloadOptions options, DownloadProgress progress, CancellationToken token)
    {
        long from = seg.Start + seg.Written;
        if (from > seg.End) return;

        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        stallCts.CancelAfter(options.StallTimeout);

        using var request = info.Session.Http.Request(HttpMethod.Get, info.FinalUri);
        request.Headers.Range = new RangeHeaderValue(from, seg.End);

        using var response = await info.Session.Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stallCts.Token);

        // Link firmado caducado: se pide otro y el reintento continúa desde aquí.
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)
        {
            info.Session.NeedsRefresh = true;
            await _resolver.ReResolveAsync(info.Session, stallCts.Token);
            info.FinalUri = info.Session.FileUri;
            throw new IOException($"El host pidió un link nuevo ({(int)response.StatusCode}).");
        }

        if (response.StatusCode != HttpStatusCode.PartialContent)
            throw new IOException($"Se esperaba HTTP 206 (Range) y llegó {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentRange?.From is long gotFrom && gotFrom != from)
            throw new IOException("El servidor devolvió un rango distinto al pedido.");

        progress.ConnectionOpened();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(options.BufferSize);
        int filled = 0;
        long pos = from;
        long speedSampleStart = Stopwatch.GetTimestamp();
        long sampleBytes = 0;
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
                if (read == 0) break;

                filled += read;
                progress.Add(read);
                sampleBytes += read;
                long now = Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref seg.LastReadTimestamp, now);
                TimeSpan sampleDuration = Stopwatch.GetElapsedTime(speedSampleStart, now);
                if (sampleDuration >= TimeSpan.FromSeconds(1))
                {
                    Volatile.Write(ref seg.SpeedBytesPerSecond, sampleBytes / sampleDuration.TotalSeconds);
                    speedSampleStart = now;
                    sampleBytes = 0;
                }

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
            if (filled > 0)
            {
                try
                {
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, filled), pos, CancellationToken.None);
                    seg.Written += filled;
                }
                catch
                {
                    progress.Add(-filled);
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

    private async Task DownloadSingleAsync(RemoteFileInfo info, string tempPath, DownloadOptions options,
                                           DownloadProgress progress, CancellationToken ct)
    {
        progress.Total = info.Length ?? -1;
        int attempt = 0;
        while (true)
        {
            try
            {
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

    private async Task DownloadSingleOnceAsync(RemoteFileInfo info, string tempPath, DownloadOptions options,
                                               DownloadProgress progress, CancellationToken ct)
    {
        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stallCts.CancelAfter(options.StallTimeout);

        using var request = info.Session.Http.Request(HttpMethod.Get, info.FinalUri);
        using var response = await info.Session.Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stallCts.Token);

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)
        {
            info.Session.NeedsRefresh = true;
            await _resolver.ReResolveAsync(info.Session, stallCts.Token);
            info.FinalUri = info.Session.FileUri;
            throw new IOException($"El host pidió un link nuevo ({(int)response.StatusCode}).");
        }
        response.EnsureSuccessStatusCode();

        progress.ConnectionOpened();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(options.BufferSize);
        long written = 0;
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(stallCts.Token);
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

    private static ResumeState CreateState(RemoteFileInfo info, long total, DownloadOptions options, int maxConnections)
    {
        long maxByMinSize = Math.Max(1, total / options.MinSegmentSize);
        int count = (int)Math.Clamp(maxByMinSize, 1, Math.Max(1, maxConnections));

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
            if (state == null || state.Length != total || state.Url != info.OriginalUri.ToString() || state.Segments.Count == 0)
                return null;
            return state;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveState(ResumeState state, string statePath)
    {
        try
        {
            string tmp = statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts));
            File.Move(tmp, statePath, overwrite: true);
        }
        catch { }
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
