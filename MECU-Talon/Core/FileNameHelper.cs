using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace MecuTalon.Core;

/// <summary>
/// Ayudas para obtener nombres de archivo limpios y reconocer archivos comprimidos.
/// </summary>
public static partial class FileNameHelper
{
    // Nombres que Windows reserva y no permite como archivo (CON, PRN, COM1...).
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Extensiones que consideramos "archivo comprimido o parte de uno":
    /// .rar, .partN.rar, .r00..r999, .zip, .z01, .7z, .001..999, .tar, .gz, .tgz, .bz2, .xz, .iso
    /// </summary>
    [GeneratedRegex(@"\.(rar|r\d{2,3}|zip|z\d{2}|7z|\d{3}|tar|gz|tgz|bz2|xz|iso)$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveExtensionRegex();


    /// <summary>¿La URL apunta (por su nombre) a un comprimido o a una parte?
    /// El nombre puede venir en la ruta o en el #fragmento (links de fuckingfast).</summary>
    public static bool LooksLikeArchive(Uri uri)
    {
    if (ArchiveExtensionRegex().IsMatch(Uri.UnescapeDataString(uri.AbsolutePath))) return true;
    string fragment = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
    return fragment.Length > 0 && ArchiveExtensionRegex().IsMatch(fragment);
    }


    /// <summary>
    /// Elige el nombre del archivo: primero Content-Disposition (lo que manda el servidor),
    /// si no existe, el último tramo de la URL final (después de redirecciones).
    /// </summary>

    public static string GetFileName(ContentDispositionHeaderValue? disposition, Uri finalUri, Uri? originalUri = null)
    {
        string? name = null;

        // 1) El nombre que el usuario ya traía en el link (#Game.part01.rar): es el bueno.
        string hinted = Uri.UnescapeDataString((originalUri ?? finalUri).Fragment.TrimStart('#'));
        if (hinted.Length > 0) name = hinted;

        // 2) Content-Disposition del servidor.
        if (string.IsNullOrWhiteSpace(name) && disposition != null)
        {
            name = disposition.FileNameStar;
            if (string.IsNullOrWhiteSpace(name)) name = disposition.FileName;
            name = name?.Trim().Trim('"');
        }

        // 3) Último tramo de la URL final.
        if (string.IsNullOrWhiteSpace(name))
        {
            string lastSegment = finalUri.Segments.Length > 0 ? finalUri.Segments[^1] : "";
            name = Uri.UnescapeDataString(lastSegment.TrimEnd('/'));
        }

        return Sanitize(name);
    }

    /// <summary>Quita caracteres inválidos de Windows y evita nombres reservados o vacíos.</summary>
    public static string Sanitize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "descarga";

        // Si alguien manda una ruta ("carpeta/archivo.rar"), nos quedamos solo con el archivo.
        name = name.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];

        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        name = new string(chars).Trim().TrimEnd('.', ' ');

        if (name.Length == 0)
            return "descarga";

        // "CON.rar" también es inválido: se mira la parte antes del primer punto.
        string baseName = name.Split('.')[0];
        if (ReservedNames.Contains(baseName))
            name = "_" + name;

        // Límite prudente de longitud para no chocar con rutas largas.
        if (name.Length > 180)
        {
            string ext = Path.GetExtension(name);
            name = name[..(180 - ext.Length)] + ext;
        }

        return name;
    }

    /// <summary>Formatea bytes como texto legible (KB, MB, GB). Usa unidades decimales (1 MB = 1.000.000 bytes).</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "?";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}
