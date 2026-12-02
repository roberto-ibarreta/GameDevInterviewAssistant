using System.Security.Cryptography;
using System.Text;
using InterviewAssistant.Core.Abstractions;

namespace InterviewAssistant.Windows;

/// <summary>
/// Stores secrets encrypted with Windows DPAPI (<see cref="DataProtectionScope.CurrentUser"/>) plus
/// application entropy, one file per secret. Files are unreadable by other Windows accounts and
/// on other machines. Secret names are hashed into file names so names are not disclosed either.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GameDevInterviewAssistant.v1.secret-store");
    private readonly string _directory;

    public DpapiSecretStore(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    private string PathFor(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Secret name is required.", nameof(name));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32].ToLowerInvariant();
        return Path.Combine(_directory, hash + ".bin");
    }

    public async Task SetAsync(string name, string secret, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            var cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            var path = PathFor(name);
            var tmp = path + ".tmp";
            await File.WriteAllBytesAsync(tmp, cipher, ct).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public async Task<string?> GetAsync(string name, CancellationToken ct = default)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) return null;
        var cipher = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        byte[]? plain = null;
        try
        {
            plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            // Written by another Windows user / machine, or corrupted: treat as absent.
            return null;
        }
        finally
        {
            if (plain is not null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    public Task<bool> ExistsAsync(string name, CancellationToken ct = default) => Task.FromResult(File.Exists(PathFor(name)));

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }
}
