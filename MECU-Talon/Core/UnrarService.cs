using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace MecuTalon.Core;

/// <summary>
/// Une y extrae archivos RAR (también multi-parte) usando UnRAR.exe de WinRAR.
/// </summary>
public static partial class UnrarService
{
    /// <summary>Lugares típicos donde se instala WinRAR.</summary>
    private static readonly string[] KnownPaths =
    {
        @"C:\Program Files\WinRAR\UnRAR.exe",
        @"C:\Program Files (x86)\WinRAR\UnRAR.exe",
    };

    // archivo.part1.rar, archivo.part01.rar, archivo.part001.rar  -> primer volumen
    [GeneratedRegex(@"\.part0*1\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex FirstPartRegex();

    // archivo.part2.rar, archivo.part15.rar... -> NO es el primero
    [GeneratedRegex(@"\.part\d+\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex AnyPartRegex();

    /// <summary>Devuelve la ruta de UnRAR.exe si lo encuentra, o null.</summary>
    public static string? FindUnrar(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;
        return KnownPaths.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// ¿Es el primer volumen de un RAR? Solo a ese hay que pasarle a UnRAR:
    /// él busca solo las demás partes (.part2.rar, .r00, .r01...).
    /// </summary>
    public static bool IsFirstVolume(string path)
    {
        string name = Path.GetFileName(path);
        if (FirstPartRegex().IsMatch(name)) return true;   // .part1.rar / .part01.rar
        if (AnyPartRegex().IsMatch(name)) return false;    // .part2.rar, .part3.rar...
        return name.EndsWith(".rar", StringComparison.OrdinalIgnoreCase); // .rar normal (o el principal de .r00, .r01)
    }

    public sealed record ExtractResult(bool Success, int ExitCode, string Message);

    /// <summary>
    /// Ejecuta: UnRAR.exe x -o+ -y -p&lt;contraseña o -p-&gt; "archivo" "destino\"
    /// sin abrir ventana de consola.
    /// </summary>
    public static async Task<ExtractResult> ExtractAsync(string unrarPath, string archive, string destination,
                                                         string? password, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);

        var psi = new ProcessStartInfo(unrarPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,          // sin ventana de consola
            RedirectStandardOutput = true,  // capturamos lo que escribe para mostrar errores
            RedirectStandardError = true,
            // Con -scu UnRAR escribe sus mensajes en Unicode (UTF-16), así se leen bien las "ñ" y tildes.
            StandardOutputEncoding = Encoding.Unicode,
            StandardErrorEncoding = Encoding.Unicode,
        };
        // ArgumentList se encarga de poner las comillas correctamente.
        psi.ArgumentList.Add("x");     // extraer con rutas completas
        psi.ArgumentList.Add("-o+");   // sobrescribir archivos existentes
        psi.ArgumentList.Add("-y");    // responder "sí" a todo
        psi.ArgumentList.Add("-scu");  // mensajes en Unicode (para leer bien los acentos)
        psi.ArgumentList.Add(string.IsNullOrEmpty(password) ? "-p-" : "-p" + password); // -p- = no preguntar contraseña
        psi.ArgumentList.Add(archive);
        psi.ArgumentList.Add(destination.TrimEnd('\\') + "\\");

        using var process = new Process { StartInfo = psi };
        process.Start();

        // Leemos salida y errores en paralelo (si no, el proceso se puede trabar).
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        string output = (await stdout) + "\n" + (await stderr);
        int code = process.ExitCode;
        return new ExtractResult(code == 0, code, code == 0 ? "Extraído correctamente." : DescribeExitCode(code, output));
    }

    /// <summary>Traduce los códigos de salida de UnRAR a algo entendible.</summary>
    private static string DescribeExitCode(int code, string output)
    {
        string reason = code switch
        {
            1 => "Advertencia (algunos archivos no se extrajeron)",
            2 => "Error fatal",
            3 => "Archivo dañado (CRC incorrecto)",
            5 => "No se pudo escribir en la carpeta",
            6 => "No se pudo abrir el archivo (¿falta alguna parte?)",
            7 => "Parámetros incorrectos",
            8 => "Memoria insuficiente",
            10 => "No hay archivos para extraer",
            11 => "Contraseña incorrecta",
            255 => "Cancelado",
            _ => "Error desconocido",
        };
        // Última línea "útil" de la salida de UnRAR, por si aporta algo.
        string? lastLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                 .LastOrDefault(l => l.Length > 3 && !l.All(ch => ch == '%' || char.IsDigit(ch) || ch == '\b'));
        return $"{reason} (código {code}){(lastLine != null ? ": " + lastLine : "")}";
    }
}
