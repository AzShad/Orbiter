using System.Buffers.Binary;
using System.Numerics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Orbiter.Core;

public enum SshKeyType { Ed25519, Rsa4096 }

/// <summary>Paire de clés générée : clé privée au format OpenSSH (texte) et clé publique (une ligne).</summary>
public sealed record GeneratedKey(SshKeyType Type, string PrivateKeyText, string PublicKeyLine, string Fingerprint);

/// <summary>
/// Génération de clés SSH au format OpenSSH (« openssh-key-v1 »), lisible par ssh, ssh-keygen, PuTTYgen et SSH.NET.
/// Avec une passphrase, la clé est chiffrée comme le fait ssh-keygen : bcrypt_pbkdf (16 tours) + aes256-ctr.
/// </summary>
public static class SshKeyGen
{
    private const int KdfRounds = 16;

    public static GeneratedKey Generate(SshKeyType type, string comment, string? passphrase)
    {
        comment = comment.Trim();
        if (!IsValidComment(comment)) throw new ArgumentException("Le commentaire contient des caractères non autorisés.");

        string algo;
        byte[] pubBlob, privFields;
        if (type == SshKeyType.Ed25519)
        {
            algo = "ssh-ed25519";
            var gen = new Ed25519KeyPairGenerator();
            gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            var kp = gen.GenerateKeyPair();
            var seed = ((Ed25519PrivateKeyParameters)kp.Private).GetEncoded();
            var pub = ((Ed25519PublicKeyParameters)kp.Public).GetEncoded();
            pubBlob = new SshWriter().Str(algo).Str(pub).ToArray();
            var secret = new byte[64];
            seed.CopyTo(secret, 0);
            pub.CopyTo(secret, 32);
            privFields = new SshWriter().Str(algo).Str(pub).Str(secret).ToArray();
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(secret);
        }
        else
        {
            algo = "ssh-rsa";
            using var rsa = RSA.Create(4096);
            var p = rsa.ExportParameters(true);
            pubBlob = new SshWriter().Str(algo).MpInt(p.Exponent!).MpInt(p.Modulus!).ToArray();
            // OpenSSH : n, e, d, iqmp (= q⁻¹ mod p, InverseQ dans .NET), p, q
            privFields = new SshWriter().Str(algo).MpInt(p.Modulus!).MpInt(p.Exponent!).MpInt(p.D!)
                .MpInt(p.InverseQ!).MpInt(p.P!).MpInt(p.Q!).ToArray();
        }

        var encrypt = !string.IsNullOrEmpty(passphrase);
        var blockSize = encrypt ? 16 : 8;

        // section privée : deux entiers de contrôle identiques, la clé, le commentaire, puis 1, 2, 3… jusqu'au bloc
        var check = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
        var section = new SshWriter().U32(check).U32(check).Raw(privFields).Str(comment);
        for (byte i = 1; section.Length % blockSize != 0; i++) section.Byte(i);
        var plain = section.ToArray();
        CryptographicOperations.ZeroMemory(privFields);

        byte[] body, kdfOptions;
        string cipher, kdf;
        if (encrypt)
        {
            cipher = "aes256-ctr";
            kdf = "bcrypt";
            var salt = RandomNumberGenerator.GetBytes(16);
            kdfOptions = new SshWriter().Str(salt).U32(KdfRounds).ToArray();
            var pass = Encoding.UTF8.GetBytes(passphrase!);
            var keyIv = BcryptPbkdf.Derive(pass, salt, KdfRounds, 32 + 16);
            body = AesCtr(keyIv.AsSpan(0, 32), keyIv.AsSpan(32, 16), plain);
            CryptographicOperations.ZeroMemory(pass);
            CryptographicOperations.ZeroMemory(keyIv);
            CryptographicOperations.ZeroMemory(plain);
        }
        else
        {
            cipher = "none";
            kdf = "none";
            kdfOptions = Array.Empty<byte>();
            body = plain;
        }

        var file = new SshWriter().Raw(Encoding.ASCII.GetBytes("openssh-key-v1\0"))
            .Str(cipher).Str(kdf).Str(kdfOptions).U32(1).Str(pubBlob).Str(body).ToArray();

        var b64 = Convert.ToBase64String(file);
        var pem = new StringBuilder("-----BEGIN OPENSSH PRIVATE KEY-----\n");
        for (var i = 0; i < b64.Length; i += 70) pem.Append(b64, i, Math.Min(70, b64.Length - i)).Append('\n');
        pem.Append("-----END OPENSSH PRIVATE KEY-----\n");

        var publicLine = $"{algo} {Convert.ToBase64String(pubBlob)}" + (comment.Length > 0 ? " " + comment : "");
        return new GeneratedKey(type, pem.ToString(), publicLine, Fingerprint(pubBlob));
    }

