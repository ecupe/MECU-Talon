using System.Text.Json;
using System.Windows;
using MecuTalon.Core;

namespace MecuTalon.Views;

/// <summary>
/// Ventana de Ajustes. Trabaja sobre una COPIA de la configuración:
/// si el usuario cancela, no cambia nada.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>La configuración editada (válida solo si ShowDialog devolvió true).</summary>
    public AppSettings Result { get; private set; }

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        WindowHelper.UseGlass(this);

        // Copia simple: serializar y deserializar.
        Result = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(current))!;

        ConnectionsBox.Text = Result.ConnectionsPerFile.ToString();
        ConcurrentBox.Text = Result.MaxConcurrentFiles.ToString();
        UnrarBox.Text = Result.UnrarPath;
        IntroCheck.IsChecked = Result.ShowIntro;
        UnrarBox.TextChanged += (_, _) => UpdateUnrarStatus();
        UpdateUnrarStatus();
    }

    /// <summary>Muestra qué UnRAR.exe se va a usar.</summary>
    private void UpdateUnrarStatus()
    {
        string? found = UnrarService.FindUnrar(UnrarBox.Text.Trim());
        UnrarStatus.Text = found != null ? "✓ Se usará: " + found : "⚠ No se encontró UnRAR.exe (instala WinRAR o elige la ruta).";
    }

    private void OnBrowseUnrar(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Elegir UnRAR.exe",
            Filter = "UnRAR.exe|UnRAR.exe|Programas (*.exe)|*.exe",
        };
        if (dialog.ShowDialog(this) == true)
            UnrarBox.Text = dialog.FileName;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ConnectionsBox.Text, out int conns) || conns < 1 || conns > 32)
        {
            ErrorText.Text = "Las conexiones por archivo deben ser un número entre 1 y 32.";
            return;
        }
        if (!int.TryParse(ConcurrentBox.Text, out int files) || files < 1 || files > 10)
        {
            ErrorText.Text = "Los archivos a la vez deben ser un número entre 1 y 10.";
            return;
        }

        Result.ConnectionsPerFile = conns;
        Result.MaxConcurrentFiles = files;
        Result.UnrarPath = UnrarBox.Text.Trim();
        Result.ShowIntro = IntroCheck.IsChecked == true;
        DialogResult = true; // cierra la ventana y avisa que se guardó
    }
}
