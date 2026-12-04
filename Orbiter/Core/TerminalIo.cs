using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;

namespace Orbiter.Core;

/// <summary>
/// Liaison d'un terminal avec l'équipement distant (SSH, Telnet ou port série).
/// Read bloque jusqu'à recevoir des données et renvoie 0 quand la liaison est fermée.
/// </summary>
public interface ITerminalIo : IDisposable
{
    int Read(byte[] buffer, int offset, int count);
    void Write(byte[] data);
    void Resize(uint cols, uint rows);
    /// <summary>Envoie un signal « Break » (port série, Telnet) ; sans effet en SSH.</summary>
    void SendBreak();
}

/// <summary>Shell SSH (SSH.NET).</summary>
public sealed class SshIo : ITerminalIo
{
    private readonly SshClient _client;
    private readonly ShellStream _shell;

    public SshIo(SshClient client, ShellStream shell) { _client = client; _shell = shell; }

    public int Read(byte[] buffer, int offset, int count) => _shell.Read(buffer, offset, count);

    public void Write(byte[] data)
    {
        _shell.Write(data, 0, data.Length);
        _shell.Flush();
    }

    public void Resize(uint cols, uint rows) => _shell.ChangeWindowSize(cols, rows, 0, 0);
    public void SendBreak() { }

    public void Dispose()
    {
        try { _shell.Dispose(); } catch { }
        try { _client.Dispose(); } catch { }
    }
}

/// <summary>
/// Client Telnet (RFC 854) : gère la négociation des options (écho, SGA, type de terminal, taille de fenêtre)
/// et ne renvoie au terminal que les données.
/// </summary>
public sealed class TelnetIo : ITerminalIo
{
    private const byte IAC = 255, DONT = 254, DO = 253, WONT = 252, WILL = 251, SB = 250, SE = 240, BRK = 243, NOP = 241;
    private const byte OptBinary = 0, OptEcho = 1, OptSga = 3, OptTtype = 24, OptNaws = 31;
    private const byte TtypeIs = 0, TtypeSend = 1;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly object _writeLock = new();
    private readonly byte[] _raw = new byte[16 * 1024];
    private int _rawPos, _rawLen;
    private uint _cols, _rows;
    private bool _nawsOn;
    // options déjà acceptées, pour ne pas répondre en boucle
    private readonly HashSet<byte> _weWill = new(), _theyWill = new();
    // options proposées d'emblée : un refus n'appelle pas de réponse (évite les échanges en boucle)
    private readonly HashSet<byte> _offered = new();
    private volatile bool _binary;

    private enum St { Data, Iac, Opt, Sb, SbIac }
    private St _state = St.Data;
    private byte _verb;
    private readonly List<byte> _sb = new();
    private bool _lastWasCr;

