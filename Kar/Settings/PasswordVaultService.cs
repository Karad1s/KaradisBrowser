using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kar.Settings;

public sealed record PasswordVaultStatus(bool Exists, bool Unlocked, int CredentialCount);

public sealed class PasswordCredential
{
    public string Site { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class PasswordVaultService : IDisposable
{
    private const int CurrentVersion = 1;
    private const int KeySizeBytes = 32;
    private const int SaltSizeBytes = 16;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const int Pbkdf2Iterations = 600_000;
    private const int MinimumMasterPasswordLength = 12;
    private const int MaximumCsvRows = 25_000;
    private const int MaximumCsvFieldLength = 8_192;
    private const long MaximumCsvBytes = 16 * 1024 * 1024;
    private const long MaximumVaultBytes = 16 * 1024 * 1024;

    private readonly string _vaultPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _autoLockAfter;
    private readonly Timer _autoLockTimer;
    private byte[]? _key;
    private byte[]? _salt;
    private List<PasswordCredential> _credentials = new();
    private volatile bool _disposed;
    private volatile bool _disposing;

    public PasswordVaultService(string vaultPath, TimeSpan? autoLockAfter = null)
    {
        _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
        _autoLockAfter = autoLockAfter ?? TimeSpan.FromMinutes(5);
        if (_autoLockAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(autoLockAfter));
        }

        _autoLockTimer = new Timer(AutoLock, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public async Task<PasswordVaultStatus> GetStatusAsync()
    {
        ThrowIfDisposed();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool unlocked = _key is not null;
            if (unlocked)
            {
                ResetAutoLockTimer();
            }

            return new PasswordVaultStatus(File.Exists(_vaultPath), unlocked, unlocked ? _credentials.Count : 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> CreateVaultAsync(string masterPassword)
    {
        ThrowIfDisposed();
        if (masterPassword is null || masterPassword.Length < MinimumMasterPasswordLength)
        {
            return $"Ошибка: мастер-пароль должен содержать не менее {MinimumMasterPasswordLength} символов.";
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (File.Exists(_vaultPath))
            {
                return "Ошибка: хранилище уже существует.";
            }

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
            byte[] key = await DeriveKeyAsync(masterPassword, salt).ConfigureAwait(false);

            var credentials = new List<PasswordCredential>();
            try
            {
                await SaveVaultAsync(key, salt, credentials, overwrite: false).ConfigureAwait(false);
                _key = key;
                _salt = salt;
                _credentials = credentials;
                ResetAutoLockTimer();
                return "Хранилище создано и разблокировано.";
            }
            catch
            {
                CryptographicOperations.ZeroMemory(key);
                throw;
            }
        }
        catch (IOException)
        {
            return "Ошибка: не удалось сохранить файл хранилища.";
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> UnlockVaultAsync(string masterPassword)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(masterPassword))
        {
            return "Ошибка: введите мастер-пароль.";
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        byte[]? key = null;
        byte[]? plaintext = null;
        try
        {
            if (!File.Exists(_vaultPath))
            {
                return "Ошибка: хранилище ещё не создано.";
            }

            var fileInfo = new FileInfo(_vaultPath);
            if (fileInfo.Length <= 0 || fileInfo.Length > MaximumVaultBytes)
            {
                return "Ошибка: файл хранилища имеет недопустимый размер.";
            }

            byte[] fileBytes = await File.ReadAllBytesAsync(_vaultPath).ConfigureAwait(false);
            VaultEnvelope? envelope = JsonSerializer.Deserialize<VaultEnvelope>(fileBytes);
            if (envelope is null ||
                envelope.Version != CurrentVersion ||
                envelope.Iterations != Pbkdf2Iterations ||
                string.IsNullOrEmpty(envelope.Salt) ||
                string.IsNullOrEmpty(envelope.Nonce) ||
                string.IsNullOrEmpty(envelope.Tag) ||
                string.IsNullOrEmpty(envelope.Ciphertext))
            {
                return "Ошибка: формат файла хранилища не поддерживается.";
            }

            byte[] salt = Convert.FromBase64String(envelope.Salt);
            byte[] nonce = Convert.FromBase64String(envelope.Nonce);
            byte[] tag = Convert.FromBase64String(envelope.Tag);
            byte[] ciphertext = Convert.FromBase64String(envelope.Ciphertext);
            if (salt.Length != SaltSizeBytes || nonce.Length != NonceSizeBytes || tag.Length != TagSizeBytes)
            {
                return "Ошибка: файл хранилища повреждён.";
            }

            key = await DeriveKeyAsync(masterPassword, salt).ConfigureAwait(false);
            plaintext = new byte[ciphertext.Length];
            using (var aes = new AesGcm(key, TagSizeBytes))
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }

            List<PasswordCredential>? credentials = JsonSerializer.Deserialize<List<PasswordCredential>>(plaintext);
            if (credentials is null || credentials.Any(HasInvalidCredential))
            {
                return "Ошибка: содержимое хранилища повреждено.";
            }

            ClearInMemory();
            _key = key;
            key = null;
            _salt = salt;
            _credentials = credentials;
            ResetAutoLockTimer();
            return "Хранилище разблокировано.";
        }
        catch (CryptographicException)
        {
            return "Ошибка: неверный мастер-пароль или файл хранилища повреждён.";
        }
        catch (JsonException)
        {
            return "Ошибка: файл хранилища повреждён.";
        }
        catch (FormatException)
        {
            return "Ошибка: файл хранилища повреждён.";
        }
        catch (IOException)
        {
            return "Ошибка: не удалось прочитать файл хранилища.";
        }
        finally
        {
            if (key is not null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
            _gate.Release();
        }
    }

    public async Task<string> LockVaultAsync()
    {
        ThrowIfDisposed();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ClearInMemory();
            _autoLockTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return "Хранилище заблокировано.";
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> ImportCsvFileAsync(string csvPath)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(csvPath))
        {
            return "Ошибка: файл CSV не выбран.";
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_key is null || _salt is null)
            {
                return "Ошибка: сначала разблокируйте хранилище паролей.";
            }
            byte[] activeKey = _key;
            byte[] activeSalt = _salt;

            var fileInfo = new FileInfo(csvPath);
            if (!fileInfo.Exists || fileInfo.Length <= 0 || fileInfo.Length > MaximumCsvBytes)
            {
                return "Ошибка: файл CSV отсутствует или превышает ограничение в 16 МБ.";
            }

            List<PasswordCredential> imported;
            int skipped;
            try
            {
                (imported, skipped) = await ReadCsvAsync(csvPath).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return "Ошибка: файл CSV имеет неверный формат или превышает ограничения импорта.";
            }
            catch (DecoderFallbackException)
            {
                return "Ошибка: файл CSV должен быть в кодировке UTF-8.";
            }

            if (imported.Count == 0)
            {
                return "Ошибка: в CSV не найдено паролей для безопасного импорта.";
            }

            var updatedCredentials = new List<PasswordCredential>(_credentials);
            var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < updatedCredentials.Count; i++)
            {
                indexes[GetCredentialKey(updatedCredentials[i])] = i;
            }

            int added = 0;
            int updated = 0;
            foreach (PasswordCredential credential in imported)
            {
                string key = GetCredentialKey(credential);
                if (indexes.TryGetValue(key, out int index))
                {
                    updatedCredentials[index] = credential;
                    updated++;
                }
                else
                {
                    indexes.Add(key, updatedCredentials.Count);
                    updatedCredentials.Add(credential);
                    added++;
                }
            }

            try
            {
                await SaveVaultAsync(activeKey, activeSalt, updatedCredentials, overwrite: true).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return "Ошибка: не удалось сохранить импортированные пароли.";
            }

            _credentials = updatedCredentials;
            ResetAutoLockTimer();
            return $"Импортировано паролей: {added + updated}. Новых: {added}, обновлено: {updated}, пропущено строк: {skipped}.";
        }
        catch (IOException)
        {
            return "Ошибка: не удалось прочитать файл CSV.";
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed || _disposing)
        {
            return;
        }

        _disposing = true;
        using var timerCallbacksCompleted = new ManualResetEvent(false);
        if (_autoLockTimer.Dispose(timerCallbacksCompleted))
        {
            timerCallbacksCompleted.WaitOne();
        }

        _gate.Wait();
        try
        {
            ClearInMemory();
            _disposed = true;
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private static bool HasInvalidCredential(PasswordCredential credential) =>
        string.IsNullOrWhiteSpace(credential.Site) || credential.Username is null || credential.Password is null;

    private static string GetCredentialKey(PasswordCredential credential) =>
        $"{credential.Site.ToLowerInvariant()}\0{credential.Username}";

    private static async Task<(List<PasswordCredential> Credentials, int Skipped)> ReadCsvAsync(string path)
    {
        var credentials = new List<PasswordCredential>();
        int skipped = 0;

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        using IEnumerator<string[]> rows = ReadCsvRows(reader).GetEnumerator();
        if (!rows.MoveNext())
        {
            throw new InvalidDataException("CSV is empty.");
        }

        string[] header = rows.Current
            .Select(value => value.Trim().TrimStart('\uFEFF').ToLowerInvariant())
            .ToArray();
        int urlIndex = Array.IndexOf(header, "url");
        int usernameIndex = Array.IndexOf(header, "username");
        int passwordIndex = Array.IndexOf(header, "password");
        if (urlIndex < 0 || usernameIndex < 0 || passwordIndex < 0)
        {
            throw new InvalidDataException("CSV header does not contain required columns.");
        }

        int processedRows = 0;
        while (rows.MoveNext())
        {
            if (++processedRows > MaximumCsvRows)
            {
                throw new InvalidDataException("CSV has too many rows.");
            }

            string[] row = rows.Current;
            if (row.Length <= Math.Max(urlIndex, Math.Max(usernameIndex, passwordIndex)))
            {
                skipped++;
                continue;
            }

            string url = row[urlIndex].Trim();
            string username = row[usernameIndex];
            string password = row[passwordIndex];
            if (url.Length > 4_096 ||
                username.Length > 1_024 ||
                password.Length > 4_096 ||
                password.Length == 0 ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
            {
                skipped++;
                continue;
            }

            credentials.Add(new PasswordCredential
            {
                Site = uri.GetLeftPart(UriPartial.Authority),
                Username = username,
                Password = password
            });
        }

        return (credentials, skipped);
    }

    private static IEnumerable<string[]> ReadCsvRows(TextReader reader)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        int current;

        while ((current = reader.Read()) != -1)
        {
            char character = (char)current;
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }
            }
            else if (character == '"' && field.Length == 0)
            {
                inQuotes = true;
            }
            else if (character == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else if (character is '\r' or '\n')
            {
                if (character == '\r' && reader.Peek() == '\n')
                {
                    reader.Read();
                }

                fields.Add(field.ToString());
                field.Clear();
                yield return fields.ToArray();
                fields.Clear();
            }
            else
            {
                field.Append(character);
            }

            if (field.Length > MaximumCsvFieldLength)
            {
                throw new InvalidDataException("CSV field is too large.");
            }
        }

        if (inQuotes)
        {
            throw new InvalidDataException("CSV contains an unterminated quoted field.");
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            yield return fields.ToArray();
        }
    }

    private async Task SaveVaultAsync(
        byte[] key,
        byte[] salt,
        IReadOnlyList<PasswordCredential> credentials,
        bool overwrite)
    {
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(credentials);
        try
        {
            if (plaintext.LongLength > MaximumVaultBytes)
            {
                throw new IOException("Vault exceeds the maximum supported size.");
            }

            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
            byte[] tag = new byte[TagSizeBytes];
            byte[] ciphertext = new byte[plaintext.Length];
            using (var aes = new AesGcm(key, TagSizeBytes))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag);
            }

            var envelope = new VaultEnvelope
            {
                Version = CurrentVersion,
                Iterations = Pbkdf2Iterations,
                Salt = Convert.ToBase64String(salt),
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag),
                Ciphertext = Convert.ToBase64String(ciphertext)
            };
            byte[] serializedEnvelope = JsonSerializer.SerializeToUtf8Bytes(envelope);
            if (serializedEnvelope.LongLength > MaximumVaultBytes)
            {
                throw new IOException("Vault exceeds the maximum supported size.");
            }
            string? directory = Path.GetDirectoryName(_vaultPath);
            if (string.IsNullOrEmpty(directory))
            {
                throw new IOException("Vault directory is unavailable.");
            }

            Directory.CreateDirectory(directory);
            string temporaryPath = Path.Combine(directory, $"{Path.GetFileName(_vaultPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var file = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await file.WriteAsync(serializedEnvelope).ConfigureAwait(false);
                    file.Flush(flushToDisk: true);
                }

                File.Move(temporaryPath, _vaultPath, overwrite);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task<byte[]> DeriveKeyAsync(string password, byte[] salt)
    {
        return await Task.Run(() =>
            Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                KeySizeBytes)).ConfigureAwait(false);
    }

    private void ResetAutoLockTimer() =>
        _autoLockTimer.Change(_autoLockAfter, Timeout.InfiniteTimeSpan);

    private void AutoLock(object? state)
    {
        if (_disposing || _disposed)
        {
            return;
        }

        if (!_gate.Wait(0))
        {
            if (!_disposing && !_disposed)
            {
                _autoLockTimer.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
            }
            return;
        }

        try
        {
            if (!_disposing && !_disposed)
            {
                ClearInMemory();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ClearInMemory()
    {
        if (_key is not null)
        {
            CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }

        _salt = null;
        _credentials.Clear();
        _credentials = new List<PasswordCredential>();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed || _disposing)
        {
            throw new ObjectDisposedException(nameof(PasswordVaultService));
        }
    }

    private sealed class VaultEnvelope
    {
        public int Version { get; set; }
        public int Iterations { get; set; }
        public string Salt { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string Ciphertext { get; set; } = string.Empty;
    }
}
