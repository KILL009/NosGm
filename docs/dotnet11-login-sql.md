# Foundation 41.1 — SQL-backed private Login

The .NET 11 lab starts World first. World creates a disposable LocalDB catalog
and seeds three synthetic accounts. Login derives the same private instance and
catalog from the run GUID. The supervisor no longer supplies identities on stdin.
No production database, public listener or SCS configuration is changed.

After ticket validation the DAL checks the canonical name, authority, active
bans and distinct active slots in one serializable transaction. Maintenance is
an explicit reader input, disabled for the private route. Login uses the count
for the channel list. World checks ownership and eligibility again on selection.

| Account suffix | Fixture | Expected result |
| --- | --- | --- |
| 000 | Expired ban, two active characters | Move with slot 1, reconnect and verify slot 0 stayed put |
| 001 | Active slot 0, inactive slot 1 | Reject slot 1, release session and allow a fresh login on slot 0 |
| 002 | Current ban | Deny Login |

Run from the repository root on the Windows pilot runner after building the
pilot and preparing the live test authority as in scripts/verify-dotnet11-pilot.ps1.

~~~powershell
foreach ($wire in 'GRPCWEB','HTTP2') {
    ./scripts/start-local-world.ps1 -Connections 3 -Mode login -Wire $wire -InspectPackets
}
~~~

## Foundation 41.2 — Login packet compatibility

The probe shares the modern request builder with NosGM.LoadTest. It sends
NoS0577 for Spanish (5) and NoS0576 for German (1) over the same listener.
Both use the existing ticket authority, version check and SQL path. A changed
country, installation or replay under another header must not grant access.
The response checks cover region, name, active slot pairs, padding, session,
endpoint and channel list terminator.

## Foundation 41.3 — World character screen

Only the private Login route uses the NosGM.LoadTest World codec. It sends the
session handshake followed by the two numbered account and Gameforge mode
packets. The marker alone grants no access. The admission runtime consumes the
permit before the host queries active slots by the admitted account ID.

The probe decodes clist_start, ordered clist rows and clist_end before sending
select. It checks the exact fixture names, job levels, empty equipment and pet
fields. Only a listed slot can reach the runtime's SQL ownership recheck.
OK follows successful reservation. An invalid marker must close without a list
or permit consumption. Selecting an inactive slot must close without OK and
release the session.

## Foundation 41.4 — Private base map initialization

Only the Login probe opts into this gate. OK reserves a character. The next
ordered request must be 4 game_start within the configured entry timeout.
The runtime keeps the lease alive while waiting. It checks the lease, SQL
eligibility and selected identity again before publishing map presence.
The host then sends c_info, at and c_map in one ordered critical
write before the initial visibility snapshot and finit. A premature walk or a repeated
start closes the connection and releases the reservation.

The character screen reads worn items and up to 26 mates per active character
in a consistent SQL snapshot. A synthetic character has a dyed hat, weapon,
weapon skin and pet. The probe checks the preview, empty slots on other
characters, stable identity and the saved coordinate after reconnecting.
## Foundation 41.5 — Private player visibility and movement

The Login probe reads framed World packets throughout the session. Each
connection receives one in packet per visible peer before finit. Joining
players are announced to existing peers. Departure emits out. Membership
comes only from the runtime's map feed, never from the appearance cache.

The host caches public appearance fields for its fixed fixture roster for
the life of one run. The in packet shows the base weapon and skin in distinct
slots and uses the dyed hat color. Other modes keep their existing load
and recovery protocol.

The two-player test checks mv in both directions, server speed even when
the request claims 99, private cond, a private tp correction for an
out-of-bounds destination, and independent SQL positions after reconnect
and shutdown. PacketInspector expects 14 Login frames (5 replies, 9 denials)
and 126 World frames including 43 walk requests, one before game_start.

## Foundation 41.6 — Private entity movement

Only the Login route opts into the existing WorldMapEntityRuntime. The disposable
SQL catalog contains one static guide, one hostile moving monster and one
living team pet. The guide and pet share wire type 2 with separate IDs.
The entity snapshot precedes finit. A newly admitted owner's pet then arrives
as a live update. State changes without a position change need no movement frame.

The second player is the trusted test target for pursuit. The owner walks
four round trips (32 additional steps) while two TCP clients check 64 player
movement deliveries and compare the ordered monster and pet movements.
The probe checks that the pet leaves before its owner and returns at the
saved position. The run stays within PacketInspector's 256-event history.
Repeat on both transports using the commands above.

This is a two-client sustained test with synthetic definitions, fixed NPC
and pet IDs and full-health actors. The 252-client capacity suite still uses
its dedicated load protocol. Production maps, multiple simultaneous pets,
dialog and the actual game client are outside this scenario.

## Foundation 41.7 — Private cooperative PvE

The private Login host enables combat after game_start and binds each player
to the current reservation. Only the two fixture cast slots (0 basic, 1 skill)
against monster 601 are allowed. No client field determines damage, cost,
attacker identity or combat generation. Other admission policies retain their
existing behavior.

The monster pursues the second player and hits for 1 HP. Both clients see
the first player deal 10 damage and the second complete a 150 ms cast for
40 damage at a cost of 15 MP. Both receive the lethal hit, death, removal
and a new full-health spawn at (6, 0). Only the affected player receives
stat updates. The host replaces the defeated generation after a 500 ms delay.

