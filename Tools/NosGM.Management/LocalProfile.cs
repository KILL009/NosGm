using System.Security.Cryptography;
using System.Text.Json;

namespace NosGM.Management;

internal sealed class LocalProfile
{
    private readonly Dictionary<string,string> values = new();
    private readonly bool resume;
    private readonly bool save;
    private static string Location => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NosGM", "management-v1.dpapi");

    internal LocalProfile(bool save, bool resume)
    {
        this.resume = resume;
        this.save = save;
        if (!resume) return;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var file = new FileInfo(Location);
        if (file.Length > 65536) throw new InvalidDataException();
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(Location), null, DataProtectionScope.CurrentUser);
        try { values = JsonSerializer.Deserialize<Dictionary<string,string>>(plain) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal string Ask(string prompt) => Get(prompt, LocalSetup.Ask);
    internal string Secret(string prompt) => Get(prompt, LocalSetup.Secret);
    private string Get(string prompt, Func<string,string> input)
    {
        if (resume) return values[prompt] ?? throw new InvalidDataException();
        var result = input(prompt);
        if (save) values.Add(prompt, result);
        return result;
    }

    internal void Save()
    {
        if (!save) return;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var plain = JsonSerializer.SerializeToUtf8Bytes(values);
        try
        {
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            if (encrypted.Length > 65536) throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(Location));
            using var output = new FileStream(Location, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(encrypted);
            output.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
