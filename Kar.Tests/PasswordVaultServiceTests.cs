using Kar.Settings;
using Xunit;

namespace Kar.Tests;

public sealed class PasswordVaultServiceTests
{
    [Fact]
    public async Task VaultEncryptsImportedCsvAndCanBeUnlockedAfterRestart()
    {
        string root = Path.Combine(Path.GetTempPath(), $"kar-vault-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string vaultPath = Path.Combine(root, "vault.json");
        string csvPath = Path.Combine(root, "passwords.csv");
        const string masterPassword = "correct horse battery staple";
        const string importedPassword = "p,ass\"word-should-not-be-plain";

        try
        {
            await File.WriteAllTextAsync(
                csvPath,
                "name,url,username,password\r\nExample,https://example.com/login,alice,\"p,ass\"\"word-should-not-be-plain\"\r\n");

            using (var vault = new PasswordVaultService(vaultPath))
            {
                string created = await vault.CreateVaultAsync(masterPassword);
                Assert.StartsWith("Хранилище создано", created);

                string imported = await vault.ImportCsvFileAsync(csvPath);
                Assert.Contains("Импортировано паролей: 1", imported);
                Assert.Equal(1, (await vault.GetStatusAsync()).CredentialCount);

                await vault.LockVaultAsync();
                Assert.False((await vault.GetStatusAsync()).Unlocked);
            }

            string encryptedFile = await File.ReadAllTextAsync(vaultPath);
            Assert.DoesNotContain(importedPassword, encryptedFile, StringComparison.Ordinal);
            Assert.DoesNotContain("alice", encryptedFile, StringComparison.Ordinal);

            using var reopenedVault = new PasswordVaultService(vaultPath);
            Assert.StartsWith("Ошибка:", await reopenedVault.UnlockVaultAsync("incorrect master password"));
            Assert.StartsWith("Хранилище разблокировано", await reopenedVault.UnlockVaultAsync(masterPassword));
            PasswordVaultStatus status = await reopenedVault.GetStatusAsync();
            Assert.True(status.Unlocked);
            Assert.Equal(1, status.CredentialCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CreateVaultRejectsShortMasterPassword()
    {
        string root = Path.Combine(Path.GetTempPath(), $"kar-vault-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var vault = new PasswordVaultService(Path.Combine(root, "vault.json"));

            string result = await vault.CreateVaultAsync("short");

            Assert.StartsWith("Ошибка:", result);
            Assert.False((await vault.GetStatusAsync()).Exists);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
