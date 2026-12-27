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

PacketInspector expects 10 Login frames with 4 responses and 6 denials,
and 13 World frames including the rejected selection and one walk.
The SQL identity suite also covers duplicate slots, maintenance, case mismatch
and accounts with banned, unconfirmed or closed authority.
