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

PacketInspector expects 13 Login frames (3 NoS0576 and 10 NoS0577), 4 responses,
9 denials and 20 World frames including the invalid marker, rejected selection and one walk.
The SQL identity suite also covers duplicate slots, maintenance, case mismatch
and accounts with banned, unconfirmed or closed authority.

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

Coverage ends at OK for the client protocol. The probe then uses the existing
lab movement and map messages. These synthetic ASCII characters have no gear
or pets. Real equipment, mates, game_start and the game executable are untested.
