using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.SqlClient;
using NosGm.DAL.Management;
using NosGM.Management;

#if MANAGEMENT_SQL_HOST_INTEGRATION
if (args.SequenceEqual(new[] { "--sql-host-integration" }))
{
    SqlIntegrationChecks.Run((reader, writer, admin) =>
        ManagementSqlHostChecks.Run(reader, writer, admin).GetAwaiter().GetResult());
    return;
}
#endif
if (args.SequenceEqual(new[] { "--self-test" }))
{
    LocalProfile.VerifyOnWindows();
    await ManagementHostSelfTest.Run();
    return;
}
if (args.SequenceEqual(new[] { "--generate-key" }))
{
    string key = StaffKeyRegistry.NewToken();
    Console.WriteLine("Store the access key privately. Configure only its SHA-256 digest.");
    Console.WriteLine("Access key: " + key);
    Console.WriteLine("SHA-256: " + StaffKeyRegistry.Digest(key));
    return;
}
var save = args.SequenceEqual(new[] { "--save-setup" });
var resume = args.SequenceEqual(new[] { "--resume" });
var setup = save || resume || args.SequenceEqual(new[] { "--setup" });
var monitor = args.SequenceEqual(new[] { "--audit-status" });
var check = args.SequenceEqual(new[] { "--check-config" });
if (!setup && !monitor && !check && (args.Length != 0 || Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_ENABLE_LOCAL") != "1"))
{
    Console.Error.WriteLine("Management host disabled. See docs/ManagementToolFoundation.md for local-only setup.");
    Environment.ExitCode = 1;
    return;
}

string stage = "port";
try
{
    if (monitor)
    {
        stage = "audit monitor";
        var config = ValidateConnection("NOSGM_MANAGEMENT_MONITOR_CONNECTION");
        using var sql = new SqlConnection(config.ConnectionString);
        await sql.OpenAsync();
        using var query = new SqlCommand(AuditMonitor.Pending, sql) { CommandTimeout = 10 };
        int pending = (int)await query.ExecuteScalarAsync();
        Console.WriteLine($"Audit starts older than five minutes without completion = {pending}");
        Environment.ExitCode = pending == 0 ? 0 : 2;
        return;
    }
    if (setup)
    {
        stage = "consola interactiva de Windows x64";
        LocalSetup.RequireConsole();
    }
    stage = "perfil local de Windows";
    if (save) Console.WriteLine("Se guardarán contraseñas SQL y PFX con DPAPI para este usuario. No uses una cuenta compartida.");
    var profile = new LocalProfile(save, resume);
    stage = "port";
    var portText = setup ? profile.Ask("Puerto HTTPS [7443]") : Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_PORT");
    if (!int.TryParse(string.IsNullOrEmpty(portText) ? "7443" : portText, out int port) ||
        port is < 1024 or > 65535)
        throw new InvalidOperationException("Invalid local port.");

    stage = "TLS certificate";
    using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
        setup ? profile.Ask("Ruta completa del certificado PFX").Trim('"') : Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_TLS_PFX") ?? throw new InvalidOperationException("TLS certificate required."),
        setup ? profile.Secret("Contraseña del PFX") : Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_TLS_PFX_PASSWORD"),
        X509KeyStorageFlags.DefaultKeySet);
    if (!certificate.HasPrivateKey || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
        certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
        throw new InvalidOperationException("Valid TLS private key/certificate required.");

    if (setup && (!certificate.MatchesHostname("127.0.0.1") || !certificate.Verify()))
        throw new InvalidOperationException();
    stage = "staff keys";
    var keys = setup ? new StaffKeyRegistry(new[] { new CredentialRecord(
        profile.Ask("ID de cuenta autorizada"), profile.Ask("SHA-256 de la clave administrativa (64 caracteres hexadecimales)")) })
        : StaffKeyRegistry.FromJson(Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_KEYS"));
    stage = "SQL settings";
    var host = setup ? profile.Ask("Servidor SQL con certificado de confianza") : null;
    var catalog = setup ? profile.Ask("Base de datos de pruebas") : null;
    var reader = ValidateConnection("NOSGM_MANAGEMENT_READ_CONNECTION", setup ? LocalSetup.Connection(profile, host, catalog, "lectura") : null);
    var writer = ValidateConnection("NOSGM_MANAGEMENT_AUDIT_CONNECTION", setup ? LocalSetup.Connection(profile, host, catalog, "auditoría") : null);
    if (!string.Equals(reader.DataSource, writer.DataSource, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(reader.InitialCatalog, writer.InitialCatalog, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(reader.UserID, writer.UserID, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Reader and writer must be distinct SQL principals for the same database.");

    stage = "session directory";
    var directory = setup ? profile.Ask("Carpeta privada existente para registros y casos").Trim('"') : Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_SESSION_DIR");
    if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        throw new InvalidOperationException();
    var journal = new SessionJournal(directory);
    if (check || setup)
    {
        using var probe = new FileStream(Path.Combine(directory, Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
        probe.WriteByte(0);
        probe.Flush(true);
        foreach (var config in new[] { reader, writer })
        {
            stage = config == reader ? "SQL reader" : "SQL writer";
            using var connection = new SqlConnection(config.ConnectionString);
            await connection.OpenAsync();
            using var command = new SqlCommand("SELECT 1", connection) { CommandTimeout = 5 };
            await command.ExecuteScalarAsync();
        }
        Console.WriteLine("Configuration, journal probe and both SQL connections passed. Grants and schema require separate review.");
        if (save)
        {
            stage = "guardar perfil nuevo (no se sobrescribe un perfil existente)";
            if (LocalSetup.Ask("Escribe GUARDAR para proteger el perfil con Windows") != "GUARDAR") return;
            profile.Save();
        }
        if (!setup || LocalSetup.Ask("Escribe INICIAR para abrir la consola local") != "INICIAR") return;
    }
    stage = "local host";
    var factory = new ManagementReadFactory(() => new SqlConnection(reader.ConnectionString),
        () => new SqlConnection(writer.ConnectionString), new ManagementReadConcurrencyGate(),
        ManagementReadTargetScope.LowerAuthorityOrSelf);
    var sessions = new ManagementSessions(TimeProvider.System, TimeSpan.FromMinutes(15));
    var app = ManagementHost.Build(port, certificate, keys, sessions, factory.Create, journal);
    Console.WriteLine($"NosGM Management listens locally at https://127.0.0.1:{port}. No public bind.");
    await app.RunAsync();
}
catch (Exception)
{
    // No input, connection strings, certificate paths, or exception messages in host output.
    Console.Error.WriteLine($"Management check failed at {stage}. See docs/ManagementToolFoundation.md.");
    Environment.ExitCode = 1;
}

static SqlConnectionStringBuilder ValidateConnection(string name, string supplied = null)
{
    var connection = new SqlConnectionStringBuilder(supplied ?? Environment.GetEnvironmentVariable(name) ??
        throw new InvalidOperationException("Separate SQL connections required."));
    // Operator supplies explicit least-privilege SQL identities and a real trusted server certificate.
    if (string.IsNullOrWhiteSpace(connection.DataSource) || string.IsNullOrWhiteSpace(connection.InitialCatalog) ||
        string.IsNullOrWhiteSpace(connection.UserID) || string.IsNullOrWhiteSpace(connection.Password) ||
        string.Equals(connection.UserID, "sa", StringComparison.OrdinalIgnoreCase) ||
        connection.IntegratedSecurity || connection.TrustServerCertificate ||
        connection.Encrypt == SqlConnectionEncryptOption.Optional || !string.IsNullOrEmpty(connection.AttachDBFilename))
        throw new InvalidOperationException("Encrypted least-privilege SQL connection required.");
    connection.PersistSecurityInfo = false;
    connection.Enlist = false;
    connection.ConnectTimeout = 5;
    return connection;
}