    private TelnetIo(TcpClient tcp, uint cols, uint rows)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        _cols = cols; _rows = rows;
    }

    public static async Task<TelnetIo> ConnectAsync(string host, int port, uint cols, uint rows, CancellationToken ct = default)
    {
        var tcp = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await tcp.ConnectAsync(host, port, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new TimeoutException($"Pas de réponse de {host}:{port}.");
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        var io = new TelnetIo(tcp, cols, rows);
        // le client propose : taille de fenêtre, type de terminal, et demande la suppression du « go ahead »
        io.SendRaw(IAC, WILL, OptNaws, IAC, WILL, OptTtype, IAC, DO, OptSga);
        io._weWill.Add(OptNaws);
        io._weWill.Add(OptTtype);
        io._theyWill.Add(OptSga);
        io._offered.Add(OptNaws);
        io._offered.Add(OptTtype);
        io._offered.Add(OptSga);
        return io;
    }

    private void SendRaw(params byte[] bytes)
    {
        lock (_writeLock) { _stream.Write(bytes, 0, bytes.Length); }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        while (true)
        {
            if (_rawPos >= _rawLen)
            {
                int n;
                try { n = _stream.Read(_raw, 0, _raw.Length); }
                catch (IOException) { return 0; }
                catch (ObjectDisposedException) { return 0; }
                if (n <= 0) return 0;
                _rawPos = 0; _rawLen = n;
            }
            var written = 0;
            while (_rawPos < _rawLen && written < count)
            {
                var b = _raw[_rawPos++];
                if (Process(b) is { } data) buffer[offset + written++] = data;
            }
            if (written > 0) return written;
        }
    }

    /// <summary>Machine à états du protocole : renvoie l'octet s'il fait partie des données.</summary>
    private byte? Process(byte b)
    {
        switch (_state)
        {
            case St.Data:
                if (b == IAC) { _state = St.Iac; return null; }
                // NVT : « CR NUL » = retour chariot seul ; on ne transmet pas le NUL
                if (_lastWasCr && b == 0) { _lastWasCr = false; return null; }
                _lastWasCr = b == '\r';
                return b;
            case St.Iac:
                switch (b)
                {
                    case IAC: _state = St.Data; return IAC; // 255 littéral
                    case WILL: case WONT: case DO: case DONT: _verb = b; _state = St.Opt; return null;
                    case SB: _sb.Clear(); _state = St.Sb; return null;
                    default: _state = St.Data; return null; // NOP, GA, etc.
                }
            case St.Opt:
                _state = St.Data;
                Negotiate(_verb, b);
                return null;
            case St.Sb:
                if (b == IAC) _state = St.SbIac; else if (_sb.Count < 512) _sb.Add(b);
                return null;
            case St.SbIac:
                if (b == SE) { _state = St.Data; SubNegotiation(); }
                else { if (b == IAC && _sb.Count < 512) _sb.Add(IAC); _state = St.Sb; }
                return null;
        }
        return null;
    }

    private void Negotiate(byte verb, byte opt)
    {
        switch (verb)
        {
            case DO:
                if (opt is OptNaws or OptTtype or OptSga or OptBinary)
                {
                    if (_weWill.Add(opt)) SendRaw(IAC, WILL, opt);
                    _offered.Remove(opt);
                    if (opt == OptNaws) { _nawsOn = true; SendNaws(); }
                    if (opt == OptBinary) _binary = true;
                }
                else SendRaw(IAC, WONT, opt);
                break;
            case DONT:
                if (_weWill.Remove(opt) && !_offered.Remove(opt)) SendRaw(IAC, WONT, opt);
                if (opt == OptNaws) _nawsOn = false;
                if (opt == OptBinary) _binary = false;
                break;
            case WILL:
                if (opt is OptEcho or OptSga or OptBinary)
                {
                    if (_theyWill.Add(opt)) SendRaw(IAC, DO, opt);
                    _offered.Remove(opt);
                }
                else SendRaw(IAC, DONT, opt);
                break;
            case WONT:
                if (_theyWill.Remove(opt) && !_offered.Remove(opt)) SendRaw(IAC, DONT, opt);
                break;
        }
    }

    private void SubNegotiation()
    {
        if (_sb.Count >= 2 && _sb[0] == OptTtype && _sb[1] == TtypeSend)
        {
            var name = Encoding.ASCII.GetBytes("XTERM-256COLOR");
            var msg = new List<byte> { IAC, SB, OptTtype, TtypeIs };
            msg.AddRange(name);
            msg.Add(IAC); msg.Add(SE);
            SendRaw(msg.ToArray());
        }
    }

    private void SendNaws()
    {
        if (!_nawsOn) return;
        var msg = new List<byte> { IAC, SB, OptNaws };
        foreach (var v in new[] { (ushort)Math.Min(_cols, 65535), (ushort)Math.Min(_rows, 65535) })
        {
            // une valeur 255 doit être doublée dans une sous-négociation
            foreach (var x in new[] { (byte)(v >> 8), (byte)v }) { msg.Add(x); if (x == IAC) msg.Add(IAC); }
        }
        msg.Add(IAC); msg.Add(SE);
        try { SendRaw(msg.ToArray()); } catch { }
    }

    public void Write(byte[] data)
    {
        var binary = _binary;
        var outp = new List<byte>(data.Length + 8);
        foreach (var b in data)
        {
            if (b == IAC) { outp.Add(IAC); outp.Add(IAC); }
            // Entrée : en NVT, un CR seul s'écrit « CR NUL »
            else if (b == '\r' && !binary) { outp.Add((byte)'\r'); outp.Add(0); }
            else outp.Add(b);
        }
        SendRaw(outp.ToArray());
    }

    public void Resize(uint cols, uint rows)
    {
        _cols = cols; _rows = rows;
        SendNaws();
    }

    public void SendBreak() => SendRaw(IAC, BRK);

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { }
        try { _tcp.Dispose(); } catch { }
    }

    /// <summary>Utilisé par les tests : valeurs connues des commandes Telnet.</summary>
    public static class Codes
    {
        public const byte Iac = IAC, Will = WILL, Wont = WONT, Do = DO, Dont = DONT, Sb = SB, Se = SE, Nop = NOP;
        public const byte Echo = OptEcho, Sga = OptSga, Ttype = OptTtype, Naws = OptNaws;
    }
}

