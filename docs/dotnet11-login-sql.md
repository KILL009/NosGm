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
write before the initial visibility snapshot. A premature walk or a repeated
start closes the connection and releases the reservation.

The character screen reads worn items and up to 26 mates per active character
in a consistent SQL snapshot. A synthetic character has a dyed hat, weapon,
weapon skin and pet. The probe checks the preview, empty slots on other
characters, stable identity and the saved coordinate after reconnecting.

## Foundation 41.5 — Private player visibility and movement

The Login probe uses the load test's position format for Initial, Enter, Leave,
Move and Correction events inside the existing World framing. An empty Initial confirms
the first player has no peers. Each subsequent row contains only the
character ID and coordinates from the ordered map feed. The probe checks
both departures and the new session's position after reconnect. The lab
does not cache other players' appearance or build player spawn packets.

The two-player test compares both position streams over eight steps, checks
a private correction for an out-of-bounds destination and verifies SQL
positions after reconnect and shutdown. Original World checks the server
speed. PacketInspector expects 14 Login frames (5 replies, 9 denials)
and 46 World frames including 19 walk requests, one before game_start.

## Foundation 41.6 — Companion and monster movement

The Login host no longer generates actor packets or starts a navigation
runtime. Foundation 34 tests following a moving owner. Foundation 35
compares two ordered map feeds during pursuit and pet follow, verifies
departure order, and tests monster movement over TCP separately.
[Original World](world-transport-reuse.md#companions) covers pet commands
and visibility on real sockets. These tests do not exercise autonomous
follow through the original World listener.

## Foundation 41.7 — Combat

The private attack route,
fixed damage profiles and respawn timer are retired. See the
[original World combat tests](world-transport-reuse.md#monster-combat).

## Foundation 41.8 — World rewards

The original World SQL probe owns level-up, XP persistence, loot and pickup
checks. The private reward table and fixed XP calculation were removed.

## Foundation 41.9 — Worn equipment

At game_start the lab reads only the selected character's worn slots
from SQL. The original World tests cover inventory changes and potions.

## Foundation 41.10 — Material stacks

The private stack commands, material, 20-unit cap and revision table are
retired. [World and SQL coverage](world-transport-reuse.md#equipment-identity)
uses the original inventory and independent trade transactions.

## Foundation 41.11 — Bilateral trade

[Original World exchange tests](world-transport-reuse.md#player-trade)
cover disconnect, completion and SQL conservation. The local host no
longer embeds the trade migration or negotiates private offers.

## Foundation 41.12 — NPC shop coverage

The lab guide and its hand-built spawn packet are retired. The original World
[shop tests](world-transport-reuse.md#npc-shop) cover buy and sell packets.

## Foundation 41.13 — Chat coverage

The private chat router, commands and four-attempt lab budget are retired.
The [original World tests](world-transport-reuse.md#whispers) exercise
map chat, Master whispers and server broadcasts.