    /// <summary>Empreinte au format d'OpenSSH : SHA256:base64 sans « = ».</summary>
    public static string Fingerprint(byte[] pubBlob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(pubBlob)).TrimEnd('=');

    /// <summary>Empreinte d'une ligne de clé publique (« type base64 commentaire »), ou null si elle est illisible.</summary>
    public static string? FingerprintOfLine(string publicKeyLine)
    {
        var parts = publicKeyLine.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        try { return Fingerprint(Convert.FromBase64String(parts[1])); } catch { return null; }
    }

    // caractères sûrs : la ligne de clé passe dans une commande shell lors de l'installation sur un serveur
    private static readonly Regex SafeComment = new(@"^[A-Za-z0-9@._+\-:,()\[\] ]*$");
    private static readonly Regex SafePublicLine = new(@"^(ssh-(ed25519|rsa|dss)|ecdsa-sha2-nistp(256|384|521)|sk-[a-z0-9@.\-]+) [A-Za-z0-9+/=]+( [A-Za-z0-9@._+\-:,()\[\] ]*)?$");

    public static bool IsValidComment(string comment) => SafeComment.IsMatch(comment);
    public static bool IsValidPublicLine(string line) => SafePublicLine.IsMatch(line.Trim());

    /// <summary>Premier nom libre du type ~/.ssh/id_ed25519, id_ed25519_2, …</summary>
    public static string SuggestPath(SshKeyType type)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var name = type == SshKeyType.Ed25519 ? "id_ed25519" : "id_rsa";
        var path = Path.Combine(dir, name);
        for (var i = 2; File.Exists(path) || File.Exists(path + ".pub"); i++) path = Path.Combine(dir, $"{name}_{i}");
        return path;
    }

    /// <summary>Écrit la clé privée (accès réservé à l'utilisateur courant) et la clé publique (.pub).</summary>
    public static void Save(GeneratedKey key, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(path, key.PrivateKeyText, utf8);
        RestrictToCurrentUser(path);
        File.WriteAllText(path + ".pub", key.PublicKeyLine + "\n", utf8);
    }

    /// <summary>Droits comme ceux qu'exige OpenSSH pour Windows : l'utilisateur et SYSTEM uniquement.</summary>
    private static void RestrictToCurrentUser(string path)
    {
        try
        {
            var me = WindowsIdentity.GetCurrent().User!;
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(me);
            sec.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(sec);
        }
        catch { /* pas bloquant : le fichier reste dans le profil de l'utilisateur */ }
    }

    /// <summary>
    /// Commande (sh) qui ajoute la clé publique à ~/.ssh/authorized_keys si elle n'y est pas déjà,
    /// avec les droits attendus par sshd. Affiche ORBITER_KEY_ADDED ou ORBITER_KEY_PRESENT.
    /// </summary>
    public static string AuthorizedKeysCommand(string publicKeyLine)
    {
        var k = publicKeyLine.Trim();
        if (!IsValidPublicLine(k)) throw new ArgumentException("Clé publique non reconnue.");
        // aucune apostrophe dans le script : il est passé tel quel à sh -c '…' (fonctionne même si le shell de connexion est fish ou csh)
        var script =
            "umask 077; mkdir -p ~/.ssh && touch ~/.ssh/authorized_keys || exit 1; " +
            $"if grep -qxF \"{k}\" ~/.ssh/authorized_keys; then echo ORBITER_KEY_PRESENT; else " +
            "if [ -s ~/.ssh/authorized_keys ] && [ -n \"$(tail -c1 ~/.ssh/authorized_keys)\" ]; then echo >> ~/.ssh/authorized_keys; fi; " +
            $"printf \"%s\\n\" \"{k}\" >> ~/.ssh/authorized_keys && echo ORBITER_KEY_ADDED || exit 1; fi; " +
            "chmod 700 ~/.ssh; chmod 600 ~/.ssh/authorized_keys";
        return "sh -c '" + script + "'";
    }

    private static byte[] AesCtr(ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        var blocks = (data.Length + 15) / 16;
        var counters = new byte[blocks * 16];
        var ctr = iv.ToArray();
        for (var b = 0; b < blocks; b++)
        {
            ctr.CopyTo(counters, b * 16);
            for (var i = 15; i >= 0 && ++ctr[i] == 0; i--) { }
        }
        var stream = aes.EncryptEcb(counters, PaddingMode.None);
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++) result[i] = (byte)(data[i] ^ stream[i]);
        CryptographicOperations.ZeroMemory(stream);
        return result;
    }

    /// <summary>Écriture des types du protocole SSH (RFC 4251).</summary>
    private sealed class SshWriter
    {
        private readonly MemoryStream _ms = new();
        public int Length => (int)_ms.Length;

        public SshWriter Raw(ReadOnlySpan<byte> b) { _ms.Write(b); return this; }
        public SshWriter Byte(byte b) { _ms.WriteByte(b); return this; }

        public SshWriter U32(uint v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b, v);
            return Raw(b);
        }

        public SshWriter Str(ReadOnlySpan<byte> b) => U32((uint)b.Length).Raw(b);
        public SshWriter Str(string s) => Str(Encoding.UTF8.GetBytes(s));

        /// <summary>Entier positif (octets big-endian non signés) : sans zéros de tête, avec un 0 si le bit de poids fort est à 1.</summary>
        public SshWriter MpInt(byte[] unsignedBigEndian)
        {
            var s = unsignedBigEndian.AsSpan();
            while (s.Length > 0 && s[0] == 0) s = s[1..];
            if (s.Length > 0 && (s[0] & 0x80) != 0) return U32((uint)s.Length + 1).Byte(0).Raw(s);
            return Str(s);
        }

        public byte[] ToArray() => _ms.ToArray();
    }
}

