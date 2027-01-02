# World transport and gameplay ownership

Scope is the 295 paths listed for PR 302 at 16667f28. This is a component
inventory with targeted source review of the World paths. It is not a
line-by-line review of the 108 DAL changes or a production migration.

## Transport boundary

The existing Framework World can explicitly call
`NetworkManager<WorldCryptography>.StartLoopbackWorld(port, packetHandler, sessionLimit)`
instead of constructing its SCS listener in an isolated process. The factory
binds IPv4 loopback only. Use the same World handler type as the existing host.
It must not run beside another manager in the same process because session
and game services have shared static state. Default startup is unchanged. For an isolated original World process only,
set NOSGM_LAB_WORLD_TRANSPORT=modern-loopback with the configured IP
127.0.0.1 and a session limit from 1 through 128. An unset or empty
variable selects SCS. Every other nonempty value, including whitespace or
a misspelling, fails before Master authentication. ConfigureWorldListener
validates the modern address and limit at the same point. Port retries reuse
the selected transport. The SQL admission tests use this same factory. The TCP listener and Master registration use the same configured
limit. A socket occupies a slot before authentication until its worker exits.
The two-argument factory retains the original ceiling of 128 for callers
without an explicit limit. Unset the variable to return to SCS. Use a disposable environment
for all services. The switch changes the listener only and does not isolate
the configured database, Master or plugins.

World aborts on rejected Master authentication before opening the listener.
Channel registration uses the bound port. A missing or nonpositive channel
ID or an exception stops the listener and aborts startup without a keypress.
The SQL probe simulates refusal and an exception on each transport, then
binds the same port again and registers with the isolated Master service.

The shared ModernTcpServer and ModernTcpConnection own the socket, initial
parameter buffering, rate checks, bounded priority queues and shutdown.
Framework socket operations use Begin/End and close on cancellation. The
.NET 11 implementation retains its asynchronous socket API and inspector.
WorldFrameReader bounds subsequent encrypted frames for both hosts.
WorldNetworkClient delivers owned frames into the original SessionManager
and ClientSession via INetworkClient. SCS adapts to that same frame event.
Only the original session decides account admission and invokes handlers.
Transport negotiation by itself grants no access.

## Ownership and retirement

| Area | Keep as authority | Overlap and disposition |
| --- | --- | --- |
| Login, RPC, SQL, packet guards, pathfinding, telemetry | Original auth checks, shared contracts, DAL, Core and PathFinder | Preserve regression infrastructure. These are not parallel World gameplay handlers. |
| Admission, character list and map | ClientSession, existing entry and selection handlers | LocalPolicy, LocalCharacterScreen, and ModernWorldSessionAdmission implement a separate synthetic route. Never register them on the original manager. |
| Movement, AI, skills, combat | WalkPacketHandler, UseSkillPacketHandler, original GameObject runtime | The Login lab checks player positions only. Original World handles attacks, damage and respawn. |
| XP, drops, equipment, bags | GetPacketHandler, WearPacketHandler, RemovePacketHandler, UseItemPacketHandler and original inventory | Only original World loads equipment for the admission tests. |
| Trade | ExchangeRequestPacketHandler and existing trade commit service | Original TCP handlers drive the SQL conservation test. The lab negotiation is retired. |
| NPC shops | BuyPacketHandler and SellPacketHandler | The private shop and receipt simulation have been removed. Test the original handlers on both transports. |
| Chat and groups | SayPacketHandler, WhisperPacketHandler, GroupSayPacketHandler, Group, PinvPacketHandler, PJoinPacketHandler, PLeavePacketHandler | The private chat hub is retired. Use original World broadcasts and Master whispers. |

## Evidence required for cutover

Run the Windows frame-tail regression for the Framework bridge and the
.NET 11 pilot for the shared framing path. The latter still drives the
private fixture. Before deleting it, run original World with an isolated
account and database, exercise real Login, handler dispatch and teardown,
compare both transports, and move each assertion to the original route.
Neither the loopback adapter nor a passing fixture certifies a retail
client, transfers GameObject to .NET 11 or removes SCS from other services.

