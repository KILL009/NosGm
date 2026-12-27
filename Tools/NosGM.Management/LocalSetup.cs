using Microsoft.Data.SqlClient;
using System.Text;

namespace NosGM.Management;

internal static class LocalSetup
{
    internal static void RequireConsole()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess ||
            Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new InvalidOperationException();
        Console.WriteLine("NosGM Management · Configuración para pruebas locales");
        Console.WriteLine("Usa una base aislada. No se crean usuarios, certificados ni tablas. Esc cancela una contraseña.");
    }

    internal static string Ask(string prompt)
    {
        Console.Write(prompt + " > ");
        return Console.ReadLine()?.Trim() ?? throw new InvalidOperationException();
    }

    internal static string Secret(string prompt)
    {
        Console.Write(prompt + " (oculta) > ");
        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(true);
            if (key.Key == ConsoleKey.Escape) throw new OperationCanceledException();
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return value.ToString(); }
            if (key.Key == ConsoleKey.Backspace && value.Length > 0) value.Length--;
            else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
            if (value.Length > 1024) throw new InvalidOperationException();
        }
    }

    internal static string Connection(LocalProfile profile, string host, string catalog, string role)
    {
        return new SqlConnectionStringBuilder
        {
            DataSource = host, InitialCatalog = catalog,
            UserID = profile.Ask("Usuario SQL de " + role), Password = profile.Secret("Contraseña SQL de " + role),
            Encrypt = SqlConnectionEncryptOption.Mandatory, TrustServerCertificate = false
        }.ConnectionString;
    }
}
