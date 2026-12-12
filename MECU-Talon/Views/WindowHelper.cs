using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MecuTalon.Views;

/// <summary>
/// Efecto "vidrio" de Windows 11: el fondo de la ventana muestra lo que hay detrás, difuminado
/// (material "Acrylic" del sistema). Si Windows no lo soporta (Windows 10), se usa un fondo oscuro sólido.
/// </summary>
public static class WindowHelper
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    // Para que Windows NO dibuje su título ni sus botones (–, □, ×) detrás de los nuestros.
    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(IntPtr hwnd, int attribute, ref ThemeOptions options, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ThemeOptions { public uint Flags, Mask; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    private const int GWL_STYLE = -16;
    private const long WS_SYSMENU = 0x00080000; // este estilo hace que Windows dibuje –, □, ×

    private const int WTA_NONCLIENT = 1;
    private const uint WTNCA_NODRAWCAPTION = 1, WTNCA_NODRAWICON = 2, WTNCA_NOSYSMENU = 4;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33; // 2 = esquinas redondeadas
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;      // 3 = Acrylic (vidrio esmerilado)

    /// <summary>Fondo de reserva si no hay vidrio del sistema.</summary>
    private static readonly Brush FallbackBackground = new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0B));

    /// <summary>Activa el vidrio en la ventana (llamar en el constructor, antes de mostrarla).</summary>
    public static void UseGlass(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            bool ok = false;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;

                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = 2;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                // Ocultar el título, el ícono y los botones nativos de Windows (usamos los nuestros).
                uint flags = WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON | WTNCA_NOSYSMENU;
                var options = new ThemeOptions { Flags = flags, Mask = flags };
                SetWindowThemeAttribute(hwnd, WTA_NONCLIENT, ref options, Marshal.SizeOf<ThemeOptions>());

                // Con el vidrio extendido, Windows igual dibuja sus botones "fantasma" detrás de los nuestros.
                // Quitando WS_SYSMENU deja de dibujarlos (nuestros botones y Alt+F4 siguen funcionando).
                long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
                SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style & ~WS_SYSMENU));

                // El vidrio del sistema existe desde Windows 11 22H2 (compilación 22621).
                if (Environment.OSVersion.Version.Build >= 22621)
                {
                    // WPF pinta un fondo negro por defecto: lo hacemos transparente para que se vea el vidrio.
                    if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
                        source.CompositionTarget.BackgroundColor = Colors.Transparent;

                    var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    DwmExtendFrameIntoClientArea(hwnd, ref margins);

                    int backdrop = 3;
                    ok = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
                }
            }
            catch
            {
                ok = false;
            }

            window.Background = ok ? Brushes.Transparent : FallbackBackground;
        };
    }

    /// <summary>
    /// Con WindowChrome, al maximizar la ventana una parte queda fuera de la pantalla:
    /// este margen lo compensa.
    /// </summary>
    public static void FixMaximizeMargin(Window window, FrameworkElement root)
    {
        window.StateChanged += (_, _) =>
            root.Margin = window.WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }
}
