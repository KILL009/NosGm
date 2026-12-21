using NosGm.Authentication.Client;
using NosGm.Cluster.Contracts.V1;
using NosGm.Core;
using NosGm.Core.Diagnostics;
using NosGm.Domain;
using NosGm.Master.Library.Client;
using NosGm.Master.Library.Interface;
using WireV1 = NosGm.Cluster.Wire.V1;

internal static class Foundation16Scenarios
{
    public static void Run()
    {
        var library = typeof(ConfigurationServiceClient).Assembly;
        Check(library.GetName().Name == "NosGm.Master.Library", "actual Master.Library identity");
        Check(!library.GetReferencedAssemblies().Any(reference =>
            reference.Name == "NosGm.SCS" || reference.Name == "NosGm.DAL" ||
            reference.Name == "System.Runtime.Remoting" ||
            reference.Name == "System.Runtime.Serialization.Formatters"), "no legacy dependencies");
        Check(library.GetType("NosGm.Master.Library.Client.AuthentificationServiceClient") == null &&
            library.GetType("NosGm.Master.Library.Client.CommunicationServiceClient") == null &&
            library.GetType("NosGm.Master.Library.Interface.GameforgeAuthTicketStore") == null,
            "no legacy transport proxy or duplicate ticket authority");

        Check(typeof(ConfigurationServiceClient).GetProperty("Instance") == null,
            "modern configuration lifetime is explicit");
        // Exercise the real facade's fail-closed constructor, without reading
        // production secrets, trusting a certificate or contacting a network.
        Expect<ArgumentNullException>(() => ConfigurationServiceClient.Create(null), "missing options");
        var loginOptions = AuthenticationGrpcClientOptions.Load(ClusterNodeRole.Login,
            variable => variable switch
            {
                AuthenticationGrpcClientOptions.CertificatePathVariable => Path.GetFullPath("synthetic-login.pfx"),
                AuthenticationGrpcClientOptions.CallerInstanceIdVariable => "foundation16-login-test",
                _ => null
            });
        Expect<InvalidOperationException>(() => ConfigurationServiceClient.Create(loginOptions),
            "Login denied before certificate loading");
        Check(typeof(ModernWorldPermitAdmission).Assembly == library,
            "modern World permit bridge is in actual Master.Library assembly");
        Expect<ArgumentNullException>(() => new ModernWorldPermitAdmission(null),
            "missing World admission options denied");
        Expect<InvalidOperationException>(() => new ModernWorldPermitAdmission(loginOptions),
            "World admission rejects Login identity before certificate loading");
        int mutations = 0;
        ConfigurationServiceClient.RunWithConfigurationMutationBarrier(() => mutations++);
        Check(mutations == 1, "real configuration mutation barrier");
        Expect<ArgumentNullException>(() => ConfigurationServiceClient.RunWithConfigurationMutationBarrier(null),
            "null mutation rejected");
        foreach (EventType eventType in new[] { EventType.INSTANTBATTLE, EventType.LOD, EventType.DROPRATE, EventType.OpenWorldBoss })
            Check(CommunicationGlobalEventMapper.ToDomain(CommunicationGlobalEventMapper.ToWire(eventType)) == eventType,
                "typed event roundtrip " + eventType);
        Expect<InvalidOperationException>(() => CommunicationGlobalEventMapper.ToDomain((WireV1.CommunicationGlobalEventType)int.MaxValue),
            "unknown wire event fails closed");

        // Synthetic login packet: no real account, credential or client digest.
        string token = Guid.NewGuid().ToString("D");
        Guid installation = Guid.NewGuid();
        string packet = $"NoS0576 {token}  {installation:D} ABCD1234 5\v0.9.3.3257 0 {new string('A', 32)}";
        Check(GameforgeLoginPacketParser.TryParse(packet, out var parsed, out _) &&
            parsed.InstallationId == installation && parsed.CountryId == 5, "synthetic login parsed");
        Check(GameforgeLoginPacketParser.TryParse(packet + "\0", out _, out _), "single terminal delimiter");
        Check(!GameforgeLoginPacketParser.TryParse(packet + "\0\0", out _, out _), "repeated delimiter rejected");
        Check(!GameforgeLoginPacketParser.TryParse(packet.Replace(" 5\v", " 10\v"), out _, out _),
            "unsupported country rejected");
        Check(!GameforgeLoginPacketParser.TryParse(packet + new string('A', GameforgeLoginPacketParser.MaximumPacketLength), out _, out _),
            "oversized login rejected");

        byte[] initial = [0x41, 0x52, 0x0E];
        byte[] tail = [0x90, 0x91, 0xFF, 0x22];
        byte[] combined = initial.Concat(tail).ToArray();
        for (int splitAt = 1; splitAt < initial.Length; splitAt++)
        {
            var buffer = new InitialWorldFrameBuffer();
            byte[] first = combined[..splitAt];
            var pending = buffer.Append(first);
            Check(pending.Status == InitialWorldFrameStatus.Buffered && pending.PendingBytes == splitAt,
                "fragment buffered");
            Array.Fill(first, (byte)0); // The caller can reuse its receive buffer.
            var split = buffer.Append(combined[splitAt..]);
            Check(split.Status == InitialWorldFrameStatus.Split && split.Frame.SequenceEqual(initial) &&
                split.Remainder.SequenceEqual(tail) && split.Fragments == 2, "fragmented frame and tail preserved");
            Check(buffer.Append(tail).Status == InitialWorldFrameStatus.PassThrough,
                "post-handshake packets no longer split");
        }

        var joined = new InitialWorldFrameBuffer().Append(combined);
        Check(joined.Status == InitialWorldFrameStatus.Split && joined.Frame.SequenceEqual(initial) &&
            joined.Remainder.SequenceEqual(tail), "coalesced input");
        var exact = new InitialWorldFrameBuffer().Append(initial);
        Check(exact.Status == InitialWorldFrameStatus.Split && exact.Remainder.Length == 0, "exact input");
        Check(new InitialWorldFrameBuffer().Append([0x0E, 0x41]).Status == InitialWorldFrameStatus.Buffered,
            "leading terminator alone does not establish a frame");
        int limit = InitialWorldFrameBuffer.MaximumInitialCustomParameterBytes;
        var bounded = new InitialWorldFrameBuffer();
        var full = new byte[limit];
        Check(bounded.Append(full).PendingBytes == limit, "exact buffer limit");
        Check(bounded.Append([0x0E]).Status == InitialWorldFrameStatus.Rejected, "oversized fragment rejected");
        Check(bounded.Append(initial).Status == InitialWorldFrameStatus.Rejected, "rejected connection stays rejected");
        Check(new InitialWorldFrameBuffer().Append(new byte[limit + 1]).Status == InitialWorldFrameStatus.Rejected,
            "oversized initial chunk rejected");
        full[limit - 1] = 0x0E;
        Check(new InitialWorldFrameBuffer().Append(full).Status == InitialWorldFrameStatus.Split,
            "exact limit valid frame");

        var guard = new ConnectionPacketRateGuard();
        var before = PacketSecurityMonitor.Instance.Capture();
        Check(guard.Check(32).Allowed, "valid transport packet permitted");
        var invalid = guard.Check(0);
        Check(!invalid.Allowed && invalid.Reason == PacketSecurityReasons.InvalidMessage, "empty transport packet blocked");
        var oversized = guard.Check(ConnectionPacketRateGuard.MaximumMessageBytes + 1);
        Check(!oversized.Allowed && oversized.Disconnect && oversized.Reason == PacketSecurityReasons.OversizedMessage,
            "oversized transport packet disconnects");
        Check(new ConnectionPacketRateGuard().Check(32).Allowed, "other connection unaffected");
        Check(new HandlerPacketRateGuard("walk").Check().Allowed, "handler guard exercised");
        var after = PacketSecurityMonitor.Instance.Capture();
        Check(after.TransportAccepted - before.TransportAccepted == 2 &&
            after.TransportBlocked - before.TransportBlocked == 2 &&
            after.Disconnects - before.Disconnects == 1 &&
            after.OversizedMessages - before.OversizedMessages == 1 &&
            after.HandlerAccepted - before.HandlerAccepted == 1,
            "actual transport and handler security metrics");
        Console.WriteLine("[PASS] Foundation 16.0 typed Master.Library, bounded initial TCP frame and packet security guards.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Foundation 16.0 regression: " + description);
    }

    private static void Expect<T>(Action action, string description) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Foundation 16.0 expected rejection: " + description);
    }
}
