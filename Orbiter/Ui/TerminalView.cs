using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orbiter.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Orbiter.Ui;

public enum SessionState { Idle, Connecting, Connected, Disconnected }

/// <summary>Terminal SSH : xterm.js dans WebView2 relié à un ShellStream SSH.NET.</summary>
public sealed class TerminalView : Grid, IDisposable
{
    private readonly SessionProfile _profile;
    private readonly bool _withTunnels;
    private readonly WebView2 _web = new();
    private SshClient? _client;   // SSH uniquement (commandes en arrière-plan, tunnels)
    private ITerminalIo? _io;     // liaison active : SSH, Telnet ou port série
    private int _generation;
    private uint _cols = 120, _rows = 30;
    private bool _webReady, _initStarted, _disposed;
    private readonly List<string> _preReady = new();

    private readonly object _outLock = new();
    private MemoryStream _pending = new();
    private bool _flushScheduled;

    public SessionState State { get; private set; } = SessionState.Idle;
    /// <summary>Session (serveur) de ce terminal.</summary>
    public SessionProfile Profile => _profile;
    public event Action<SessionState>? StateChanged;
    /// <summary>Déclenché à chaque connexion réussie.</summary>
    public event Action? Connected;
    /// <summary>Dossier courant annoncé par le shell (séquence OSC 7), sur le fil de l'interface.</summary>
    public event Action<string>? DirectoryChanged;
    /// <summary>Dernier dossier courant annoncé par le shell, ou null s'il n'en annonce pas.</summary>
    public string? CurrentDirectory { get; private set; }
    /// <summary>Le terminal a reçu le focus clavier (utile quand l'onglet est partagé en deux).</summary>
    public event Action? Focused;
    /// <summary>Raccourci clavier propre à Orbiter tapé dans le terminal (ex. « split-v »).</summary>
    public event Action<string>? Shortcut;

