using System.Text.Json;

namespace MecuTalon.Core;

/// <summary>
/// Opciones del programa. Se guardan en %AppData%\MECU-Talon\settings.json.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Carpeta donde se guardan las descargas (por defecto Descargas\Mecu Talon).</summary>
    public string DownloadFolder { get; set; } = DefaultDownloadFolder();

    /// <summary>Conexiones por archivo (HTTP Range).</summary>
    public int ConnectionsPerFile { get; set; } = 8;

    /// <summary>Cuántos archivos se descargan a la vez.</summary>
    public int MaxConcurrentFiles { get; set; } = 3;

    /// <summary>Ruta de UnRAR.exe elegida a mano (vacía = buscar sola).</summary>
    public string UnrarPath { get; set; } = "";

    /// <summary>Mostrar el video de intro al abrir.</summary>
    public bool ShowIntro { get; set; } = true;

    /// <summary>Recordar si "Extraer al terminar" estaba marcado.</summary>
    public bool ExtractWhenDone { get; set; }

    // ---------------------------------------------------------------

    public static string SettingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MECU-Talon");

    private static string SettingsFile => Path.Combine(SettingsFolder, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>Carpeta "Descargas" real del usuario + "Mecu Talon".</summary>
    public static string DefaultDownloadFolder()
    {
        string downloads = KnownFolders.GetDownloadsPath();
        return Path.Combine(downloads, "Mecu Talon");
    }

    /// <summary>Carga la configuración; si no existe o está dañada, usa los valores por defecto.</summary>
    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), JsonOpts);
                if (s != null)
                {
                    s.Normalize();
                    return s;
                }
            }
        }
        catch { /* archivo dañado: se ignoran los valores guardados */ }
        return new AppSettings();
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(this, JsonOpts));
    }

    /// <summary>Corrige valores fuera de rango.</summary>
    private void Normalize()
    {
        ConnectionsPerFile = Math.Clamp(ConnectionsPerFile, 1, 32);
        MaxConcurrentFiles = Math.Clamp(MaxConcurrentFiles, 1, 10);
        if (string.IsNullOrWhiteSpace(DownloadFolder))
            DownloadFolder = DefaultDownloadFolder();
        UnrarPath ??= "";
    }
}

/// <summary>Obtiene la carpeta Descargas real (aunque el usuario la haya movido a otro disco).</summary>
internal static class KnownFolders
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out string pszPath);

    public static string GetDownloadsPath()
    {
        try
        {
            Guid id = DownloadsId;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out string path) == 0 && !string.IsNullOrEmpty(path))
                return path;
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
