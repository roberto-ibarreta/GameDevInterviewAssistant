using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record BackupEntry(string Name, long Bytes, string Sha256);

public sealed record BackupManifest(
    string Format, int FormatVersion, string AppVersion, int SchemaVersion, DateTimeOffset CreatedUtc,
    IReadOnlyList<BackupEntry> Entries, bool ContainsCredentials, string Note);

/// <summary>What a backup contains (shown before restoring).</summary>
public sealed record BackupPreview(BackupManifest Manifest, bool Encrypted, IReadOnlyDictionary<string, long> Counts, bool HasSettings, string IntegrityCheck);

/// <summary>
/// Local backup / restore of the application data. The database is copied with the SQLite online backup
/// API (consistent while the app runs in WAL mode); settings.json is included; API keys never are (they are
/// DPAPI-protected for this Windows account and would not decrypt elsewhere). Optional password encryption:
/// PBKDF2-SHA256 (600,000 iterations) + AES-256-GCM in authenticated 1 MiB chunks, so truncation, reordering
/// or tampering is detected. Restoring first writes a safety copy of the current data.
/// </summary>
public sealed class BackupManager(string databasePath, string settingsPath)
{
    public const int FormatVersion = 1;
    public const string Extension = ".gdiabackup";
    private const string Magic = "GDIA-BACKUP";
    private const int Iterations = 600_000;
    private const int ChunkSize = 1 << 20;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Creates a backup at <paramref name="destination"/> (written to a temporary file first).</summary>
    public async Task<BackupManifest> CreateAsync(string destination, string appVersion, string? password, IProgress<string>? progress, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(destination)) ?? throw new BackupException("Invalid destination.");
        if (!Directory.Exists(dir)) throw new BackupException("The destination folder does not exist.");
        var work = Path.Combine(Path.GetTempPath(), "gdia-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var temp = destination + ".partial";
        try
        {
            progress?.Report("Copying the database…");
            var dbCopy = Path.Combine(work, "sessions.db");
            await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbCopy, Pooling = false }.ToString()))
            {
                await source.OpenAsync(ct).ConfigureAwait(false);
                await target.OpenAsync(ct).ConfigureAwait(false);
                source.BackupDatabase(target);
            }
            var schema = await SchemaOfAsync(dbCopy, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            progress?.Report("Packing…");
            var entries = new List<BackupEntry>();
            var zipPath = Path.Combine(work, "backup.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                entries.Add(await AddAsync(zip, dbCopy, "sessions.db", ct).ConfigureAwait(false));
                if (File.Exists(settingsPath)) entries.Add(await AddAsync(zip, settingsPath, "settings.json", ct).ConfigureAwait(false));
                var manifest = new BackupManifest("gdia-backup", FormatVersion, appVersion, schema, DateTimeOffset.UtcNow, entries, false,
                    "API keys are not included. Re-enter them after restoring on another account or PC.");
                var m = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                await using (var s = m.Open()) await JsonSerializer.SerializeAsync(s, manifest, Json, ct).ConfigureAwait(false);
            }

            progress?.Report(password is null ? "Writing…" : "Encrypting…");
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            await using (var input = File.OpenRead(zipPath))
                await WriteContainerAsync(input, output, password, ct).ConfigureAwait(false);
            File.Move(temp, destination, overwrite: true);
            return (await ReadManifestAsync(destination, password, ct).ConfigureAwait(false)).Manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new BackupException($"The backup could not be created: {ex.Message}", ex);
        }
        finally
        {
            TryDelete(temp);
            TryDeleteDir(work);
        }
    }

    /// <summary>Validates a backup (format, password, every SHA-256, SQLite integrity) and describes its contents.</summary>
    public async Task<BackupPreview> ValidateAsync(string path, string? password, CancellationToken ct)
    {
        var work = Path.Combine(Path.GetTempPath(), "gdia-validate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var (encrypted, zipPath) = await DecodeAsync(path, password, work, ct).ConfigureAwait(false);
            using var zip = OpenZip(zipPath);
            var manifest = await ManifestAsync(zip, ct).ConfigureAwait(false);
            foreach (var e in manifest.Entries)
            {
                var entry = zip.GetEntry(e.Name) ?? throw new BackupException($"The backup is missing {e.Name}.");
                await using var s = entry.Open();
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct).ConfigureAwait(false)) != e.Sha256)
                    throw new BackupException($"{e.Name} is damaged (checksum mismatch).");
            }
            var dbEntry = zip.GetEntry("sessions.db") ?? throw new BackupException("The backup contains no database.");
            var dbCopy = Path.Combine(work, "check.db");
            dbEntry.ExtractToFile(dbCopy);
            var (counts, integrity, schema) = await InspectAsync(dbCopy, ct).ConfigureAwait(false);
            if (integrity != "ok") throw new BackupException($"The database in the backup failed the integrity check: {integrity}");
            if (schema > SqliteSessionRepository.SchemaVersion)
                throw new BackupException($"The backup was made by a newer version (database schema {schema}); update the app before restoring it.");
            return new BackupPreview(manifest, encrypted, counts, zip.GetEntry("settings.json") is not null, integrity);
        }
        catch (InvalidDataException ex)
        {
            // Corrupt compressed data surfaces while reading an entry, not when the archive is opened.
            throw new BackupException("The backup archive is damaged.", ex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteDir(work);
        }
    }

    /// <summary>
    /// Restores a validated backup into the live database (SQLite backup API) and replaces settings.json.
    /// A safety copy of the current data is written to <paramref name="safetyCopyPath"/> first. The app must
    /// restart afterwards so every service reloads. Older-schema backups are upgraded at the next start.
    /// </summary>
    public async Task RestoreAsync(string path, string? password, string safetyCopyPath, bool restoreSettings, CancellationToken ct)
    {
        await ValidateAsync(path, password, ct).ConfigureAwait(false);
        await CreateAsync(safetyCopyPath, "pre-restore", null, null, ct).ConfigureAwait(false);
        var work = Path.Combine(Path.GetTempPath(), "gdia-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var (_, zipPath) = await DecodeAsync(path, password, work, ct).ConfigureAwait(false);
            using var zip = OpenZip(zipPath);
            var restored = Path.Combine(work, "restore.db");
            zip.GetEntry("sessions.db")!.ExtractToFile(restored);
            await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = restored, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString()))
            {
                await source.OpenAsync(ct).ConfigureAwait(false);
                await target.OpenAsync(ct).ConfigureAwait(false);
                source.BackupDatabase(target);
            }
            if (restoreSettings && zip.GetEntry("settings.json") is { } settings)
            {
                var tmp = settingsPath + ".restore";
                settings.ExtractToFile(tmp, overwrite: true);
                JsonDocument.Parse(await File.ReadAllTextAsync(tmp, ct).ConfigureAwait(false)).Dispose(); // must be valid JSON
                File.Move(tmp, settingsPath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException)
        {
            throw new BackupException($"Restore failed: {ex.Message}. Your previous data is in {safetyCopyPath}.", ex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteDir(work);
        }
    }

    public async Task<(BackupManifest Manifest, bool Encrypted)> ReadManifestAsync(string path, string? password, CancellationToken ct)
    {
        var work = Path.Combine(Path.GetTempPath(), "gdia-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var (encrypted, zipPath) = await DecodeAsync(path, password, work, ct).ConfigureAwait(false);
            using var zip = OpenZip(zipPath);
            return (await ManifestAsync(zip, ct).ConfigureAwait(false), encrypted);
        }
        finally { TryDeleteDir(work); }
    }

    public static bool IsEncrypted(string path)
    {
        using var f = File.OpenRead(path);
        var header = new byte[Magic.Length + 2];
        return f.Read(header) == header.Length && Encoding.ASCII.GetString(header, 0, Magic.Length) == Magic && header[Magic.Length + 1] == 1;
    }

    // ---- container: "GDIA-BACKUP" | version | encrypted flag | [salt 16 | nonce prefix 4 | chunks…] | zip ----

    private static async Task WriteContainerAsync(Stream zip, Stream output, string? password, CancellationToken ct)
    {
        await output.WriteAsync(Encoding.ASCII.GetBytes(Magic), ct).ConfigureAwait(false);
        output.WriteByte(FormatVersion);
        output.WriteByte(password is null ? (byte)0 : (byte)1);
        if (password is null)
        {
            await zip.CopyToAsync(output, ct).ConfigureAwait(false);
            return;
        }
        var salt = RandomNumberGenerator.GetBytes(16);
        var prefix = RandomNumberGenerator.GetBytes(4);
        await output.WriteAsync(salt, ct).ConfigureAwait(false);
        await output.WriteAsync(prefix, ct).ConfigureAwait(false);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        using var aes = new AesGcm(key, 16);
        var buffer = new byte[ChunkSize];
        var next = new byte[ChunkSize];
        var read = await ReadFullAsync(zip, buffer, ct).ConfigureAwait(false);
        long index = 0;
        while (true)
        {
            var nextRead = read == ChunkSize ? await ReadFullAsync(zip, next, ct).ConfigureAwait(false) : 0;
            var final = nextRead == 0;
            var nonce = Nonce(prefix, index);
            var cipher = new byte[read];
            var tag = new byte[16];
            aes.Encrypt(nonce, buffer.AsSpan(0, read), cipher, tag, Aad(index, final));
            var len = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(len, read);
            await output.WriteAsync(len, ct).ConfigureAwait(false);
            await output.WriteAsync(tag, ct).ConfigureAwait(false);
            await output.WriteAsync(cipher, ct).ConfigureAwait(false);
            if (final) break;
            (buffer, next) = (next, buffer);
            read = nextRead;
            index++;
        }
    }

    private static async Task<(bool Encrypted, string ZipPath)> DecodeAsync(string path, string? password, string work, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new BackupException("The backup file does not exist.");
        var zipPath = Path.Combine(work, "payload.zip");
        await using var input = File.OpenRead(path);
        var header = new byte[Magic.Length + 2];
        if (await ReadFullAsync(input, header, ct).ConfigureAwait(false) != header.Length || Encoding.ASCII.GetString(header, 0, Magic.Length) != Magic)
            throw new BackupException("This is not a GameDev Interview Assistant backup.");
        if (header[Magic.Length] > FormatVersion) throw new BackupException("The backup was made by a newer version of the app.");
        var encrypted = header[Magic.Length + 1] == 1;
        await using var output = File.Create(zipPath);
        if (!encrypted)
        {
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
            return (false, zipPath);
        }
        if (string.IsNullOrEmpty(password)) throw new BackupException("This backup is encrypted: enter its password.");
        var salt = new byte[16];
        var prefix = new byte[4];
        if (await ReadFullAsync(input, salt, ct).ConfigureAwait(false) != 16 || await ReadFullAsync(input, prefix, ct).ConfigureAwait(false) != 4)
            throw new BackupException("The backup is truncated.");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        using var aes = new AesGcm(key, 16);
        long index = 0;
        var len = new byte[4];
        var tag = new byte[16];
        while (true)
        {
            if (await ReadFullAsync(input, len, ct).ConfigureAwait(false) != 4) throw new BackupException("The backup is truncated.");
            var n = BinaryPrimitives.ReadInt32BigEndian(len);
            if (n is < 0 or > ChunkSize || await ReadFullAsync(input, tag, ct).ConfigureAwait(false) != 16) throw new BackupException("The backup is damaged.");
            var cipher = new byte[n];
            if (await ReadFullAsync(input, cipher, ct).ConfigureAwait(false) != n) throw new BackupException("The backup is truncated.");
            var final = input.Position == input.Length;
            var plain = new byte[n];
            try
            {
                aes.Decrypt(Nonce(prefix, index), cipher, tag, plain, Aad(index, final));
            }
            catch (AuthenticationTagMismatchException ex)
            {
                throw new BackupException(index == 0 ? "Wrong password, or the backup was modified." : "The backup was modified or truncated.", ex);
            }
            await output.WriteAsync(plain, ct).ConfigureAwait(false);
            if (final) break;
            index++;
        }
        return (true, zipPath);
    }

    private static byte[] Nonce(byte[] prefix, long index)
    {
        var n = new byte[12];
        prefix.CopyTo(n, 0);
        BinaryPrimitives.WriteInt64BigEndian(n.AsSpan(4), index);
        return n;
    }

    /// <summary>Authenticated chunk position and "last chunk" flag: reordering or truncation fails authentication.</summary>
    private static byte[] Aad(long index, bool final)
    {
        var a = new byte[9];
        BinaryPrimitives.WriteInt64BigEndian(a, index);
        a[8] = final ? (byte)1 : (byte)0;
        return a;
    }

    private static async Task<int> ReadFullAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static ZipArchive OpenZip(string zipPath)
    {
        try { return ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException ex) { throw new BackupException("The backup archive is damaged.", ex); }
    }

    private static async Task<BackupManifest> ManifestAsync(ZipArchive zip, CancellationToken ct)
    {
        var entry = zip.GetEntry("manifest.json") ?? throw new BackupException("The backup has no manifest.");
        await using var s = entry.Open();
        var m = await JsonSerializer.DeserializeAsync<BackupManifest>(s, Json, ct).ConfigureAwait(false) ?? throw new BackupException("The manifest is empty.");
        if (m.Format != "gdia-backup") throw new BackupException("Unknown backup format.");
        if (m.FormatVersion > FormatVersion) throw new BackupException("The backup was made by a newer version of the app.");
        return m;
    }

    private static async Task<BackupEntry> AddAsync(ZipArchive zip, string file, string name, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using (var source = File.OpenRead(file))
        await using (var target = entry.Open())
            await source.CopyToAsync(target, ct).ConfigureAwait(false);
        await using var again = File.OpenRead(file);
        return new BackupEntry(name, new FileInfo(file).Length, Convert.ToHexStringLower(await SHA256.HashDataAsync(again, ct).ConfigureAwait(false)));
    }

    private static async Task<int> SchemaOfAsync(string db, CancellationToken ct)
    {
        await using var c = new SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        await c.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(Dictionary<string, long> Counts, string Integrity, int Schema)> InspectAsync(string db, CancellationToken ct)
    {
        await using var c = new SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        await c.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        var integrity = Convert.ToString(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) ?? "";
        cmd.CommandText = "PRAGMA user_version;";
        var schema = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        var counts = new Dictionary<string, long>();
        foreach (var (label, table) in new[]
        {
            ("Sessions", "sessions"), ("Transcript lines", "transcript_segments"), ("Suggestions", "suggestions"), ("Prompt profiles", "prompt_profiles"),
            ("Candidate profiles", "candidate_profiles"), ("Job profiles", "job_profiles"), ("Knowledge collections", "knowledge_collections"),
            ("Knowledge documents", "knowledge_documents"), ("Custom terms", "technical_terminology"), ("Mock interviews", "mock_sessions"),
            ("Preparation reports", "preparation_reports"), ("Session summaries", "session_summaries"),
        })
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}';";
            if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 0) continue;
            cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
            counts[label] = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
        return (counts, integrity, schema);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
