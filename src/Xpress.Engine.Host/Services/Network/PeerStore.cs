using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Un equipo emparejado.</summary>
/// <param name="Id">Su id.</param>
/// <param name="Name">Su nombre.</param>
/// <param name="Address">Dónde se le encontró por última vez (IP).</param>
/// <param name="Port">Su puerto para equipos.</param>
/// <param name="CertificateHash">La huella fijada de su certificado.</param>
/// <param name="Token">Con qué le llamamos nosotros.</param>
/// <param name="TheirTokenHash">SHA-256 del token con el que nos llama él.</param>
public sealed record Peer(Guid Id, string Name, string Address, int Port, string CertificateHash, string Token, string TheirTokenHash);

/// <summary>
/// Los equipos emparejados, en <c>peers.json</c> de la carpeta de datos. Los tokens van en claro en
/// la carpeta del usuario (pendiente: guardarlos en DPAPI, Keychain o libsecret).
/// </summary>
public sealed class PeerStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _sync = new();
    private readonly string _file;
    private List<Peer> _peers;

    public PeerStore(string dir)
    {
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "peers.json");
        try { _peers = File.Exists(_file) ? JsonSerializer.Deserialize<List<Peer>>(File.ReadAllText(_file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { _peers = []; }
    }

    public IReadOnlyList<Peer> All
    {
        get { lock (_sync) return [.. _peers]; }
    }

    public Peer? Find(Guid id)
    {
        lock (_sync) return _peers.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>El equipo al que pertenece ese token (el que nos llama), o null.</summary>
    public Peer? ByToken(string token)
    {
        var hash = TokenHash(token);
        lock (_sync)
            return _peers.FirstOrDefault(p => CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(p.TheirTokenHash), Encoding.ASCII.GetBytes(hash)));
    }

    /// <summary>Lo guarda, sustituyendo al que tuviera el mismo id.</summary>
    public void Save(Peer peer)
    {
        lock (_sync)
        {
            _peers.RemoveAll(p => p.Id == peer.Id);
            _peers.Add(peer);
            Write();
        }
    }

    /// <summary>Apunta dónde está ahora (cambia de IP con el wifi).</summary>
    public void Seen(Guid id, string address)
    {
        lock (_sync)
        {
            var i = _peers.FindIndex(p => p.Id == id);
            if (i < 0 || _peers[i].Address == address) return;
            _peers[i] = _peers[i] with { Address = address };
            Write();
        }
    }

    public bool Remove(Guid id)
    {
        lock (_sync)
        {
            if (_peers.RemoveAll(p => p.Id == id) == 0) return false;
            Write();
            return true;
        }
    }

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private void Write() => File.WriteAllText(_file, JsonSerializer.Serialize(_peers, Json));
}
