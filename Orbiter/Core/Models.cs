using System.Text.Json.Serialization;

namespace Orbiter.Core;

public enum SessionKind { Ssh, Sftp, Telnet, Serial }
public enum SerialParity { None, Odd, Even, Mark, Space }
public enum SerialStopBits { One, OnePointFive, Two }
public enum SerialFlow { None, RtsCts, XonXoff }
public enum AuthKind { Password, PrivateKey }
public enum TunnelKind { Local, Remote, Dynamic }

public class TunnelDef
{
    public TunnelKind Kind { get; set; } = TunnelKind.Local;
    public string BindHost { get; set; } = "127.0.0.1";
    public uint BindPort { get; set; }
    public string DestHost { get; set; } = "";
    public uint DestPort { get; set; }

    [JsonIgnore]
    public string Display => Kind switch
    {
        TunnelKind.Local => $"L  {BindHost}:{BindPort}  →  {DestHost}:{DestPort}",
        TunnelKind.Remote => $"R  (serveur) {BindHost}:{BindPort}  →  {DestHost}:{DestPort}",
        _ => $"D  SOCKS {BindHost}:{BindPort}",
    };

    public override string ToString() => Display;
}

/// <summary>Commande enregistrée, envoyée au terminal depuis le menu « Commandes ».</summary>
public class SavedCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>Appuyer sur Entrée après l'envoi (sinon la commande est seulement collée).</summary>
    public bool RunImmediately { get; set; } = true;

    [JsonIgnore]
    public string Preview
    {
        get
        {
            var one = Command.Replace("\r", "").Replace("\n", " ⏎ ");
            return one.Length > 34 ? one[..32] + "…" : one;
        }
    }

    public SavedCommand Clone() => (SavedCommand)MemberwiseClone();

    public static List<SavedCommand> Examples() => new()
    {
        new() { Name = "Espace disque", Command = "df -h" },
        new() { Name = "Conteneurs Docker", Command = "docker ps" },
        new() { Name = "Mettre à jour Docker Compose", Command = "docker compose pull && docker compose up -d" },
        new() { Name = "Mise à jour du système", Command = "apt update && apt upgrade", RunImmediately = false },
    };
}

public class SessionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public SessionKind Kind { get; set; } = SessionKind.Ssh;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    public AuthKind Auth { get; set; } = AuthKind.Password;

    /// <summary>Mot de passe chiffré DPAPI (base64), vide si non mémorisé.</summary>
    public string? ProtectedPassword { get; set; }
    public string? KeyPath { get; set; }
    /// <summary>Passphrase de la clé chiffrée DPAPI (base64).</summary>
    public string? ProtectedPassphrase { get; set; }

    /// <summary>Dossier de la session dans la liste (null = hors dossier).</summary>
    public string? Folder { get; set; }

    public bool AutoSftpPanel { get; set; } = true;
    public string? InitialRemoteDir { get; set; }
    public List<TunnelDef> Tunnels { get; set; } = new();

    // ---- port série ----
    public string? ComPort { get; set; }
    public int BaudRate { get; set; } = 115200;
    public int DataBits { get; set; } = 8;
    public SerialParity Parity { get; set; } = SerialParity.None;
    public SerialStopBits StopBits { get; set; } = SerialStopBits.One;
    public SerialFlow FlowControl { get; set; } = SerialFlow.None;
    /// <summary>Afficher localement ce qui est tapé (appareils qui ne renvoient pas les caractères).</summary>
    public bool LocalEcho { get; set; }

    [JsonIgnore] public bool IsTransient { get; set; }
    /// <summary>Mot de passe en mémoire seulement (saisi à la connexion).</summary>
    [JsonIgnore] public string? RuntimePassword { get; set; }
    [JsonIgnore] public string? RuntimePassphrase { get; set; }
    /// <summary>Après un échec d'authentification : redemander au lieu d'utiliser le secret mémorisé.</summary>
    [JsonIgnore] public bool IgnoreStoredSecrets { get; set; }

    [JsonIgnore] public string Endpoint => Kind switch
    {
        SessionKind.Serial => $"{ComPort} · {BaudRate} bauds",
        SessionKind.Telnet => (string.IsNullOrWhiteSpace(Username) ? "" : Username + "@") + Host + (Port != 23 ? $":{Port}" : ""),
        _ => $"{Username}@{Host}" + (Port != 22 ? $":{Port}" : ""),
    };
    [JsonIgnore] public string KindGlyph => GlyphFor(Kind);
    [JsonIgnore] public bool HasFolder => !string.IsNullOrWhiteSpace(Folder);
    [JsonIgnore] public string KindLabel => Kind switch
    {
        SessionKind.Ssh => "SSH",
        SessionKind.Sftp => "SFTP",
        SessionKind.Telnet => "Telnet",
        _ => "Série",
    };
    /// <summary>Session qui s'ouvre dans un terminal (SSH, Telnet, série).</summary>
    [JsonIgnore] public bool IsTerminal => Kind != SessionKind.Sftp;
    /// <summary>Session qui utilise SSH (et peut donc avoir un explorateur SFTP, des tunnels, des clés).</summary>
    [JsonIgnore] public bool IsSsh => Kind is SessionKind.Ssh or SessionKind.Sftp;

    public static string GlyphFor(SessionKind kind) => kind switch
    {
        SessionKind.Ssh => "",
        SessionKind.Sftp => "",
        SessionKind.Telnet => "",
        _ => "",
    };

    public override string ToString() => $"{Name} ({KindLabel} {Endpoint})";

    public SessionProfile Clone()
    {
        var c = (SessionProfile)MemberwiseClone();
        c.Tunnels = Tunnels.Select(t => new TunnelDef
        {
            Kind = t.Kind, BindHost = t.BindHost, BindPort = t.BindPort, DestHost = t.DestHost, DestPort = t.DestPort
        }).ToList();
        return c;
    }
}
