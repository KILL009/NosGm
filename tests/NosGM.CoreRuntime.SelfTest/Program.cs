using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using NosGm.AI.Actions;
using NosGm.AI.Composites;
using NosGm.AI.Core;
using NosGm.AI.Decorators;
using NosGm.Algorithm.Monsters;
using NosGm.Core;
using NosGm.Domain;
using NosGm.Packets.Packets.ClientPackets;
using NosGm.Packets.Packets.CommandPackets;
using NosGm.PathFinder;

Check(Environment.Version.Major == 11, "running .NET 11");
foreach (Assembly assembly in new[]
{
    typeof(PacketFactory).Assembly, typeof(WalkPacket).Assembly,
    typeof(NosGM.PacketInspector.PacketTrace).Assembly,
    typeof(AStarPathFinder).Assembly, typeof(BehaviorTree).Assembly,
    typeof(MonsterAlgs).Assembly, typeof(AuthorityType).Assembly,
    typeof(NosGm.Master.Library.Client.ConfigurationServiceClient).Assembly,
    typeof(NosGm.Authentication.Client.AuthenticationGrpcClientOptions).Assembly,
    typeof(NosGm.Cluster.Wire.V1.ClusterNodeRole).Assembly
})
{
    Check(assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName ==
        ".NETCoreApp,Version=v11.0", $"actual net11.0 assembly: {assembly.GetName().Name}");
    Check(assembly != Assembly.GetExecutingAssembly(), "not linked production source");
    Console.WriteLine($"[PASS] Actual .NET 11 production assembly: {assembly.GetName().Name}");
}

var core = typeof(PacketFactory).Assembly;
Check(!core.GetTypes().Any(type => type.FullName?.Contains(".Networking.Communication.", StringComparison.Ordinal) == true ||
    type.FullName == "NosGm.Core.NetworkClient" || type.Name == "ObjectExtensions"),
    "legacy network or object serialization absent");
Check(!core.GetReferencedAssemblies().Any(reference =>
    reference.Name == "NosGm.LogServer" ||
    reference.Name == "System.Runtime.Serialization.Formatters" ||
    reference.Name == "System.Runtime.Remoting"), "legacy transport or logging assembly not referenced");

// Initialize the real serializer exactly as the legacy World does. Keep
// authority metadata and packet indexes; do not call any server handlers.
PacketFactory.Initialize<WalkPacket>();
const string walkText = "walk 12 34 0 5";
var walk = PacketFactory.Deserialize<WalkPacket>(walkText);
Check(walk != null && walk.XCoordinate == 12 && walk.YCoordinate == 34 &&
    walk.Unknown == 0 && walk.Speed == 5 && walk.OriginalHeader == "walk", "walk decode");
Check(PacketFactory.Serialize(walk) == walkText, "walk encode");
var keepAlive = PacketFactory.Deserialize<WalkPacket>("7 " + walkText, true);
Check(keepAlive != null && keepAlive.XCoordinate == 12 && keepAlive.YCoordinate == 34, "keepalive-prefixed packet");
Check(PacketFactory.Deserialize<WalkPacket>("walk 40000 34 0 5") == null, "overflow input is rejected");
var ncif = PacketFactory.Deserialize<NcifPacket>("ncif 2 123456789");
Check(ncif != null && ncif.Type == 2 && ncif.TargetId == 123456789 &&
    PacketFactory.Serialize(ncif) == "ncif 2 123456789", "ncif roundtrip");
Check(typeof(ItemTracePacket).GetCustomAttribute<PacketHeaderAttribute>()?.Authority == AuthorityType.GM, "ItemTrace authority");
Check(typeof(StaffPermissionPacket).GetCustomAttribute<PacketHeaderAttribute>()?.Authority == AuthorityType.ADMIN, "staff permission authority");
Check(typeof(CharacterCreatePacket).GetCustomAttribute<PacketHeaderAttribute>()?.IsCharScreen == true, "character-create contract");

// ASCII wire bytes have the same default encoding on the tested runtimes.
// Non-ASCII client encoding is deliberately a separate live acceptance gate.
byte[] ascii = Encoding.ASCII.GetBytes(walkText);
byte[] expectedWire = new[] { (byte)ascii.Length }
    .Concat(ascii.Select(value => unchecked((byte)~value))).Append((byte)255).ToArray();
Check(new WorldCryptography().Encrypt(walkText).SequenceEqual(expectedWire), "ASCII wire framing");
Console.WriteLine("[PASS] Production packet serializer, authority metadata and ASCII framing.");

// Synthetic credentials only; verify lower-cost PBKDF2 format independently.
const string password = "synthetic-foundation-3";
Check(PasswordHashService.TryHashPassword(password, out string first), "hash password");
Check(PasswordHashService.TryHashPassword(password, out string second) && first != second, "unique salts");
Check(PasswordHashService.VerifyPassword(first, password, false, out bool upgrade) && !upgrade, "current credential verifies");
Check(!PasswordHashService.VerifyPassword(first, "incorrect", false, out _), "bad credential rejected");
Check(!PasswordHashService.VerifyPassword("nosgm$malformed", password, false, out _), "malformed hash rejected");
byte[] salt = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
byte[] legacyKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, 10000, HashAlgorithmName.SHA256, 32);
string legacyHash = string.Join("$", "nosgm", "pbkdf2-sha256", "v1", "10000", Convert.ToBase64String(salt), Convert.ToBase64String(legacyKey));
Check(PasswordHashService.VerifyPassword(legacyHash, password, false, out upgrade) && upgrade, "old-cost PBKDF2 verifies and requests upgrade");
string sha = Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(password)));
Check(PasswordHashService.VerifyPassword(sha, password, true, out upgrade) && upgrade, "legacy digest upgrade");
Check(!PasswordHashService.VerifyLoginPayload(sha, sha, true, true, out _, out _), "replaying stored digest under legacy crypto rejected");
Console.WriteLine("[PASS] Password hashing compatibility, salt uniqueness and negative authentication cases.");

