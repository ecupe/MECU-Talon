using System.Windows;
using System.Windows.Threading;
using MecuTalon.Core;
using MecuTalon.Views;

namespace MecuTalon;

/// <summary>
/// Punto de entrada de la app. Si la intro está activada, la muestra primero;
/// si no, abre directamente la ventana principal.
/// </summary>
public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        // Si algo falla sin control, mostramos el error en vez de cerrar sin aviso.
        DispatcherUnhandledException += OnUnhandledException;

        var settings = AppSettings.Load();
        if (settings.ShowIntro)
            new IntroWindow().Show();       // al terminar, la intro abre MainWindow
        else
            new MainWindow().Show();
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("Ocurrió un error inesperado:\n\n" + e.Exception.Message,
                        "Mecu Talon Download Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true; // el programa sigue funcionando
    }
}