Values, animations and skill bindings are synthetic. Health and mana remain
in memory for the encounter. This test covers two simulated TCP clients,
not live gameplay, PvP, drops, rewards or production persistence.

## Foundation 41.8 — Private final-hit rewards

In the disposable Login map the final player hit earns 125 XP against a
100 XP test threshold. The map records the monster generation and position
when the server commits lethal damage. Before respawn, the host atomically
persists the level, XP remainder and private drop. A generation can earn one
reward. Replaying the event must leave SQL unchanged.

The get request identifies a drop. The authenticated player, current map
membership, distance (at most two cells on each axis), SQL owner, available
main inventory slot and unclaimed state decide pickup. The item and claimed
flag commit together. The probe denies the other player, sends two consecutive
owner requests and verifies exactly one item, level 2 and 25 XP after shutdown
in a fresh context before LocalDB teardown.

This scenario uses a fixed item, an empty 48-slot bag and single-encounter
notifications. It does not restore pending drops after restart or implement
party sharing, production XP curves, item stacking or a production migration.

## Foundation 41.9 — Private equipment and mana

On game_start the selected character gets an ordered SQL snapshot of bag,
main and worn items. The private lab_atk packet reports fixture attack power.
The owner moves ring 704 from equipment slot 0 to worn slot 7, reconnects
with attack 15, then removes it and returns to 10. Another player consumes
potion 702 from main slot 1 at 85 MP. Its 20 MP effect caps at 100. The
reward in slot 0 stays intact. Foreign and duplicate attempts are denied.

These commands cover fixed slots and single items on the isolated SQL Login
route only. Committed item changes survive reconnect within this run. Mana
is transient. If a session ends after SQL commits but before the map applies
the potion, the consumed item stays spent. The private packet subset has
not been validated against a retail client.

## Foundation 41.10 — Private material stacks

Only the disposable SQL Login scenario gives LabSecond material 705. Main
slots 0–47 accept up to 20 units per stack. The private commands are
`lab_move revision from to amount` and `lab_delete revision from amount`.
The authenticated character supplies the owner. A conditional SQL revision
update and all slot changes commit together. Invalid requests roll back,
including the revision. A fresh snapshot includes lab_rev. This revision
covers the material commands only, not equipment or potion use.

Two independent contexts request the same merge before admission. Exactly
one must commit. The TCP probe verifies the resulting 11 and 14 units,
merges to the limit, moves and splits, deletes two units, and rejects
invalid counts, overflow, slot 48 and stale revisions across reconnect.
A fresh context checks exactly two stacks (20 and 3) with revision 6.
This is a fixture for unmodified material, not a generic item copier.

## Foundation 41.11 — Private bilateral trade

The SQL Login fixture embeds the repository TradeOperation migration and applies
it only in the disposable catalog. The seller offers one item 706 in main slot
6 at a fixed price of 30 gold. The buyer must have that slot free. Both receive
the same terms and server-generated operation ID. Only the buyer accepts.
Each live participant confirms once. Closing a session before the second
confirmation cancels the pending offer. After both confirmations, the existing
runtime trade commit decides the result even if the TCP receipt is lost.

The probe disconnects a seller after one confirmation, checks the item on
reentry, rejects the old operation ID and repeats confirmation after success.
Fresh SQL readback requires one ledger entry, one transferred item, balances
130 and 70, and the earlier rewards and material counts intact. This private
two-player route supports one pending offer, no negotiation or automatic
expiry, and uses lab_trade commands rather than a retail client protocol.

## Foundation 41.12 — Private NPC shop

The SQL Login fixture links guide 602 to one Shop and ShopItem listing
for supply 707. The server reads the current Item prices and checks live
membership within two cells on both axes. Only main slot 7 is used, with
a limit of 20 plain units. The lab_shop open response includes the latest
per-character receipt revision. A buy or sell specifies NPC, listing,
positive quantity and expected revision. The server accepts no price field.
A serializable transaction locks the receipt range, validates the balance
and stock, then commits inventory, gold and the next receipt together.

After the player trade the buyer walks to (6,2), spends 30 of 70 gold and
receives 8 back. Fresh SQL readback checks both receipts, one unit and 48
gold. The earlier trade balances are verified against TradeOperation.
This isolated catalog has unlimited vendor stock and no retail client UI.

## Foundation 41.13 — Private chat

Only the SQL Login policy opts into lab_chat after game_start. Map delivery
includes the sender and same-map peers. Channel delivery includes every
connected character in the channel hub. A pm names a character ID and sends
text to that online recipient only. The sender receives a delivery status.
The server supplies the sender ID from the current combat handle.

The private wire accepts 1–80 printable ASCII characters without surrounding
spaces. One rolling budget per character allows four attempts in ten seconds,
including malformed requests and offline whispers. Rejoining the same host
retains that budget. The fixed lab roster bounds the timestamp queues.
The router keeps no chat history. It does not provide offline delivery,
cross-process routing, moderation tools or retail client support.

A deterministic in-process check covers three recipients, two maps, an
isolated channel, stale departure, reconnect and clock expiry. The two-player
TCP probe checks sender identity, private acknowledgment, map and channel
delivery, invalid input, offline refusal and burst limiting.