// Existing independent Dijkstra oracle now executes against the real DLL.
MovementScenarios.Run();
var coordinateA = new PathNode(3, 7);
var coordinateB = new PathNode(3, 7) { G = 12, F = 42, Closed = true };
Check(coordinateA == coordinateB && coordinateA.Equals(coordinateB) &&
    coordinateA.GetHashCode() == coordinateB.GetHashCode() && !(coordinateA != coordinateB),
    "PathNode equality depends on coordinates, not transient route state");
Check(coordinateA != new PathNode(7, 3) && !(coordinateA == new PathNode(7, 3)),
    "PathNode inequality for different coordinates");
Console.WriteLine("[PASS] PathNode equality operators agree with Equals and GetHashCode.");

var board = new Blackboard();
board.Set("counter", 7);
Check(board.HasKey("counter") && board.Get<int>("counter") == 7 && board.Get<string>("counter") == null, "typed blackboard");
board.Remove("counter");
Check(!board.HasKey("counter"), "blackboard removal");
var left = new ScriptedNode(BehaviorStatus.Success, BehaviorStatus.Success);
var right = new ScriptedNode(BehaviorStatus.Running, BehaviorStatus.Success, BehaviorStatus.Failure);
var sequence = new BehaviorTree(new SequenceNode(left, right), board);
Check(sequence.Tick() == BehaviorStatus.Running && left.Calls == 1, "sequence running");
Check(sequence.Tick() == BehaviorStatus.Success && left.Calls == 1, "sequence resumes current child");
Check(sequence.Tick() == BehaviorStatus.Failure && left.Calls == 2, "sequence resets after completion");
var failing = new ScriptedNode(BehaviorStatus.Failure, BehaviorStatus.Failure);
var succeeding = new ScriptedNode(BehaviorStatus.Running, BehaviorStatus.Success, BehaviorStatus.Success);
var selector = new BehaviorTree(new SelectorNode(failing, succeeding));
Check(selector.Tick() == BehaviorStatus.Running && failing.Calls == 1, "selector running");
Check(selector.Tick() == BehaviorStatus.Success && failing.Calls == 1, "selector resumes");
Check(selector.Tick() == BehaviorStatus.Success && failing.Calls == 2, "selector resets");
var inverter = new InverterNode(new ScriptedNode(BehaviorStatus.Success, BehaviorStatus.Failure, BehaviorStatus.Running));
Check(inverter.Tick(board) == BehaviorStatus.Failure && inverter.Tick(board) == BehaviorStatus.Success &&
    inverter.Tick(board) == BehaviorStatus.Running, "inverter contract");
var repeater = new RepeatNode(new ScriptedNode(BehaviorStatus.Success, BehaviorStatus.Success), 2);
Check(repeater.Tick(board) == BehaviorStatus.Running && repeater.Tick(board) == BehaviorStatus.Success, "bounded repetition");
Check(new WaitNode(TimeSpan.Zero).Tick(board) == BehaviorStatus.Success, "zero-delay wait");
Console.WriteLine("[PASS] Real AI behavior tree, sequence, selector, decorators and blackboard.");

// Preserve valid formula outputs; reject unsupported categories without inventing damage.
Check(MonsterAlgs.GetDefense(0, 0, 10, 1, 0, 0) == 37, "melee defense");
Check(MonsterAlgs.GetDefense(0, 1, 10, 1, 0, 0) == 38, "range defense");
Check(MonsterAlgs.GetDefense(0, 2, 10, 1, 0, 0) == 31, "magic defense");
foreach (byte invalid in new byte[] { 3, 255 })
{
    bool rejected = false;
    try { MonsterAlgs.GetDefense(0, invalid, 10, 1, 0, 0); }
    catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "attackType") { rejected = true; }
    Check(rejected, "unsupported defense attack type rejected");
}
Console.WriteLine("[PASS] Monster defense accepted types unchanged; invalid attack type fails closed.");
Console.WriteLine("[PASS] Foundation 3.0 production-assembly self-test.");
Foundation16Scenarios.Run();
await Foundation17Scenarios.RunAsync();
await Foundation18Scenarios.RunAsync();
await LoginIngressScenarios.RunAsync();
PacketInspectorScenarios.Run();

static void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException("Foundation 3.0 regression: " + description);
}

sealed class ScriptedNode(params BehaviorStatus[] outcomes) : IBehaviorNode
{
    private readonly Queue<BehaviorStatus> _outcomes = new(outcomes);
    public int Calls { get; private set; }
    public BehaviorStatus Tick(Blackboard blackboard)
    {
        Calls++;
        return _outcomes.Dequeue();
    }
}
