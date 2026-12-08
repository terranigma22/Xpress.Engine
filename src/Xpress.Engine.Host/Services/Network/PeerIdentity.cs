using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>
/// Quién es este equipo en la red: un id estable, su nombre y un certificado propio (autofirmado)
/// para el puerto de los otros equipos. Los demás lo reconocen por la huella del certificado, que
/// fijan al emparejar: si cambia, dejan de confiar.
/// </summary>
public sealed class PeerIdentity
{
    private PeerIdentity(Guid id, string name, X509Certificate2 certificate)
    {
        Id = id;
        Name = name;
        Certificate = certificate;
        CertificateHash = HashOf(certificate);
    }

    public Guid Id { get; }
    public string Name { get; }
    public X509Certificate2 Certificate { get; }

    /// <summary>SHA-256 del certificado, en hexadecimal: lo que los demás fijan.</summary>
    public string CertificateHash { get; }

    public static string HashOf(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    /// <summary>La de <paramref name="dir"/>, o una nueva que se guarda ahí.</summary>
    public static PeerIdentity LoadOrCreate(string dir, string? name = null)
    {
        Directory.CreateDirectory(dir);
        var idFile = Path.Combine(dir, "id.json");
        var certFile = Path.Combine(dir, "agent.pfx");
        name ??= Environment.MachineName;

        Guid id;
        try { id = JsonSerializer.Deserialize<Saved>(File.ReadAllText(idFile))?.Id ?? Guid.Empty; }
        catch (Exception e) when (e is IOException or JsonException) { id = Guid.Empty; }
        if (id == Guid.Empty)
        {
            id = Guid.NewGuid();
            File.WriteAllText(idFile, JsonSerializer.Serialize(new Saved(id)));
        }

        X509Certificate2? certificate = null;
        if (File.Exists(certFile))
        {
            try { certificate = X509CertificateLoader.LoadPkcs12FromFile(certFile, null); }
            catch (CryptographicException) { certificate = null; }   // dañado: se hace otro (los pares lo verán cambiado)
        }
        if (certificate is null)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest($"CN=Xpress Copy {id:N}", key, HashAlgorithmName.SHA256);
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
            var pfx = created.Export(X509ContentType.Pkcs12);
            File.WriteAllBytes(certFile, pfx);
            // Recargado del PFX: en Windows, SslStream no acepta la clave efímera del recién creado.
            certificate = X509CertificateLoader.LoadPkcs12(pfx, null);
        }
        return new PeerIdentity(id, name, certificate);
    }

    private sealed record Saved(Guid Id);
}
