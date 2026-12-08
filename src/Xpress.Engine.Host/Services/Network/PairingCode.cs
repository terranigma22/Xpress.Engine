using System.Security.Cryptography;
using System.Text;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>
/// El código para emparejar: 8 caracteres (unos 40 bits), dura <see cref="Lifetime"/>, sirve una sola
/// vez y se quema tras <see cref="MaxAttempts"/> intentos fallidos. Nunca viaja por la red: el otro
/// equipo demuestra que lo sabe con un HMAC ligado a la huella del certificado que ve
/// (<see cref="Proof"/>), así que un intermediario con otro certificado no lo puede usar.
/// </summary>
public sealed class PairingCode(TimeSpan lifetime, TimeProvider? clock = null)
{
    // Sin 0/O, 1/I/L ni U: se dicta y se teclea sin dudas.
    private const string Alphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";
    public const int MaxAttempts = 5;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _sync = new();
    private string? _code;
    private DateTimeOffset _expires;
    private int _failures;

    public TimeSpan Lifetime { get; } = lifetime;

    /// <summary>Uno nuevo (el anterior deja de valer).</summary>
    public (string Code, DateTimeOffset Expires) Create()
    {
        Span<char> chars = stackalloc char[8];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        lock (_sync)
        {
            _code = new string(chars);
            _expires = _clock.GetUtcNow() + Lifetime;
            _failures = 0;
            return (Display(_code), _expires);
        }
    }

    /// <summary>El que está activo, si lo hay.</summary>
    public (string Code, DateTimeOffset Expires)? Current
    {
        get
        {
            lock (_sync) return _code is not null && _clock.GetUtcNow() < _expires ? (Display(_code), _expires) : null;
        }
    }

    /// <summary>
    /// ¿Demuestra <paramref name="proof"/> que el otro sabe el código? Si sí, el código se gasta.
    /// </summary>
    public bool TryUse(string proof, string certificateHash, Guid peerId)
    {
        lock (_sync)
        {
            if (_code is null || _clock.GetUtcNow() >= _expires) return false;
            var expected = Proof(_code, certificateHash, peerId);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(proof ?? "")))
            {
                _code = null;
                return true;
            }
            if (++_failures >= MaxAttempts) _code = null;   // a la quinta, hay que pedir otro
            return false;
        }
    }

    /// <summary>HMAC-SHA256 del código sobre la huella vista y el id de quien empareja.</summary>
    public static string Proof(string code, string certificateHash, Guid peerId) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Normalize(code)),
            Encoding.UTF8.GetBytes($"{certificateHash.ToUpperInvariant()}|{peerId:N}")));

    /// <summary>«abcd-efgh » → «ABCDEFGH».</summary>
    public static string Normalize(string code) =>
        new([.. code.ToUpperInvariant().Where(c => c is not ('-' or ' '))]);

    private static string Display(string code) => $"{code[..4]}-{code[4..]}";
}
