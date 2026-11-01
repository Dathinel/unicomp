using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;

namespace Unicomp.App.Views.Guide;

internal sealed partial class GuideView : UserControl, IEditorView
{
    private EditorServices? _services;

    public GuideView() => InitializeComponent();

    public void Attach(EditorServices services) => _services = services;

    public void Refresh()
    {
        Steps.Items.Clear();
        if (_services?.Session is not { Guide: { } guide, GuideProgress: { } progress } session)
        {
            Title.Text = "Sin guía. Abre una de la carpeta guias.";
            Status.Text = "";
            NextButton.IsEnabled = false;
            return;
        }

        Title.Text = guide.Title + (guide.Description.Length > 0 ? Environment.NewLine + guide.Description : "");
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            bool current = i == session.GuideStep;
            string mark = progress.Done[i] ? "✓ " : current ? "→ " : "   ";
            // El paso actual en negrita, los hechos atenuados con ✓.
            Steps.Items.Add(new TextBlock
            {
                Text = $"{mark}{i + 1}. {guide.Steps[i].Text}",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Opacity = progress.Done[i] && !current ? 0.6 : 1,
                Margin = new Thickness(0, 4, 0, 4),
            });
        }

        bool last = session.GuideStep >= guide.Steps.Count - 1;
        NextButton.IsEnabled = !last && progress.Done[session.GuideStep];
        NextButton.Content = last ? (progress.Complete ? "Guía completada" : "Último paso") : "Siguiente";
        Status.Text = progress.Extra.Count > 0 ? string.Join(Environment.NewLine, progress.Extra)
            : progress.Done[session.GuideStep] ? "Paso cumplido."
            : "Pendiente: lo marcado en magenta en el 3D y en el esquema.";
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            _services?.Shell.Invoke(id);
        }
    }
}
