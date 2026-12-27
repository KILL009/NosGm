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
9 denials and 13 World frames including the rejected selection and one walk.
The SQL identity suite also covers duplicate slots, maintenance, case mismatch
and accounts with banned, unconfirmed or closed authority.

These tests use synthetic accounts and a simulated client. World still uses
private lab commands for entry, character selection and map messages.
Compatibility with the game executable remains unverified.
