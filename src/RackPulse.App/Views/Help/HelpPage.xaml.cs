using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.Core.Diagnostics;
using Windows.ApplicationModel.DataTransfer;

namespace RackPulse.App.Views.Help;

/// <summary>ORC-256: Ayuda y versiones (versión, compilación, hito, entorno e historial) con «Copiar información de versión».</summary>
public sealed partial class HelpPage : Page
{
    private readonly AppVersionInfo _info = AppVersionInfo.FromAssembly(typeof(App).Assembly);
    private readonly DispatcherQueueTimer _copiedTimer;

    public HelpPage()
    {
        InitializeComponent();
        VersionText.Text = _info.Version;
        BuildText.Text = _info.BuildText;
        MilestoneText.Text = _info.Milestone ?? "—";
        EnvironmentText.Text = string.Join(" · ", EnvironmentLines());
        _copiedTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _copiedTimer.Interval = TimeSpan.FromSeconds(2.5);
        _copiedTimer.IsRepeating = false;
        _copiedTimer.Tick += (_, _) => CopiedPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>Versión mostrada (AutoVerify).</summary>
    internal string DisplayedVersion => VersionText.Text;

    private static IEnumerable<string> EnvironmentLines() => new[]
    {
        RuntimeInformation.FrameworkDescription,
        "WinUI 3 (Windows App SDK)",
        "SQLite (EF Core)",
    };

    private void CopyVersionButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(_info.ToClipboardText(EnvironmentLines()));
            Clipboard.SetContent(package);
            CopiedPanel.Visibility = Visibility.Visible;
            _copiedTimer.Stop();
            _copiedTimer.Start();
        }
        catch (Exception ex)
        {
            // El portapapeles puede estar ocupado por otro proceso: se avisa en el propio panel de confirmación.
            System.Diagnostics.Debug.WriteLine($"HelpPage: no se pudo copiar: {ex.Message}");
            CopiedPanel.Visibility = Visibility.Collapsed;
        }
    }
}