/// <summary>Port série (COM).</summary>
public sealed class SerialIo : ITerminalIo
{
    private readonly SerialPort _port;
    private readonly Stream _stream;

    private SerialIo(SerialPort port)
    {
        _port = port;
        _stream = port.BaseStream;
    }

    public static string[] PortNames()
    {
        try { return SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p).ToArray(); }
        catch { return Array.Empty<string>(); }
    }

    public static SerialIo Open(SessionProfile p)
    {
        if (string.IsNullOrWhiteSpace(p.ComPort)) throw new InvalidOperationException("Aucun port série choisi.");
        var port = new SerialPort(p.ComPort.Trim(), p.BaudRate, p.Parity switch
        {
            SerialParity.Odd => Parity.Odd,
            SerialParity.Even => Parity.Even,
            SerialParity.Mark => Parity.Mark,
            SerialParity.Space => Parity.Space,
            _ => Parity.None,
        }, p.DataBits, p.StopBits switch
        {
            SerialStopBits.OnePointFive => StopBits.OnePointFive,
            SerialStopBits.Two => StopBits.Two,
            _ => StopBits.One,
        })
        {
            Handshake = p.FlowControl switch
            {
                SerialFlow.RtsCts => Handshake.RequestToSend,
                SerialFlow.XonXoff => Handshake.XOnXOff,
                _ => Handshake.None,
            },
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 5000,
        };
        try
        {
            port.Open();
            // signale à l'équipement que le terminal est prêt (beaucoup de câbles USB-série l'attendent)
            port.DtrEnable = true;
            if (p.FlowControl != SerialFlow.RtsCts) port.RtsEnable = true;
        }
        catch (UnauthorizedAccessException)
        {
            port.Dispose();
            throw new InvalidOperationException($"{p.ComPort} est déjà utilisé par un autre programme (ou par un autre onglet).");
        }
        catch (FileNotFoundException)
        {
            port.Dispose();
            throw new InvalidOperationException($"{p.ComPort} est introuvable : l'adaptateur est-il branché ?");
        }
        catch
        {
            port.Dispose();
            throw;
        }
        return new SerialIo(port);
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        try { return _stream.Read(buffer, offset, count); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { return 0; }
    }

    public void Write(byte[] data) => _stream.Write(data, 0, data.Length);
    public void Resize(uint cols, uint rows) { }

    public void SendBreak()
    {
        _port.BreakState = true;
        Thread.Sleep(300);
        _port.BreakState = false;
    }

    public void Dispose()
    {
        try { _port.Close(); } catch { }
        try { _port.Dispose(); } catch { }
    }
}