/// <summary>
/// bcrypt_pbkdf d'OpenBSD (utilisé par OpenSSH pour chiffrer les clés privées).
/// Les tables initiales de Blowfish sont les décimales hexadécimales de π : elles sont calculées au premier usage.
/// </summary>
internal static class BcryptPbkdf
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OxychromaticBlowfishSwatDynamite");
    private static uint[]? _pi; // 18 + 4×256 mots

    public static byte[] Derive(byte[] password, byte[] salt, int rounds, int keyLength)
    {
        if (rounds < 1 || keyLength < 1 || keyLength > 1024) throw new ArgumentOutOfRangeException(nameof(keyLength));
        var stride = (keyLength + 31) / 32;
        var amt = (keyLength + stride - 1) / stride;
        var key = new byte[keyLength];
        var sha2pass = SHA512.HashData(password);
        var countSalt = new byte[salt.Length + 4];
        salt.CopyTo(countSalt, 0);

        var remaining = keyLength;
        for (uint count = 1; remaining > 0; count++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(countSalt.AsSpan(salt.Length), count);
            var tmp = Hash(sha2pass, SHA512.HashData(countSalt));
            var output = (byte[])tmp.Clone();
            for (var r = 1; r < rounds; r++)
            {
                tmp = Hash(sha2pass, SHA512.HashData(tmp));
                for (var j = 0; j < output.Length; j++) output[j] ^= tmp[j];
            }
            var n = Math.Min(amt, remaining);
            int i;
            for (i = 0; i < n; i++)
            {
                var dest = i * stride + (int)(count - 1);
                if (dest >= keyLength) break;
                key[dest] = output[i];
            }
            remaining -= i;
        }
        return key;
    }

    private static byte[] Hash(byte[] sha2pass, byte[] sha2salt)
    {
        var bf = new Blowfish(Pi());
        bf.ExpandState(sha2salt, sha2pass);
        for (var i = 0; i < 64; i++)
        {
            bf.Expand0State(sha2salt);
            bf.Expand0State(sha2pass);
        }
        var cdata = new uint[8];
        for (var i = 0; i < 8; i++) cdata[i] = BinaryPrimitives.ReadUInt32BigEndian(Magic.AsSpan(i * 4));
        for (var i = 0; i < 64; i++)
            for (var j = 0; j < 8; j += 2) bf.Encipher(ref cdata[j], ref cdata[j + 1]);
        var result = new byte[32];
        for (var i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4), cdata[i]);
        return result;
    }

    /// <summary>Décimales hexadécimales de π (formule de Machin en virgule fixe), vérifiées sur des valeurs connues.</summary>
    private static uint[] Pi()
    {
        if (_pi != null) return _pi;
        const int words = 18 + 1024;
        var bits = words * 32 + 64;
        var one = BigInteger.One << bits;
        BigInteger Atan(int x)
        {
            BigInteger sum = 0, term = one / x, x2 = x * x;
            for (var k = 0; !term.IsZero; k++)
            {
                sum += k % 2 == 0 ? term / (2 * k + 1) : -(term / (2 * k + 1));
                term /= x2;
            }
            return sum;
        }
        var pi = 16 * Atan(5) - 4 * Atan(239);
        var frac = (pi - (3 * one)) >> 64; // partie fractionnaire, words×32 bits
        var table = new uint[words];
        var mask = new BigInteger(uint.MaxValue);
        for (var i = words - 1; i >= 0; i--)
        {
            table[i] = (uint)(frac & mask);
            frac >>= 32;
        }
        if (table[0] != 0x243F6A88 || table[17] != 0x8979FB1B || table[18] != 0xD1310BA6 || table[words - 1] != 0x3AC372E6)
            throw new InvalidOperationException("Tables Blowfish incorrectes.");
        return _pi = table;
    }

    private sealed class Blowfish
    {
        private readonly uint[] _p = new uint[18];
        private readonly uint[] _s = new uint[1024];

        public Blowfish(uint[] pi)
        {
            Array.Copy(pi, 0, _p, 0, 18);
            Array.Copy(pi, 18, _s, 0, 1024);
        }

        private uint F(uint x) =>
            ((_s[x >> 24] + _s[256 + ((x >> 16) & 0xFF)]) ^ _s[512 + ((x >> 8) & 0xFF)]) + _s[768 + (x & 0xFF)];

        public void Encipher(ref uint l, ref uint r)
        {
            var xl = l ^ _p[0];
            var xr = r;
            for (var i = 1; i <= 16; i += 2)
            {
                xr ^= F(xl) ^ _p[i];
                xl ^= F(xr) ^ _p[i + 1];
            }
            l = xr ^ _p[17];
            r = xl;
        }

        private static uint StreamWord(byte[] data, ref int j)
        {
            uint w = 0;
            for (var i = 0; i < 4; i++)
            {
                w = (w << 8) | data[j];
                j = (j + 1) % data.Length;
            }
            return w;
        }

        public void ExpandState(byte[] data, byte[] key)
        {
            var j = 0;
            for (var i = 0; i < 18; i++) _p[i] ^= StreamWord(key, ref j);
            j = 0;
            uint l = 0, r = 0;
            for (var i = 0; i < 18; i += 2)
            {
                l ^= StreamWord(data, ref j);
                r ^= StreamWord(data, ref j);
                Encipher(ref l, ref r);
                _p[i] = l; _p[i + 1] = r;
            }
            for (var i = 0; i < 1024; i += 2)
            {
                l ^= StreamWord(data, ref j);
                r ^= StreamWord(data, ref j);
                Encipher(ref l, ref r);
                _s[i] = l; _s[i + 1] = r;
            }
        }

        public void Expand0State(byte[] key)
        {
            var j = 0;
            for (var i = 0; i < 18; i++) _p[i] ^= StreamWord(key, ref j);
            uint l = 0, r = 0;
            for (var i = 0; i < 18; i += 2)
            {
                Encipher(ref l, ref r);
                _p[i] = l; _p[i + 1] = r;
            }
            for (var i = 0; i < 1024; i += 2)
            {
                Encipher(ref l, ref r);
                _s[i] = l; _s[i + 1] = r;
            }
        }
    }
}
