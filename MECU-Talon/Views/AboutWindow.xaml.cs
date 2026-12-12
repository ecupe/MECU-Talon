using System.Windows;

namespace MecuTalon.Views;

/// <summary>Ventana "Acerca de" con about.png.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        WindowHelper.UseGlass(this);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
