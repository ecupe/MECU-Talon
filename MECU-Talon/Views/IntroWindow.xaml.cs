using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MecuTalon.Views;

/// <summary>
/// Reproduce Branding/intro-app.mp4 en una tarjeta flotante (no a pantalla completa)
/// y después pasa a la ventana principal con un fade.
/// Si el video no se puede reproducir (por ejemplo, Windows sin códecs), se salta solo.
/// </summary>
public partial class IntroWindow : Window
{
    private const double CornerRadius = 28;
    private bool _finished;
    private readonly DispatcherTimer _safetyTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    public IntroWindow()
    {
        InitializeComponent();

        // Tamaño: la mitad del ancho de la pantalla (máximo 960 px), en proporción 16:9.
        double width = Math.Min(960, SystemParameters.WorkArea.Width * 0.5);
        VideoHost.Width = Card.Width = width;
        VideoHost.Height = Card.Height = width * 9 / 16;
        VideoHost.Clip = new RectangleGeometry(new Rect(0, 0, VideoHost.Width, VideoHost.Height), CornerRadius, CornerRadius);

        // Si en 4 s el video no arrancó, seguimos sin él.
        _safetyTimer.Tick += (_, _) => Finish();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Entrada suave de la tarjeta.
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)));

        string? path = ExtractIntroVideo();
        if (path == null)
        {
            Finish();
            return;
        }
        _safetyTimer.Start();
        Video.Source = new Uri(path);
        Video.Play();
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        // Arrancó bien: el temporizador de seguridad ahora cubre la duración del video + 2 s.
        _safetyTimer.Stop();
        if (Video.NaturalDuration.HasTimeSpan)
        {
            _safetyTimer.Interval = Video.NaturalDuration.TimeSpan + TimeSpan.FromSeconds(2);
            _safetyTimer.Start();
        }
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e) => Finish();
    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        // Guardamos el motivo en %LocalAppData%\MECU-Talon\intro-error.txt para poder revisarlo.
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MECU-Talon");
            File.WriteAllText(Path.Combine(folder, "intro-error.txt"), $"{DateTime.Now}: {e.ErrorException}");
        }
        catch { }
        Finish();
    }
    private void OnSkipClick(object sender, RoutedEventArgs e) => Finish();
    private void OnVideoClick(object sender, MouseButtonEventArgs e) => Finish();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Enter or Key.Space)
            Finish();
    }

    /// <summary>Termina la intro: la tarjeta se desvanece, se abre la ventana principal (con fade) y se cierra.</summary>
    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        _safetyTimer.Stop();

        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(300));
        fadeOut.Completed += (_, _) =>
        {
            Video.Stop();
            var main = new MainWindow { FadeIn = true };
            Application.Current.MainWindow = main;
            main.Show();
            main.Activate();
            Close();
        };
        BeginAnimation(OpacityProperty, fadeOut);
    }

    /// <summary>
    /// El video viaja DENTRO del .exe. El reproductor de Windows necesita un archivo real,
    /// así que lo copiamos a %LocalAppData%\MECU-Talon\intro-app.mp4 (solo si falta o cambió).
    /// </summary>
    private static string? ExtractIntroVideo()
    {
        try
        {
            using Stream? resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("MecuTalon.intro-app.mp4");
            if (resource == null) return null;

            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MECU-Talon");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "intro-app.mp4");

            if (!File.Exists(path) || new FileInfo(path).Length != resource.Length)
            {
                using var file = File.Create(path);
                resource.CopyTo(file);
            }
            return path;
        }
        catch
        {
            return null;
        }
    }
}
