using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Orbiter.Ui;

namespace UiPreview;

/// <summary>Affiche chaque écran de Orbiter en clair et en sombre et l'enregistre en PNG (aucun serveur nécessaire).</summary>
public static class Program
{
    private static string _out = "";

    [STAThread]
    public static void Main(string[] args)
    {
        _out = args[0];
        // données isolées : les captures ne lisent ni n'écrivent jamais les vraies sessions
        Environment.SetEnvironmentVariable("ORBITER_DATA_DIR", Path.Combine(Path.GetTempPath(), "orbiter-uipreview-data"));
        UpdateUi.AutoCheck = false;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(Dict("Light"));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Orbiter;component/Theme/Controls.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await RunAll(app); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(_out, "preview_error.txt"), ex.ToString()); }
            app.Shutdown();
        };
        app.Run();
    }

    private static ResourceDictionary Dict(string name) =>
        new() { Source = new Uri($"pack://application:,,,/Orbiter;component/Theme/{name}.xaml") };

    private static async Task RunAll(Application app)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            app.Resources.MergedDictionaries[0] = Dict(theme);
            var main = new MainWindow { Width = 1100, Height = 700 };
            app.MainWindow = main;
            main.Show();
            // liste de démonstration (affichage seulement, rien n'est enregistré)
            if (main.FindName("SessionList") is System.Windows.Controls.ListBox list)
            {
                Orbiter.Core.SessionProfile S(string name, string host, string? folder, bool sftp = false) =>
                    new() { Name = name, Host = host, Username = "root", Folder = folder, Kind = sftp ? Orbiter.Core.SessionKind.Sftp : Orbiter.Core.SessionKind.Ssh };
                list.ItemsSource = new object[]
                {
                    S("Routeur", "192.168.1.1", null),
                    new FolderRow { Name = "Maison", Count = 2 },
                    S("NAS", "nas.local", "Maison"),
                    S("Vaultwarden", "10.0.3.2", "Maison"),
                    new FolderRow { Name = "Production", Count = 3, Collapsed = true },
                    new FolderRow { Name = "Tests", Count = 1 },
                    S("Fichiers test", "test.exemple.fr", "Tests", sftp: true),
                    new Orbiter.Core.SessionProfile { Name = "Switch cœur", Kind = Orbiter.Core.SessionKind.Telnet, Host = "10.0.0.2", Port = 23 },
                    new Orbiter.Core.SessionProfile { Name = "Console onduleur", Kind = Orbiter.Core.SessionKind.Serial, ComPort = "COM3", BaudRate = 9600 },
                };
            }
            await Task.Delay(900);
            Render(main, $"{theme}_main.png");

            await Modal(theme + "_prompt", () => PromptWindow.Ask(main, "Mot de passe", "Mot de passe pour novatest@serveur :", password: true));
            await Modal(theme + "_hostkey_new", () => HostKeyDialog.AskNew(main, "srv-prod.exemple.fr", 22, "ssh-ed25519", "Bocnf8F9cJ60ma0XHvKhfsAkEjFPXgWJrZvycYy0qVA"));
            await Modal(theme + "_hostkey_changed", () => HostKeyDialog.AskChanged(main, "srv-prod.exemple.fr", 22,
                "ssh-ed25519", "Bocnf8F9cJ60ma0XHvKhfsAkEjFPXgWJrZvycYy0qVA", "ssh-rsa", "q1Z9xv3Lw0mH7eTtYp2c5kR8sNfB4uJdGaVoXiEyCzM"));
            await Modal(theme + "_confirm_delete", () => Dialogs.Confirm(main, "Supprimer la session ?",
                "La session « Serveur web » sera retirée de la liste. Les fichiers du serveur ne sont pas touchés.",
                "Supprimer", "Annuler", DialogKind.Danger, danger: true));
            await Modal(theme + "_saved", () => Dialogs.Confirm(main, "Session enregistrée",
                "La session « Serveur web » a été ajoutée. Se connecter maintenant ?", "Se connecter", "Plus tard", DialogKind.Success));
            await Modal(theme + "_editor", () => SessionEditorWindow.Edit(main, null));
            await Modal(theme + "_editor_telnet", () => SessionEditorWindow.Edit(main,
                new Orbiter.Core.SessionProfile { Name = "Switch cœur", Kind = Orbiter.Core.SessionKind.Telnet, Host = "10.0.0.2", Port = 23 }));
            await Modal(theme + "_editor_serial", () => SessionEditorWindow.Edit(main,
                new Orbiter.Core.SessionProfile { Name = "Console onduleur", Kind = Orbiter.Core.SessionKind.Serial, ComPort = "COM3", BaudRate = 9600 }));
            await Modal(theme + "_update", () => UpdateUi.Offer(main, new Orbiter.Core.UpdateInfo(new Version(1, 4, 0),
                "•  Vérification des mises à jour au démarrage\n•  Mise à jour en un clic (installeur ou version portable)",
                "https://github.com/", "https://github.com/x.exe", "Orbiter-Setup-1.4.0.exe", 1, null)));
            await Modal(theme + "_settings", () => SettingsWindow.Open(main));
            await Modal(theme + "_command_editor", () => CommandEditorWindow.Edit(main, Orbiter.Core.SavedCommand.Examples()[2]));
            await Modal(theme + "_backup_password", () => BackupPasswordWindow.Ask(main));
            await Modal(theme + "_keygen", () => KeyGenWindow.Run(main, "Installer sur le serveur"));
            await Modal(theme + "_update_progress", () => new UpdateProgressWindow("1.4.0") { Owner = main }.Run(Task.Delay(5000)));
            main.Close();
        }
    }

    private static Task Modal(string name, Action open)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var w = Application.Current.Windows.OfType<Window>().LastOrDefault(x => x != Application.Current.MainWindow);
            if (w != null) { Render(w, name + ".png"); w.Close(); }
        };
        timer.Start();
        open();
        return Task.Delay(200);
    }

    private static void Render(Window w, string file)
    {
        var root = (FrameworkElement)w.Content;
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        var rtb = new RenderTargetBitmap((int)(width * 1.25), (int)(height * 1.25), 120, 120, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // fond neutre derrière les fenêtres transparentes pour voir l'ombre
            dc.DrawRectangle(w.AllowsTransparency ? new SolidColorBrush(Color.FromRgb(0x80, 0x84, 0x8C)) : w.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(_out, file));
        enc.Save(fs);
    }
}