    /// <param name="withTunnels">false pour un second terminal du même onglet : les tunnels sont déjà ouverts par le premier.</param>
    public TerminalView(SessionProfile profile, bool withTunnels = true)
    {
        _profile = profile;
        _withTunnels = withTunnels;
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 0x16, 0x18, 0x1d);
        Children.Add(_web);
        Loaded += async (_, _) => await InitWebAsync();
    }

    private async Task InitWebAsync()
    {
        if (_initStarted) return;
        _initStarted = true;
        try
        {
            var env = await App.WebEnvironment;
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            Dialogs.Error(Window.GetWindow(this), "Terminal indisponible",
                "Impossible d'initialiser le moteur du terminal (WebView2). " +
                "Installez « Microsoft Edge WebView2 Runtime » depuis le site de Microsoft.\n\n" + ex.Message);
            return;
        }
        if (_disposed) return;
        var core = _web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.SetVirtualHostNameToFolderMapping("orbiter.local", AppPaths.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += OnWebMessage;
        // le terminal ne quitte jamais sa page : les liens s'ouvrent dans le navigateur (Ctrl+clic)
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.NavigationStarting += (_, a) =>
        {
            if (!a.Uri.StartsWith("https://orbiter.local/", StringComparison.OrdinalIgnoreCase)) a.Cancel = true;
        };
        core.Navigate("https://orbiter.local/terminal.html");
    }

    // ---------- Messages JS -> C# ----------

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var m = doc.RootElement;
        switch (m.GetProperty("t").GetString())
        {
            case "ready":
                _cols = m.GetProperty("cols").GetUInt32();
                _rows = m.GetProperty("rows").GetUInt32();
                _webReady = true;
                foreach (var s in _preReady) PostText(s);
                _preReady.Clear();
                if (State == SessionState.Idle) Connect();
                break;
            case "in":
                OnInput(m.GetProperty("d").GetString() ?? "");
                break;
            case "resize":
                _cols = m.GetProperty("cols").GetUInt32();
                _rows = m.GetProperty("rows").GetUInt32();
                try { _io?.Resize(_cols, _rows); } catch { }
                break;
            case "copy":
                var text = m.GetProperty("d").GetString();
                if (!string.IsNullOrEmpty(text)) TrySetClipboard(text);
                break;
            case "paste":
                string? clip = null;
                try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
                if (!string.IsNullOrEmpty(clip)) Post(new { t = "paste", d = clip });
                break;
            case "open":
                OpenLink(m.GetProperty("url").GetString());
                break;
            case "focused":
                Focused?.Invoke();
                break;
            case "key":
                Shortcut?.Invoke(m.GetProperty("k").GetString() ?? "");
                break;
        }
    }

    /// <summary>Ouvre un lien du terminal dans le navigateur par défaut (http/https uniquement).</summary>
    private static void OpenLink(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
    }

    private static void TrySetClipboard(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, true); return; }
            catch { Thread.Sleep(20); }
        }
    }

    private void OnInput(string data)
    {
        if (State == SessionState.Connected && _io != null)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(data);
                _io.Write(bytes);
                // écho local (port série) : l'équipement ne renvoie pas ce qui est tapé
                if (_profile.Kind == SessionKind.Serial && _profile.LocalEcho)
                {
                    var echo = Encoding.UTF8.GetBytes(data.Replace("\r", "\r\n").Replace("\x7f", "\b \b"));
                    Enqueue(echo, echo.Length);
                }
            }
            catch (Exception ex) { OnShellClosed(_generation, ex); }
        }
        else if (State == SessionState.Disconnected && (data == "r" || data == "R"))
        {
            Connect();
        }
    }

    // ---------- Envoi C# -> JS ----------

    private void Post(object msg)
    {
        if (_disposed || _web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(msg)); } catch { }
    }

    private void PostText(string s)
    {
        if (!_webReady) { _preReady.Add(s); return; }
        Post(new { t = "text", d = s });
    }

    private void Info(string s) => PostText($"\x1b[38;5;43m{s}\x1b[0m\r\n");
    private void Warn(string s) => PostText($"\x1b[33m{s}\x1b[0m\r\n");
    private void Error(string s) => PostText($"\x1b[31m{s}\x1b[0m\r\n");

    /// <summary>Envoie du texte au shell distant comme si l'utilisateur l'avait tapé.</summary>
    public void SendInput(string text)
    {
        OnInput(text);
        FocusTerminal();
    }

    /// <summary>
    /// Envoie une commande enregistrée : exécutée (Entrée ajoutée) ou seulement collée
    /// (collage « bracketed » : le shell ne l'exécute pas avant Entrée, même sur plusieurs lignes).
    /// </summary>
    public void SendCommand(string command, bool run)
    {
        if (State != SessionState.Connected) return;
        var text = command.Replace("\r\n", "\n").TrimEnd('\n');
        if (run) OnInput(text.Replace("\n", "\r") + "\r");
        else Post(new { t = "paste", d = text });
        FocusTerminal();
    }

    public void FocusTerminal()
    {
        _web.Focus();
        Post(new { t = "focus" });
    }

    private void Enqueue(byte[] buf, int n)
    {
        lock (_outLock)
        {
            _pending.Write(buf, 0, n);
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        Dispatcher.BeginInvoke(Flush, DispatcherPriority.Background);
    }

    private void Flush()
    {
        byte[] data;
        lock (_outLock)
        {
            data = _pending.ToArray();
            _pending = new MemoryStream();
            _flushScheduled = false;
        }
        if (data.Length > 0) Post(new { t = "out", d = Convert.ToBase64String(data) });
    }

    // ---------- Connexion SSH ----------

    private void SetState(SessionState s)
    {
        State = s;
        StateChanged?.Invoke(s);
    }

    public void Connect()
    {
        if (_disposed || State is SessionState.Connecting or SessionState.Connected) return;
        if (!_webReady) return; // la connexion démarrera quand le terminal sera prêt
        if (_profile.Kind == SessionKind.Telnet) ConnectTelnet();
        else if (_profile.Kind == SessionKind.Serial) ConnectSerial();
        else ConnectSsh();
    }

    /// <summary>Liaison établie : mémorise-la, lance la lecture et prévient l'onglet.</summary>
    private void Attach(ITerminalIo io, string info)
    {
        _io = io;
        var gen = ++_generation;
        Info(info);
        SetState(SessionState.Connected);
        CurrentDirectory = null;
        var reader = new Thread(() => ReadLoop(io, gen)) { IsBackground = true, Name = "terminal-read" };
        reader.Start();
        Connected?.Invoke();
        FocusTerminal();
    }

    private void Failed(string message)
    {
        Error("Échec : " + message);
        SetState(SessionState.Disconnected);
        Warn("[Appuyez sur R pour réessayer]");
    }

    private async void ConnectTelnet()
    {
        SetState(SessionState.Connecting);
        Info($"Connexion Telnet à {_profile.Host}:{_profile.Port}…");
        TelnetIo io;
        try
        {
            io = await TelnetIo.ConnectAsync(_profile.Host, _profile.Port, _cols, _rows);
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            Failed(SshConnector.Describe(ex));
            return;
        }
        if (_disposed) { io.Dispose(); return; }
        Warn("Telnet n'est pas chiffré : à réserver au réseau local et aux équipements qui n'ont pas SSH.");
        Attach(io, "Connecté.");
    }

    private async void ConnectSerial()
    {
        SetState(SessionState.Connecting);
        Info($"Ouverture de {_profile.ComPort} ({_profile.BaudRate} bauds, {_profile.DataBits}{ParityLetter(_profile.Parity)}{StopLabel(_profile.StopBits)})…");
        SerialIo io;
        try
        {
            io = await Task.Run(() => SerialIo.Open(_profile));
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            Failed(ex.Message);
            return;
        }
        if (_disposed) { io.Dispose(); return; }
        Attach(io, "Port ouvert. Appuyez sur Entrée si l'équipement n'affiche rien.");
    }

    private static string ParityLetter(SerialParity p) => p switch
    {
        SerialParity.Odd => "O", SerialParity.Even => "E", SerialParity.Mark => "M", SerialParity.Space => "S", _ => "N",
    };

    private static string StopLabel(SerialStopBits s) => s switch
    {
        SerialStopBits.OnePointFive => "1,5", SerialStopBits.Two => "2", _ => "1",
    };

    /// <summary>Envoie un signal Break (port série, Telnet).</summary>
    public void SendBreak()
    {
        if (State != SessionState.Connected || _io == null) return;
        var io = _io;
        Task.Run(() => { try { io.SendBreak(); } catch { } });
        FocusTerminal();
    }

    private async void ConnectSsh()
    {
        ConnectionInfo? ci;
        try
        {
            ci = SshConnector.Prepare(_profile, Window.GetWindow(this));
        }
        catch (Exception ex)
        {
            Error(ex.Message);
            SetState(SessionState.Disconnected);
            Warn("[Appuyez sur R pour réessayer]");
            return;
        }
        if (ci == null)
        {
            Warn("Connexion annulée. [Appuyez sur R pour réessayer]");
            SetState(SessionState.Disconnected);
            return;
        }

        SetState(SessionState.Connecting);
        Info($"Connexion à {_profile.Host}:{_profile.Port} en tant que {_profile.Username}…");

        var client = new SshClient(ci) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        SshConnector.AttachHostKeyCheck(client, _profile.Host, _profile.Port, Dispatcher);
        ShellStream shell;
        try
        {
            var cols = _cols; var rows = _rows;
            shell = await Task.Run(() =>
            {
                client.Connect();
                var modes = new Dictionary<TerminalModes, uint> { { TerminalModes.ECHO, 1 }, { TerminalModes.IUTF8, 1 } };
                return client.CreateShellStream("xterm-256color", cols, rows, 0, 0, 65536, modes);
            });
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (_disposed) return;
            Error("Échec : " + SshConnector.Describe(ex));
            if (ex is SshAuthenticationException)
            {
                // on oublie ce qui a été saisi pour redemander au prochain essai
                _profile.RuntimePassword = null;
                _profile.RuntimePassphrase = null;
                _profile.IgnoreStoredSecrets = true;
            }
            SetState(SessionState.Disconnected);
            Warn("[Appuyez sur R pour réessayer]");
            return;
        }

        if (_disposed) { shell.Dispose(); client.Dispose(); return; }

        _client = client;
        var expectedGen = _generation + 1;
        client.ErrorOccurred += (_, e) => Dispatcher.BeginInvoke(() => OnShellClosed(expectedGen, e.Exception));
        if (_withTunnels) StartTunnels(client);
        Attach(new SshIo(client, shell), $"Connecté ({client.ConnectionInfo.ServerVersion}).");
    }

    private void ReadLoop(ITerminalIo shell, int gen)
    {
        var buf = new byte[32 * 1024];
        var osc7 = new Osc7Scanner();
        Exception? error = null;
        try
        {
            while (true)
            {
                var n = shell.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                Enqueue(buf, n);
                if (osc7.Feed(buf.AsSpan(0, n)) is { } dir)
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (gen != _generation || dir == CurrentDirectory) return;
                        CurrentDirectory = dir;
                        DirectoryChanged?.Invoke(dir);
                    });
            }
        }
        catch (Exception ex) { error = ex; }
        Dispatcher.BeginInvoke(() => OnShellClosed(gen, error));
    }

    private void OnShellClosed(int gen, Exception? error)
    {
        if (gen != _generation || State != SessionState.Connected) return;
        Flush();
        DropConnection();
        if (_disposed) return;
        PostText("\r\n");
        if (error != null && error is not ObjectDisposedException) Error("Connexion perdue : " + SshConnector.Describe(error));
        Warn("[Session terminée — appuyez sur R pour vous reconnecter]");
        SetState(SessionState.Disconnected);
    }

    private void StartTunnels(SshClient client)
    {
        foreach (var t in _profile.Tunnels)
        {
            try
            {
                ForwardedPort fp = t.Kind switch
                {
                    TunnelKind.Local => new ForwardedPortLocal(t.BindHost, t.BindPort, t.DestHost, t.DestPort),
                    TunnelKind.Remote => new ForwardedPortRemote(t.BindHost, t.BindPort, t.DestHost, t.DestPort),
                    _ => new ForwardedPortDynamic(t.BindHost, t.BindPort),
                };
                var label = t.Display;
                fp.Exception += (_, e) => Dispatcher.BeginInvoke(() =>
                    Warn($"\r\n[tunnel {label}] {e.Exception.Message}"));
                client.AddForwardedPort(fp);
                fp.Start();
                Info($"Tunnel actif : {label}");
            }
            catch (Exception ex)
            {
                Error($"Tunnel {t.Display} impossible : {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Cadre du terminal quand l'onglet est partagé : liseré en haut, couleur d'accent pour le terminal actif.
    /// La marge reste la même actif ou non, pour ne pas redimensionner le terminal à chaque clic.
    /// </summary>
    public void SetFrame(bool split, bool active)
    {
        _web.Margin = split ? new Thickness(0, 2, 0, 0) : new Thickness(0);
        if (split) SetResourceReference(BackgroundProperty, active ? "Accent" : "Border");
        else ClearValue(BackgroundProperty);
    }

    /// <summary>Exécute une commande sur la connexion de ce terminal (canal séparé, invisible dans le terminal).</summary>
    public async Task<(int ExitStatus, string Output, string Error)> RunCommandAsync(string command)
    {
        var client = _client;
        if (State != SessionState.Connected || client == null) throw new InvalidOperationException("Le terminal n'est pas connecté.");
        return await Task.Run(() =>
        {
            using var cmd = client.CreateCommand(command);
            cmd.CommandTimeout = TimeSpan.FromSeconds(30);
            var output = cmd.Execute();
            return (cmd.ExitStatus ?? -1, output, cmd.Error);
        });
    }

    public void Reconnect()
    {
        if (State == SessionState.Connected)
        {
            _generation++;
            DropConnection();
            SetState(SessionState.Disconnected);
            PostText("\r\n");
        }
        Connect();
    }

    /// <summary>Ferme la liaison en arrière-plan (la fermeture SSH peut prendre un moment).</summary>
    private void DropConnection()
    {
        var io = _io; var client = _client;
        _io = null; _client = null;
        Task.Run(() =>
        {
            try { io?.Dispose(); } catch { }
            try { client?.Dispose(); } catch { }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _generation++;
        DropConnection();
        try { _web.Dispose(); } catch { }
    }
}
