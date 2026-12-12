using MecuTalon.Core;

namespace MecuTalon.ViewModels;

/// <summary>Estados posibles de una descarga.</summary>
public enum DownloadState
{
    Queued,       // En cola
    Connecting,   // Conectando (sondeo)
    Downloading,  // Descargando
    Completed,    // Completado
    Skipped,      // Ya existía
    Paused,       // Pausado
    Stopped,      // Detenido
    Error,        // Error
}

/// <summary>Una fila de la lista de descargas.</summary>
public sealed class DownloadItemViewModel : ObservableObject
{
    public DownloadItemViewModel(Uri url, Uri? referer = null)
    {
        Url = url;
        Referer = referer;
        _fileName = FileNameHelper.Sanitize(Uri.UnescapeDataString(
            url.Fragment.TrimStart('#') is { Length: > 0 } fragment
                ? fragment
                : url.Segments.LastOrDefault() ?? "descarga"));
    }

    public Uri Url { get; }

    /// <summary>Página de la que salió el link: se manda como Referer al descargar.</summary>
    public Uri? Referer { get; }

    /// <summary>Contadores que llena el motor. Se reemplaza en cada intento.</summary>
    public DownloadProgress Progress { get; private set; } = new();

    /// <summary>Ruta final en disco (cuando ya se conoce).</summary>
    public string? FilePath { get; set; }

    /// <summary>¿Ya se intentó extraer este archivo?</summary>
    public bool Extracted { get; set; }

    private string _fileName;
    public string FileName { get => _fileName; set => Set(ref _fileName, value); }

    private string _sizeText = "—";
    public string SizeText { get => _sizeText; private set => Set(ref _sizeText, value); }

    private double _percent;
    public double Percent { get => _percent; private set => Set(ref _percent, value); }

    private string _percentText = "";
    public string PercentText { get => _percentText; private set => Set(ref _percentText, value); }

    /// <summary>Barra "animada" cuando no se sabe el tamaño total.</summary>
    private bool _isIndeterminate;
    public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }

    /// <summary>Línea de detalle de la tarjeta: "12,3 MB de 52,4 MB", o el tamaño final.</summary>
    private string _detailText = "";
    public string DetailText { get => _detailText; private set => Set(ref _detailText, value); }

    private string _speedText = "";
    public string SpeedText { get => _speedText; private set => Set(ref _speedText, value); }

    private string _statusText = "En cola";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    private DownloadState _state = DownloadState.Queued;
    public DownloadState State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value))
                OnPropertyChanged(nameof(IsActive));
        }
    }

    /// <summary>¿Se está trabajando en este archivo ahora mismo?</summary>
    public bool IsActive => State is DownloadState.Connecting or DownloadState.Downloading;

    /// <summary>Velocidad actual en bytes por segundo (suavizada).</summary>
    public double BytesPerSecond { get; private set; }

    private long _lastBytes;

    /// <summary>Cambia el estado y el texto que se ve en la columna "Estado".</summary>
    public void SetState(DownloadState state, string? detail = null)
    {
        State = state;
        StatusText = detail ?? state switch
        {
            DownloadState.Queued => "En cola",
            DownloadState.Connecting => "Conectando…",
            DownloadState.Downloading => "Descargando",
            DownloadState.Completed => "Completado",
            DownloadState.Skipped => "Ya existía",
            DownloadState.Paused => "Pausado",
            DownloadState.Stopped => "Detenido",
            DownloadState.Error => "Error",
            _ => state.ToString(),
        };
        if (!IsActive)
        {
            BytesPerSecond = 0;
            SpeedText = "";
            IsIndeterminate = false;
        }
        Refresh(0);
    }

    /// <summary>Solo cambia el texto del estado (ej: "Extrayendo…", "Extraído ✓").</summary>
    public void SetStatusText(string text) => StatusText = text;

    /// <summary>Empieza un intento nuevo con contadores nuevos.</summary>
    public DownloadProgress NewProgress()
    {
        Progress = new DownloadProgress();
        _lastBytes = 0;
        BytesPerSecond = 0;
        return Progress;
    }

    /// <summary>
    /// Lo llama el timer cada ~500 ms: lee los contadores del motor y actualiza los textos.
    /// Así la interfaz no se actualiza en cada trozo descargado (eso la congelaría).
    /// </summary>
    public void Refresh(double elapsedSeconds)
    {
        long received = Progress.Received;
        long total = Progress.Total;

        if (elapsedSeconds > 0 && IsActive)
        {
            double instant = Math.Max(0, received - _lastBytes) / elapsedSeconds;
            // Promedio suave para que el número no salte tanto.
            BytesPerSecond = BytesPerSecond == 0 ? instant : BytesPerSecond * 0.6 + instant * 0.4;
            int conns = Progress.ActiveConnections;
            SpeedText = $"{BytesPerSecond / 1_000_000:0.0} MB/s" + (conns > 1 ? $" · {conns} conexiones" : "");
        }
        _lastBytes = received;

        if (total > 0)
        {
            Percent = Math.Min(100, received * 100.0 / total);
            PercentText = $"{Percent:0.0}%";
            SizeText = FileNameHelper.FormatBytes(total);
            IsIndeterminate = false;
        }
        else
        {
            Percent = State is DownloadState.Completed or DownloadState.Skipped ? 100 : 0;
            PercentText = received > 0 ? FileNameHelper.FormatBytes(received) : "";
            IsIndeterminate = State == DownloadState.Downloading;
        }

        // Texto de detalle para la tarjeta.
        if (total > 0 && received < total && received > 0)
            DetailText = $"{FileNameHelper.FormatBytes(received)} de {FileNameHelper.FormatBytes(total)}";
        else if (total > 0)
            DetailText = FileNameHelper.FormatBytes(total);
        else
            DetailText = received > 0 ? FileNameHelper.FormatBytes(received) : "Tamaño desconocido";
    }
}