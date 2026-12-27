using System.Security.Cryptography;
using System.Text.Json;

namespace NosGM.Management;

internal sealed class LocalProfile
{
    private readonly Dictionary<string,string> values = new();
    private readonly bool resume;
    private readonly bool save;
    private readonly string location;
    private static string Location => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NosGM", "management-v1.dpapi");

    internal LocalProfile(bool save, bool resume) : this(save, resume, Location) { }

    private LocalProfile(bool save, bool resume, string path)
    {
        location = path;
        this.resume = resume;
        this.save = save;
        if (!resume) return;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var file = new FileInfo(location);
        if (file.Length > 65536) throw new InvalidDataException();
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(location), null, DataProtectionScope.CurrentUser);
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

    internal static void VerifyOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("management-profile-");
        try
        {
            string path = Path.Combine(folder.FullName, "test.dpapi");
            var source = new LocalProfile(true, false, path);
            source.values.Add("probe", "synthetic-profile");
            source.Save();
            if (new LocalProfile(false, true, path).Secret("probe") != "synthetic-profile")
                throw new InvalidDataException();
            var bytes = File.ReadAllBytes(path);
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(path, bytes);
            try { _ = new LocalProfile(false, true, path); }
            catch (CryptographicException) { return; }
            throw new InvalidDataException();
        }
        finally { folder.Delete(true); }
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
            Directory.CreateDirectory(Path.GetDirectoryName(location));
            using var output = new FileStream(location, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(encrypted);
            output.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
