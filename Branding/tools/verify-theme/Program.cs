using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string themePath = Path.GetFullPath(args[0]);
        var app = new Application();
        using var input = File.OpenRead(themePath);
        var theme = (ResourceDictionary)XamlReader.Load(input);
        app.Resources.MergedDictionaries.Add(theme);
        foreach (string name in new[] { "MecuBlack", "MecuPanel", "MecuCream", "MecuGray", "MecuDarkGray" })
        {
            if (theme[name + "Brush"] is not SolidColorBrush || theme[name + "Color"] is not Color)
                throw new Exception("Missing palette resource " + name);
        }
        var grid = new Grid { Width = 880, Height = 800, Background = (Brush)theme["MecuBlackBrush"] };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 8; ++i) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(i == 5 || i == 6 ? 140 : 80) });
        void Place(FrameworkElement control, int row, int column)
        {
            control.Margin = new Thickness(20, 12, 20, 12);
            Grid.SetRow(control, row); Grid.SetColumn(control, column); grid.Children.Add(control);
        }
        Place(new TextBlock { Text = "MECU Talon", FontFamily = new FontFamily("Segoe UI"), FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = (Brush)theme["MecuCreamBrush"] }, 0, 0);
        Place(new Button { Content = "Download", Style = (Style)theme["MecuAccentButton"] }, 0, 1);
        Place(new Button { Content = "Pause" }, 1, 0);
        Place(new Button { Content = "Disabled", IsEnabled = false }, 1, 1);
        Place(new TextBox { Text = "https://example.com/download" }, 2, 0);
        Place(new PasswordBox { Password = "MECUTalon" }, 2, 1);
        Place(new CheckBox { Content = "Start automatically", IsChecked = true }, 3, 0);
        var combo = new ComboBox { SelectedIndex = 0 };
        combo.Items.Add("Downloads"); combo.Items.Add("Documents"); Place(combo, 3, 1);
        var progress = new ProgressBar { Value = 65, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        Place(progress, 4, 0);
        Place(new ProgressBar { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Center }, 4, 1);
        var list = new ListView(); list.Items.Add("installer.zip"); list.Items.Add("archive.7z"); list.SelectedIndex = 0;
        Place(list, 5, 0);
        var table = new DataGrid { AutoGenerateColumns = true, ItemsSource = new[] { new { File = "installer.zip", Status = "Ready" }, new { File = "archive.7z", Status = "Paused" } } };
        Place(table, 5, 1);
        var columns = new ListView { View = new GridView() };
        ((GridView)columns.View).Columns.Add(new GridViewColumn { Header = "File", DisplayMemberBinding = new System.Windows.Data.Binding("File"), Width = 190 });
        columns.Items.Add(new { File = "release.zip" }); Place(columns, 6, 0);
        Place(new ScrollBar { Orientation = Orientation.Horizontal, Maximum = 100, Value = 30, ViewportSize = 20, VerticalAlignment = VerticalAlignment.Center }, 6, 1);
        var tooltip = new ToolTip { Content = "MECU Interactive" };
        tooltip.Measure(new Size(300, 60)); tooltip.Arrange(new Rect(0, 0, 300, 60)); tooltip.ApplyTemplate();
        if (tooltip.Style == null) throw new Exception("No ToolTip style");
        Place(new TextBlock { Text = "Download Manager", FontSize = 16, Foreground = (Brush)theme["MecuGrayBrush"] }, 7, 0);
        Place(new CheckBox { Content = "Mixed selection", IsThreeState = true, IsChecked = null }, 7, 1);
        grid.Measure(new Size(880, 800)); grid.Arrange(new Rect(0, 0, 880, 800)); grid.UpdateLayout();
        foreach (var child in grid.Children)
            if (child is Control control)
            {
                control.ApplyTemplate();
                if (control.Style == null) throw new Exception("No implicit style for " + control.GetType());
            }
        var indicator = (FrameworkElement)progress.Template.FindName("PART_Indicator", progress);
        var track = (FrameworkElement)progress.Template.FindName("PART_Track", progress);
        if (Math.Abs(indicator.ActualWidth / track.ActualWidth - .65) > .01) throw new Exception("Progress indicator width is incorrect.");
        var bitmap = new RenderTargetBitmap(880, 800, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(grid);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(Path.GetDirectoryName(themePath)!, "tools", "theme-review.png"));
        png.Save(output);
        Console.WriteLine("WPF .NET 8: compiled XAML, loaded dictionary, applied templates, checked progress, rendered controls.");
    }
}