## Original World SQL regression

The Windows frame-tail job launches a disposable LocalDB instance and creates
the compiled EF6 model there. The original Master communication service runs
on loopback. The probe registers a synthetic Login session via RPC, then sends
World entry and selection over TCP. It checks the SQL character list, rejects
an inactive slot, reconnects, confirms active selection and exercises disconnect
both before and after ServerManager.ChangeMap. There must be exactly one
SelectPacket handler. The former SelectPacketHandler.cs retains the life
scheduler only. Channel 51 spawn rules and fishing logs use the shared selector.

The third account wears a dyed hat, a main weapon and a weapon skin.
The character list must show the skin and dye. Both an existing observer
and the reconnecting hero check the original World spawn prefix including
the dye and separate weapon and skin slots. SQL readback verifies the
three instance IDs, wear slots and designs after logout. The private Login probe reads active slot identities only.

After game_start, check the original map registry and the selecting socket's
c_info, eq, at and c_map frames in order. The equipped character must see
the dye, weapon and skin in eq. Check the spawn coordinates against the SQL
fixture on entry and reconnect. The client sends walk for a wall, an out-of-bounds tile and a valid
neighbor. After reconnect the player walks four round trips of eight
steps. The sender and two other clients must receive each movement with
the server speed despite the client claiming 99. SQL must retain all
three final positions. The original CharacterSaveEventHandler runs through
BasicEventPipelineAsync. After teardown the probe reads the saved position
through CharacterDAO and checks it on a new session while the observer
stays connected. This does not cover Login.exe, production migrations,
crash recovery or a retail client. Keep private gameplay scenarios until
their remaining assertions have equivalent coverage through original handlers.

### Companions

The third account also has one active SQL pet. Check the selection preview,
the loaded Mate identity and the observer's spawn notification. After trade,
send ptctl from the other player and then from the owner against a wall.
Neither command may move the pet. A valid owner command must update the
base map coordinates and reach both clients with the server speed. The
observer must see the pet leave before its owner. Reload the roster through
MateDAO to verify identity, skin and team membership. Autonomous pursuit
and follow are tested separately in the .NET 11 navigation tests.

### Skill and loot fixtures

The same disposable World also seeds a single-target skill for one character
only. After reconnect and the normal revival window, the client sends u_s
against the other player. The probe checks the non-PvP refusal, then enables
PvP on the disposable map only. It requires nonlethal HP loss, a blocked
cooldown retry, unchanged caster coordinates and su replies on both sockets.
No production skill data or damage formulas are replaced.

Before reconnect, the same TCP client targets a disposable one-HP monster.
The probe advances an original MapMonster.StartLife tick because this host
does not run the global monster worker. It checks kill credit, attacker-only
XP, the hit and owned ground drop on both sockets, and saved XP on reconnect.
The first child runs with auto-loot disabled. The guaranteed drop has a
stackable item definition in LocalDB. During the reservation window an
ungrouped observer attempts pickup, then the owner collects it. Both sockets
must receive the get reply. Each retries with a fresh sequence number.
The test compares item ID, slot and quantity across the original save handler,
SQL readback and reconnect. The fixture also creates an original Group
and two assigned drops. ByOrder protects the first until Everyone permits
the peer to collect it. For the second, both TCP sessions must advance their
sequence numbers while the fixture holds the handler's dropped-list lock.
Either player can win. Both sockets must report the same winner and SQL must
preserve the resulting quantities after logout.

A second child uses a separate catalog on the same private LocalDB instance
and enables auto-loot. The TCP kill must credit the attacker directly.
The fixture then calls MapInstance.DropItemByMonster with fixed quantities
for the same two group members. A quest drop stays with the owner without
advancing ByOrder. Three ordinary drops go to the peer, hero and peer.
Everyone preserves the specified owner. Each delivery checks both inventories
and the ground list. The hero reconnects and both final SQL totals must match
(4 and 11). This does not exercise party invitations or random drop rates.

