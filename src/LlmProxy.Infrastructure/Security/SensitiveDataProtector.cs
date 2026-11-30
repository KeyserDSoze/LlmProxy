using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace LlmProxy.Infrastructure.Security;

public sealed class SensitiveDataProtector
{
    private const string Prefix = "v1.";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private readonly byte[] _key;

    public SensitiveDataProtector(IConfiguration configuration, IHostEnvironment environment)
    {
        var pepper = configuration["Authentication:ApiKeyPepper"];
        if (string.IsNullOrWhiteSpace(pepper))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("Authentication:ApiKeyPepper is required outside Development.");
            }

            pepper = "llmproxy-development-pepper-change-me";
        }

        _key = SHA256.HashData(Encoding.UTF8.GetBytes($"llmproxy-sensitive-data-v1|{pepper}"));
    }

    public string Protect(string value, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var plaintext = Encoding.UTF8.GetBytes(value ?? string.Empty);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        var associatedData = Encoding.UTF8.GetBytes(purpose);

        try
        {
            using var aes = new AesGcm(_key, TagBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            var payload = new byte[NonceBytes + TagBytes + ciphertext.Length];
            nonce.CopyTo(payload, 0);
            tag.CopyTo(payload, NonceBytes);
            ciphertext.CopyTo(payload, NonceBytes + TagBytes);
            return Prefix + Convert.ToBase64String(payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    public string Unprotect(string protectedValue, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        if (string.IsNullOrWhiteSpace(protectedValue) || !protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unsupported sensitive-data ciphertext.");
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("Invalid sensitive-data ciphertext.", exception);
        }

        if (payload.Length < NonceBytes + TagBytes)
        {
            throw new CryptographicException("Invalid sensitive-data ciphertext.");
        }

        var nonce = payload.AsSpan(0, NonceBytes);
        var tag = payload.AsSpan(NonceBytes, TagBytes);
        var ciphertext = payload.AsSpan(NonceBytes + TagBytes);
        var plaintext = new byte[ciphertext.Length];
        var associatedData = Encoding.UTF8.GetBytes(purpose);

        try
        {
            using var aes = new AesGcm(_key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    /// <summary>Encrypts bytes (for example a generated audio file) as <c>nonce | tag | ciphertext</c>, bound to <paramref name="purpose"/>.</summary>
    public byte[] ProtectBytes(ReadOnlySpan<byte> plaintext, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var payload = new byte[NonceBytes + TagBytes + plaintext.Length];
        RandomNumberGenerator.Fill(payload.AsSpan(0, NonceBytes));
        var associatedData = Encoding.UTF8.GetBytes(purpose);
        try
        {
            using var aes = new AesGcm(_key, TagBytes);
            aes.Encrypt(payload.AsSpan(0, NonceBytes), plaintext, payload.AsSpan(NonceBytes + TagBytes),
                payload.AsSpan(NonceBytes, TagBytes), associatedData);
            return payload;
        }
        finally { CryptographicOperations.ZeroMemory(associatedData); }
    }

    public byte[] UnprotectBytes(byte[] payload, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        if (payload is null || payload.Length < NonceBytes + TagBytes) throw new CryptographicException("Invalid ciphertext.");
        var plaintext = new byte[payload.Length - NonceBytes - TagBytes];
        var associatedData = Encoding.UTF8.GetBytes(purpose);
        try
        {
            using var aes = new AesGcm(_key, TagBytes);
            aes.Decrypt(payload.AsSpan(0, NonceBytes), payload.AsSpan(NonceBytes + TagBytes), payload.AsSpan(NonceBytes, TagBytes),
                plaintext, associatedData);
            return plaintext;
        }
        finally { CryptographicOperations.ZeroMemory(associatedData); }
    }
}
