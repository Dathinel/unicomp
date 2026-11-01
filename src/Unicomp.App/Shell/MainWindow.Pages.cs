using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Theme;
using Unicomp.App.Views.Shortcuts;

namespace Unicomp.App.Shell;

/// <summary>Páginas que se abren encima del editor en <c>ModalLayer</c> (Acerca de, Atajos; Inicio e Informe en rondas posteriores). Esc cierra; mientras hay una abierta solo pasan los atajos de Archivo.</summary>
internal sealed partial class MainWindow
{
    private IDisposable? _pageRestriction;

    private void OpenPage(string title, UIElement content)
    {
        ModalTitle.Text = title;
        ModalContent.Content = content;
        ModalLayer.Visibility = Visibility.Visible;
        _pageRestriction ??= _router.Restrict(a => a.Group == ShortcutGroups.File);
    }

    private void ClosePage()
    {
        ModalLayer.Visibility = Visibility.Collapsed;
        ModalContent.Content = null;
        _pageRestriction?.Dispose();
        _pageRestriction = null;
    }

    private void OnCloseModal(object sender, RoutedEventArgs e) => ClosePage();

    private void OpenShortcuts() => OpenPage("Atajos de teclado", new ShortcutsView(Shortcuts));

    private void OpenAbout()
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?";
        var name = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = "Unicomp", Style = ThemeResources.Style("SubtitleTextStyle") });
        name.Children.Add(new TextBlock { Text = $"Montajes electrónicos en 3D para estudiantes · versión {version}", Style = ThemeResources.Style("LabelTextStyle"), IsTextSelectionEnabled = true });
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        header.Children.Add(new AppLogo { Width = 64, Height = 64 });
        header.Children.Add(name);
        var body = new StackPanel { Spacing = 12, MaxWidth = 520, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(header);
        body.Children.Add(new Border { Height = 1, Background = ThemeResources.Brush("StrokeBrush") });
        body.Children.Add(new TextBlock { Text = $"GPU: {Canvas.Assembly.AdapterName}", Style = ThemeResources.Style("BodyTextStyle"), IsTextSelectionEnabled = true });
        body.Children.Add(new TextBlock { Text = "Copyright (C) 2026 Dathinel. Software libre bajo la GPL v3: se puede usar, estudiar, copiar y mejorar; las licencias de lo que incluye están en LICENCIAS.md junto al programa.", Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None });
        OpenPage("Acerca de Unicomp", body);
    }
}
