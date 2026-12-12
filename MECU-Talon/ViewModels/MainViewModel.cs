using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using MecuTalon.Core;

namespace MecuTalon.ViewModels;

/// <summary>
/// ViewModel de la ventana principal: la lista de descargas, los botones y la cola.
/// Todo lo de este archivo corre en el hilo de la interfaz; el trabajo pesado (red y disco)
/// se manda a otros hilos con Task.Run para que la ventana nunca se congele.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly DownloadEngine _engine = new();
    private readonly HostResolver _resolver = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _tickWatch = Stopwatch.StartNew();
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _runCts;
    private bool _pauseRequested;

    public MainViewModel()
    {
        Settings = AppSettings.Load();
        _downloadFolder = Settings.DownloadFolder;
        _extractWhenDone = Settings.ExtractWhenDone;

        AddLinksCommand = new RelayCommand(async () => await AddLinksAsync(), () => !IsAddingLinks && !string.IsNullOrWhiteSpace(LinksText));
        StartCommand = new RelayCommand(Start, () => !IsRunning && Items.Any(CanBeStarted));
        PauseResumeCommand = new RelayCommand(PauseOrResume, () => IsRunning || IsPaused);
        StopCommand = new RelayCommand(Stop, () => IsRunning || IsPaused);
        ClearFinishedCommand = new RelayCommand(ClearFinished, () => Items.Any(IsFinished));
        BrowseFolderCommand = new RelayCommand(BrowseFolder, () => !IsRunning);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        RemoveItemCommand = new RelayCommand(p => { if (p is DownloadItemViewModel i && !i.IsActive) Items.Remove(i); });
        CopyLinkCommand = new RelayCommand(p => { if (p is DownloadItemViewModel i) Clipboard.SetText(i.Url.AbsoluteUri); });

        // Timer de la interfaz: cada 500 ms se leen los contadores del motor y se actualizan los textos.
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    // =================================================================================
    //  Propiedades que muestra la ventana
    // =================================================================================

    public AppSettings Settings { get; private set; }

    public ObservableCollection<DownloadItemViewModel> Items { get; } = new();

    private string _linksText = "";
    /// <summary>El cuadro donde se pegan los links (uno por línea).</summary>
    public string LinksText { get => _linksText; set => Set(ref _linksText, value); }

    private string _downloadFolder;
    public string DownloadFolder
    {
        get => _downloadFolder;
        set
        {
            if (Set(ref _downloadFolder, value))
            {
                Settings.DownloadFolder = value;
                SaveSettings();
            }
        }
    }

    private bool _extractWhenDone;
    public bool ExtractWhenDone
    {
        get => _extractWhenDone;
        set
        {
            if (Set(ref _extractWhenDone, value))
            {
                Settings.ExtractWhenDone = value;
                SaveSettings();
            }
        }
    }

    private string _rarPassword = "";
    /// <summary>Contraseña opcional del RAR (no se guarda en disco).</summary>
    public string RarPassword { get => _rarPassword; set => Set(ref _rarPassword, value); }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set { if (Set(ref _isRunning, value)) OnPropertyChanged(nameof(PauseButtonText)); }
    }

    private bool _isPaused;
    public bool IsPaused
    {
        get => _isPaused;
        private set { if (Set(ref _isPaused, value)) OnPropertyChanged(nameof(PauseButtonText)); }
    }

    public string PauseButtonText => IsPaused ? "Reanudar" : "Pausar";

    private bool _isAddingLinks;
    public bool IsAddingLinks { get => _isAddingLinks; private set => Set(ref _isAddingLinks, value); }

    private string _totalSpeedText = "0.00 MB/s  ·  0.0 Mbps";
    public string TotalSpeedText { get => _totalSpeedText; private set => Set(ref _totalSpeedText, value); }

    // Velocidad total en grande (estilo Apple TV): el número y la unidad por separado.
    private string _totalMBText = "0,0";
    public string TotalMBText { get => _totalMBText; private set => Set(ref _totalMBText, value); }

    private string _totalMbpsText = "0 Mbps";
    public string TotalMbpsText { get => _totalMbpsText; private set => Set(ref _totalMbpsText, value); }

    /// <summary>Texto de la "isla" de la barra de título: la velocidad mientras descarga.</summary>
    private string _islandText = "Mecu Talon";
    public string IslandText { get => _islandText; private set => Set(ref _islandText, value); }

    private bool _hasActive;
    public bool HasActive { get => _hasActive; private set => Set(ref _hasActive, value); }

    private string _summaryText = "Pega links y presiona «Agregar».";
    public string SummaryText { get => _summaryText; private set => Set(ref _summaryText, value); }

    private string _messageText = "";
    /// <summary>Mensaje de la barra inferior (resultados de agregar links, extracción, errores).</summary>
    public string MessageText { get => _messageText; private set => Set(ref _messageText, value); }

    // =================================================================================
    //  Comandos (botones)
    // =================================================================================

    public RelayCommand AddLinksCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand PauseResumeCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand ClearFinishedCommand { get; }
    public RelayCommand BrowseFolderCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand RemoveItemCommand { get; }
    public RelayCommand CopyLinkCommand { get; }

    // ----- Agregar links ---------------------------------------------------------------

    private async Task AddLinksAsync()
    {
        IsAddingLinks = true;
        MessageText = "Analizando links…";
        try
        {
            string text = LinksText;
            // En otro hilo: puede tener que descargar páginas HTML.
            var (links, details) = await Task.Run(() => LinkExtractor.ExtractAsync(text, CancellationToken.None));

            var existing = new HashSet<string>(Items.Select(i => LinkExtractor.DedupeKey(i.Url)));
            int added = 0;
            foreach (var link in links)
            {
                if (!existing.Add(LinkExtractor.DedupeKey(link.Url))) continue; // ya estaba en la lista
                Items.Add(new DownloadItemViewModel(link.Url, link.Referer));
                added++;
            }

            var errors = details.Where(d => d.Error != null).ToList();
            MessageText = $"Se agregaron {added} archivo(s)." +
                          (links.Count - added > 0 ? $" {links.Count - added} ya estaban en la lista." : "") +
                          (errors.Count > 0 ? $"  Problemas: " + string.Join("  |  ", errors.Select(e => $"{Shorten(e.Line)} → {e.Error}")) : "");

            // Si se agregó algo, se limpia el cuadro (se dejan solo las líneas con problemas).
            if (added > 0 || links.Count > 0)
                LinksText = string.Join(Environment.NewLine, errors.Select(e => e.Line));

            // Si ya está descargando, los nuevos se toman solos de la cola.
        }
        catch (Exception ex)
        {
            MessageText = "Error al analizar los links: " + ex.Message;
        }
        finally
        {
            IsAddingLinks = false;
            RelayCommand.Refresh();
        }
    }

    // ----- Iniciar / Pausar / Detener ------------------------------------------------------

    private static bool CanBeStarted(DownloadItemViewModel i) =>
        i.State is DownloadState.Queued or DownloadState.Paused or DownloadState.Stopped or DownloadState.Error;

    private static bool IsFinished(DownloadItemViewModel i) =>
        i.State is DownloadState.Completed or DownloadState.Skipped;

    private void Start()
    {
        foreach (var item in Items.Where(CanBeStarted))
            item.SetState(DownloadState.Queued);
        _ = RunQueueAsync();
    }

    private void PauseOrResume()
    {
        if (IsPaused)
        {
            // Reanudar: lo pausado vuelve a la cola y sigue desde el .mecudl.
            foreach (var item in Items.Where(i => i.State == DownloadState.Paused))
                item.SetState(DownloadState.Queued);
            _ = RunQueueAsync();
        }
        else if (IsRunning)
        {
            _pauseRequested = true;
            _runCts?.Cancel(); // corta todas las conexiones; lo ya bajado queda guardado
        }
    }

    private void Stop()
    {
        _pauseRequested = false;
        _runCts?.Cancel();
        // Todo lo que estaba esperando también se detiene.
        foreach (var item in Items.Where(i => i.State is DownloadState.Queued or DownloadState.Paused))
            item.SetState(DownloadState.Stopped);
        IsPaused = false;
        MessageText = "Detenido. Los archivos .mecudl quedan guardados: con «Iniciar» se retoman.";
    }

    /// <summary>
    /// La cola: mantiene como máximo N archivos descargándose a la vez.
    /// Va tomando los que están "En cola" (también los que se agreguen mientras tanto).
    /// </summary>
    private async Task RunQueueAsync()
    {
        if (IsRunning) return;

        _runCts = new CancellationTokenSource();
        CancellationToken ct = _runCts.Token;
        _pauseRequested = false;
        IsRunning = true;
        IsPaused = false;
        MessageText = "";
        RelayCommand.Refresh();

        int maxFiles = Settings.MaxConcurrentFiles;
        var running = new List<Task>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                running.RemoveAll(t => t.IsCompleted);
                var next = Items.FirstOrDefault(i => i.State == DownloadState.Queued);

                if (next != null && running.Count < maxFiles)
                {
                    running.Add(ProcessItemAsync(next, ct));
                    continue;
                }
                if (next == null && running.Count == 0)
                    break; // no queda nada: terminamos

                // Esperamos a que termine alguno (o 500 ms, por si se agregan links nuevos).
                await Task.WhenAny(running.Append(Task.Delay(500, CancellationToken.None)));
            }
            await Task.WhenAll(running); // si se canceló, esperamos que todos cierren limpio
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested;
            IsRunning = false;
            IsPaused = wasCancelled && _pauseRequested;
            _runCts.Dispose();
            _runCts = null;
            Tick();
            RelayCommand.Refresh();

            if (!wasCancelled)
            {
                int ok = Items.Count(IsFinished);
                int err = Items.Count(i => i.State == DownloadState.Error);
                MessageText = $"Descargas terminadas: {ok} completas" + (err > 0 ? $", {err} con error." : ".");
            }
            else if (IsPaused)
            {
                MessageText = "En pausa. Presiona «Reanudar» para seguir donde quedó.";
            }
        }

        if (!ct.IsCancellationRequested && ExtractWhenDone)
            await ExtractFinishedAsync();
    }

    /// <summary>Resuelve el link, lo sondea, lo descarga y actualiza su estado.</summary>
    private async Task ProcessItemAsync(DownloadItemViewModel item, CancellationToken ct)
    {
        string? reserved = null;
        DownloadSession? session = null;
        item.SetState(DownloadState.Connecting);
        var progress = item.NewProgress();
        try
        {
            var options = new DownloadOptions { Connections = Settings.ConnectionsPerFile };

            // Resolver primero: aquí entra el navegador si el host lo pide.
            item.SetStatusText("Resolviendo…");
            session = await _resolver.ResolveAsync(item.Url, item.Referer, ct);

            // Task.Run: el motor trabaja fuera del hilo de la interfaz.
            RemoteFileInfo info = await Task.Run(() => _engine.ProbeAsync(session, ct), ct);
            item.FileName = info.FileName;

            reserved = ReservePath(Path.Combine(DownloadFolder, info.FileName));
            item.FileName = Path.GetFileName(reserved);
            item.FilePath = reserved;

            item.SetState(DownloadState.Downloading, info.AcceptsRanges ? "Descargando" : "Descargando (1 conexión)");
            var outcome = await Task.Run(() => _engine.DownloadAsync(info, reserved, options, progress, ct), ct);

            item.SetState(outcome == DownloadOutcome.Skipped ? DownloadState.Skipped : DownloadState.Completed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            item.SetState(_pauseRequested ? DownloadState.Paused : DownloadState.Stopped);
        }
        catch (Exception ex)
        {
            item.SetState(DownloadState.Error, "Error: " + ex.Message);
        }
        finally
        {
            session?.Dispose();
            if (reserved != null) _reservedPaths.Remove(reserved);
        }
    }

    /// <summary>
    /// Evita que dos links distintos con el mismo nombre escriban el mismo archivo a la vez:
    /// si "juego.rar" ya está en uso, el segundo será "juego (2).rar".
    /// </summary>
    private string ReservePath(string path)
    {
        string candidate = path;
        int n = 2;
        while (_reservedPaths.Contains(candidate))
        {
            candidate = Path.Combine(Path.GetDirectoryName(path)!,
                                     $"{Path.GetFileNameWithoutExtension(path)} ({n++}){Path.GetExtension(path)}");
        }
        _reservedPaths.Add(candidate);
        return candidate;
    }

    // ----- Extraer con WinRAR ---------------------------------------------------------------

    private async Task ExtractFinishedAsync()
    {
        string? unrar = UnrarService.FindUnrar(Settings.UnrarPath);
        var toExtract = Items.Where(i => IsFinished(i) && !i.Extracted && i.FilePath != null && UnrarService.IsFirstVolume(i.FilePath))
                             .ToList();
        if (toExtract.Count == 0) return;

        if (unrar == null)
        {
            MessageText = "No se encontró UnRAR.exe. Elige su ruta en «Ajustes» (viene con WinRAR).";
            return;
        }

        int ok = 0, bad = 0;
        foreach (var item in toExtract)
        {
            item.SetStatusText("Extrayendo…");
            MessageText = $"Extrayendo {item.FileName}…";
            var result = await UnrarService.ExtractAsync(unrar, item.FilePath!, DownloadFolder, RarPassword, CancellationToken.None);
            item.Extracted = true;
            if (result.Success)
            {
                ok++;
                item.SetStatusText("Extraído ✓");
            }
            else
            {
                bad++;
                item.SetStatusText("Error al extraer: " + result.Message);
            }
        }
        MessageText = $"Extracción terminada: {ok} correcta(s)" + (bad > 0 ? $", {bad} con error (mira la columna Estado)." : ".");
    }

    // ----- Otros botones -------------------------------------------------------------------

    private void ClearFinished()
    {
        foreach (var item in Items.Where(IsFinished).ToList())
            Items.Remove(item);
    }

    private void BrowseFolder()
    {
        // OpenFolderDialog es nuevo en .NET 8 (antes había que usar WinForms).
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Carpeta de destino",
            InitialDirectory = Directory.Exists(DownloadFolder) ? DownloadFolder : null,
        };
        if (dialog.ShowDialog() == true)
            DownloadFolder = dialog.FolderName;
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(DownloadFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DownloadFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageText = "No se pudo abrir la carpeta: " + ex.Message;
        }
    }

    /// <summary>Aplica la configuración guardada desde la ventana de Ajustes.</summary>
    public void ApplySettings(AppSettings updated)
    {
        Settings = updated;
        DownloadFolder = updated.DownloadFolder;
        SaveSettings();
        MessageText = IsRunning ? "Ajustes guardados (las conexiones nuevas se usan en el próximo archivo)." : "Ajustes guardados.";
    }

    public void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception ex) { MessageText = "No se pudo guardar la configuración: " + ex.Message; }
    }

    // ----- Timer de 500 ms -----------------------------------------------------------------

    private void Tick()
    {
        double seconds = _tickWatch.Elapsed.TotalSeconds;
        _tickWatch.Restart();

        double totalBps = 0;
        int active = 0, queued = 0, done = 0;
        foreach (var item in Items)
        {
            item.Refresh(seconds);
            if (item.IsActive) { active++; totalBps += item.BytesPerSecond; }
            else if (item.State == DownloadState.Queued) queued++;
            else if (IsFinished(item)) done++;
        }

        // MB/s (megabytes) y Mbps (megabits = MB/s × 8).
        double mbps = totalBps / 1_000_000;
        TotalSpeedText = $"{mbps:0.00} MB/s  ·  {mbps * 8:0.0} Mbps";
        TotalMBText = $"{mbps:0.0}";
        TotalMbpsText = $"{mbps * 8:0} Mbps";
        HasActive = active > 0;
        IslandText = active > 0 ? $"{mbps:0.0} MB/s  ·  {active} activa(s)" : IsPaused ? "En pausa" : "Mecu Talon";
        SummaryText = Items.Count == 0
            ? "Sin descargas"
            : $"{done} de {Items.Count} listas  ·  {active} activas  ·  {queued} en cola";
    }

    /// <summary>Se llama al cerrar: corta todo y guarda la configuración.</summary>
    public void Shutdown()
    {
        _pauseRequested = true;
        _runCts?.Cancel();
        _timer.Stop();
        SaveSettings();
    }

    private static string Shorten(string s) => s.Length > 60 ? s[..57] + "…" : s;
}