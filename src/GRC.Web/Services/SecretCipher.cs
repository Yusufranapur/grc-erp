using System.Security.Cryptography;
using System.Text;
using GRC.Application.Common;
using Microsoft.Extensions.Options;

namespace GRC.Web.Services;

/// <summary>
/// Encrypts small configuration secrets (currently the SMTP password) at rest so they aren't stored in
/// plaintext in the database. AES-256-GCM (authenticated) with a key derived from the app's JWT signing
/// secret — already a strong, out-of-source-control, deployment-stable value in appsettings.Production.json,
/// which sidesteps ASP.NET DataProtection's fragile key-ring persistence under IIS.
///
/// Stored ciphertext carries an <c>enc:v1:</c> prefix. That makes reads unambiguous and safe:
///  • a value WITHOUT the prefix is treated as legacy plaintext and returned unchanged (so nothing breaks
///    before/if the one-time migration runs), and
///  • a prefixed value that fails to decrypt (e.g., the JWT key was rotated) returns null so the caller fails
///    loudly instead of silently using garbage as the password.
/// Coupling note: the derived key depends on <c>Jwt:Key</c>. Rotating that invalidates stored ciphertext —
/// just re-enter the SMTP password in Company &amp; Branding afterwards.
/// </summary>
public interface ISecretCipher
{
    string Encrypt(string plaintext);
    string? Decrypt(string? stored);
    bool IsEncrypted(string? stored);
}

public sealed class SecretCipher : ISecretCipher
{
    public const string Prefix = "enc:v1:";
    private readonly byte[] _key; // 32 bytes (AES-256)

    public SecretCipher(IOptions<JwtSettings> jwt, Microsoft.Extensions.Configuration.IConfiguration cfg)
    {
        // Independent cipher key so the JWT signing key can be ROTATED without invalidating stored secrets.
        // Prefer a dedicated Secrets:CipherKey; fall back to Jwt:Key when it isn't set (backward-compatible —
        // existing deployments keep the exact same derived key until they opt in). To rotate the JWT key on a
        // live system: first set Secrets:CipherKey to the CURRENT Jwt:Key value (preserves the cipher), deploy,
        // THEN change Jwt:Key — encrypted secrets stay decryptable because the cipher no longer depends on it.
        var cipherKey = cfg["Secrets:CipherKey"];
        if (string.IsNullOrWhiteSpace(cipherKey)) cipherKey = jwt.Value.Key ?? "";
        _key = SHA256.HashData(Encoding.UTF8.GetBytes("GRC.SecretCipher.v1|" + cipherKey));
    }

    public bool IsEncrypted(string? stored) =>
        stored is not null && stored.StartsWith(Prefix, StringComparison.Ordinal);

    public string Encrypt(string plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(plaintext);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(_key, 16))
            gcm.Encrypt(nonce, pt, ct, tag);
        // layout: nonce(12) | tag(16) | ciphertext
        var blob = new byte[12 + 16 + ct.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, 12);
        Buffer.BlockCopy(tag, 0, blob, 12, 16);
        Buffer.BlockCopy(ct, 0, blob, 28, ct.Length);
        return Prefix + Convert.ToBase64String(blob);
    }

    public string? Decrypt(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return stored;
        if (!IsEncrypted(stored)) return stored; // legacy plaintext — passthrough
        try
        {
            var blob = Convert.FromBase64String(stored.Substring(Prefix.Length));
            if (blob.Length < 28) return null;
            var nonce = blob.AsSpan(0, 12);
            var tag = blob.AsSpan(12, 16);
            var ct = blob.AsSpan(28);
            var pt = new byte[ct.Length];
            using (var gcm = new AesGcm(_key, 16))
                gcm.Decrypt(nonce, ct, tag, pt);
            return Encoding.UTF8.GetString(pt);
        }
        catch
        {
            return null; // can't decrypt (key changed / corrupt) — caller must treat as unusable
        }
    }
}
