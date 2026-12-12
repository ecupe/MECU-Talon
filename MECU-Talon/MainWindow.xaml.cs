using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using MecuTalon.ViewModels;
using MecuTalon.Views;

namespace MecuTalon;

/// <summary>
/// Ventana principal (formato vertical, tipo teléfono). Casi toda la lógica está en MainViewModel;
/// aquí solo activamos el vidrio, abrimos las otras ventanas y hacemos el fade de entrada.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Si viene de la intro, entra con un fade.</summary>
    public bool FadeIn { get; init; }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        WindowHelper.UseGlass(this);
        WindowHelper.FixMaximizeMargin(this, RootGrid);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (FadeIn)
        {
            // El contenido aparece desde transparente.
            RootGrid.Opacity = 0;
            RootGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)));
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(ViewModel.Settings) { Owner = this };
        if (window.ShowDialog() == true)
            ViewModel.ApplySettings(window.Result);
    }

    private void OnAboutClick(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Corta las descargas: lo bajado queda en los .mecudl para seguir la próxima vez.
        ViewModel.Shutdown();
    }
}