## Legacy listener comparison

The third child starts the existing Framework constructor on 127.0.0.1 with
a fresh catalog and repeats the manual scenario. Each session checks its
concrete client type before admission. The two listeners share the same
assertions, including concurrent pickup and SQL readback. This compares
behavior on loopback, not retail traffic or throughput.

LegacyScsListener in Framework Core owns SCS subscriptions, protocol setup
and shutdown. NetworkManager uses INetworkClient callbacks for both paths.
The .NET 11 Core compile list excludes the legacy adapter. Master RPC and
the default listener still use SCS.

## Equipment identity

All three runs seed two level-one rings through the original inventory API.
The TCP client equips the first, swaps to the second and swaps back.
GenerateStatChar must report fire resistance bonuses of 7, 13 and 7.
After reconnect both IDs and slots must match SQL. Two remove commands
must restore baseline resistance and leave both rings in their bag slots.

The test holds the inventory monitor while a TCP mvi request for two units
enters dispatch. A direct call to the original MviPacketHandler splits one
unit before the monitor is released. The pending request must leave both
halves intact. A fresh TCP move merges them under the original ID, checked
again after logout. This exercises one session and the inventory lock.

A second material starts with 25 units. A peer cannot move the owner's
stock. Zero, oversized, same-slot, out-of-range and empty-source moves
leave it intact. TCP mvi splits two units. SQL and reconnect must retain
both IDs, slots and amounts. The probe calls Character.DeleteItem directly
on the split slot and sends another TCP move from the empty slot. After
logout SQL must retain only the original 23 units. Deletion here is a
server call, not a client deletion packet.

The lab ring, wear/remove commands and synthetic attack updates have been
retired. Only the original World probe drives equipment changes.

## Attack and SQL ownership

After PvP, the original wear and remove handlers equip and return a main
weapon. GenerateStatChar must add 11 to MinHit and 17 to MaxHit, then
restore both values. SQL must retain the same weapon in the bag. This
measures the calculated range, not randomized damage against a target.

After all restart checks, TradeSqlIntegration races two independent
TradeCommitDAO operations for the same 40-unit stack with different
recipients. Only one can acquire ownership. Both requests are replayed
and the test checks the ledger, serial, all items and wallets. The fixture
then restores the stack and ledger in one transaction and rechecks the
shared baseline before live World starts.

## Concurrent changes to persisted quantities

A second race uses distinct operations to move either 4 or 9 units from
the same 40-unit stack to the same 60-unit stack. TradeCommitDAO checks
the persisted owner and amount against BeforeItems inside the serializable
transaction, after checking for a completed operation. One request wins,
its retry is idempotent, and the stale request must return Conflict without
writing a ledger entry. The test checks both serials, quantities, wallets
and the restored baseline.

This is a snapshot comparison, not a revision counter. A stack changed in
memory since its last save may require a save and a fresh trade. Missing
rows retain the legacy path for unsaved items. A change followed by a
return to the same amount and owner cannot be detected by this comparison.
The retired lab revision counter was specific to the disposable catalog.

The SQL probe also models a newly acquired stack with an in-memory before
image and no persisted row. The first trade inserts the original identity
for the recipient. A replay must not duplicate it, and a different operation
from the previous owner must fail. This DAO test does not cover a delayed
character save or an existing stack with unsaved quantity changes.

## Mana potion

In all three runs the EF fixture gives the hero one persisted 20 MP potion.
A second session sends the same u_i command before the hero. The hero's
original item must remain. The owner then consumes it with a 15 MP deficit.
World must cap MP, leave HP unchanged and send the expected stat frame.
After the recovery delay the test introduces a fresh deficit and repeats
the request. The consumed item must stay absent after reconnect and SQL
readback. This covers normal logout, not a crash before character save.
The lab potion and its separate mana restoration path have been retired.

## Experience and loot

Both manual runs start one point below the original XpLoad threshold.
The attack must advance one level, preserve the observer's level and XP,
and retain the new level and remainder in SQL and on reconnect. The
automatic run still checks an ordinary XP gain. A second tick on the
dead monster must not repeat the kill or XP. Existing checks verify one
drop or direct delivery and the resulting inventory. This does not test
a restart between death and pickup. The private reward ledger, fixed XP
curve and pickup commands are retired.

## NPC shop

The fixture broadcasts the original MapNpc spawn and departure frames
to both clients at six cells and again at five cells. It attaches a
listing to the temporary NPC and loads the item
prices through the original SQL item DAO. All three World runs dispatch
buy and sell over TCP. Buying from six cells away must fail. At five cells
the probe rejects a missing NPC, unknown slot, zero quantity and insufficient
gold. Three units at 10 reduce 70 gold to 40. Selling four fails. Selling
two at 4 leaves one unit and 48 gold. Repeating that sale now exceeds stock.
Both successful transactions must send the gold frame. SQL and reconnect
checks cover the remaining stack ID, slot, quantity and the two wallets.

This is a stock check, not general replay protection. The original item
sale handler does not look up an NPC or validate distance. The retired lab used
receipt revisions that the original protocol does not provide. The listing
is created in memory, so this does not test production NPC loading or
crash recovery.

## Map chat

After reconnect, the original World probe sends two multi-word say packets
in opposite directions. Each peer must receive the full frame with the
other character's ID and normal chat color. The probe rejects sender
echoes before the reply and departure frames respectively. Before the exchange, the test moves the sender between the existing
map registries and checks that a message from a separate instance does
not reach the observer before the same-map reply. This tests routing,
not portal transitions. Both transports exercise independent SayRequests
counts and their timed reset without triggering a penalty. The private
map route is retired. The lab-only four-attempt budget is retired.

## Whispers

Both World listeners use the original WhisperPacketHandler and the same
Master RPC callback. A missing name must yield the sender copy and the
offline notice without delivering the copy to the other client. After
reconnect, both players exchange whispers and verify the exact spk frames
on both sockets. After logout, a whisper to the existing SQL character must
also return the offline notice. Master still uses SCS. A third TCP client joins
before reconnect. All three must receive an initial ServerManager broadcast.
The third socket must contain no spk frame before the second broadcast
after logout. Both remaining clients must receive that final notice.
This tests server announcements within one World, not a player command
for global chat. Cross-world delivery, blacklists and moderation are
outside this test.

## Player trade

The three-client World test applies the existing TradeOperation migration
to a disposable LocalDB catalog. A seller offers one item through req_exc
and exc_list. The first buyer disconnects after the seller confirms.
A late confirmation before a new offer must not complete that exchange.
A different buyer then offers 30 gold and both sides confirm. Both clients
must receive exc_close 1. A repeated confirmation after completion must
leave one operation, the original item ID with the buyer and balances of
130 and 70 before and after logout. Both listeners use the existing
TradeCommitService. The original confirmation packet carries no operation
ID, so this does not test a delayed confirmation during another open offer.

## Monster combat

Both listeners exercise the original MapMonster.TargetHit2 with a fixed
one-point hit. Both clients must see the attack and only the victim
receives its stat update before the hit frame. The TCP skill kills the
monster. A second tick must not grant XP or revive it early. The probe
ticks StartLife after the normal respawn delay and checks both spawn
frames, full HP and MP, spawn coordinates, cleared target, damage and
aggro lists, pending hits and unchanged kill count and XP. The PvP test
checks MP cost once across a rejected attack, a valid attack and a
cooldown retry. This covers damage application, not autonomous monster
target selection. The isolated runtime combat tests remain separate.
