#!/usr/bin/env bash
# Independent infrastructure feasibility test, NOT the EF6/Antidupe suite.
set -Eeuo pipefail
[[ "$GITHUB_ACTIONS" == true && "$RUNNER_ENVIRONMENT" == github-hosted && "$(uname -m)" == x86_64 && "$(uname -s)" == Linux ]] || { echo "Requires ephemeral x64 Linux GitHub runner"; exit 1; }
token=$(tr -d '-' </proc/sys/kernel/random/uuid)
[[ "$token" =~ ^[0-9a-f]{32}$ ]] || exit 1
name="nosgm-sql-$token"
volume="nosgm-sql-data-$token"
db="NosGMInfra_$token"
logname="$db"_log
label="org.nosgm.testkit.token"
out="artifacts/sql-developer"
mkdir -p "$out"
cid=""
worker=""
export MSSQL_SA_PASSWORD="N9!a$(openssl rand -hex 24)"
echo "::add-mask::$MSSQL_SA_PASSWORD"
assert_owned() {
    [[ "$cid" =~ ^[0-9a-f]{64}$ ]] &&
    [[ "$(docker inspect -f '{{.Image}}' "$cid")" == "$image_id" ]] &&
    [[ "$(docker inspect -f '{{index .Config.Labels "org.nosgm.testkit.token"}}' "$cid")" == "$token" ]] &&
    [[ "$(docker inspect -f '{{.Name}}' "$cid")" == "/$name" ]] &&
    [[ "$(docker inspect -f '{{.HostConfig.NetworkMode}}' "$cid")" == none ]] &&
    [[ "$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/opt/mssql"}}{{.Name}}{{end}}{{end}}' "$cid")" == "$volume" ]] &&
    [[ "$(docker volume inspect -f '{{index .Labels "org.nosgm.testkit.token"}}' "$volume")" == "$token" ]]
}
cleanup() {
    local rc=$?
    trap - EXIT
    set +e
    if [[ -n "$cid" ]]; then
        if assert_owned; then
            docker logs "$cid" >"$out/engine-final.log" 2>&1
            docker rm -f "$cid" >/dev/null || rc=1
            if docker inspect "$cid" >/dev/null 2>&1; then rc=1; fi
        else
            echo "Refusing cleanup: container ownership unverified"; rc=1
        fi
    fi
    if [[ -n "$worker" ]]; then wait "$worker" 2>/dev/null || true; fi
    if docker volume inspect "$volume" >/dev/null 2>&1; then
        if [[ "$(docker volume inspect -f '{{index .Labels "org.nosgm.testkit.token"}}' "$volume")" == "$token" ]]; then
            docker volume rm "$volume" >/dev/null || rc=1
            if docker volume inspect "$volume" >/dev/null 2>&1; then rc=1; fi
        else
            echo "Refusing cleanup: volume ownership unverified"; rc=1
        fi
    fi
    unset MSSQL_SA_PASSWORD
    if [[ "$rc" == 0 ]]; then echo "[PASS] SQL Developer isolated infrastructure and cleanup"; fi
    exit "$rc"
}
trap cleanup EXIT
# Resolve the official release tag to an immutable image ID for this run.
# Record the digest for reproducing results across runs.
image=mcr.microsoft.com/mssql/server:2022-latest
docker pull "$image"
image_id=$(docker image inspect -f '{{.Id}}' "$image")
[[ "$image_id" =~ ^sha256:[0-9a-f]{64}$ ]] || exit 1
docker image inspect -f '{{.Id}} {{json .RepoDigests}}' "$image" | tee "$out/image.txt"
uname -srmo | tee "$out/host.txt"
docker version --format '{{.Server.Version}}' | tee -a "$out/host.txt"
# No host port, no network access, no privileged mode, no host filesystem bind.
if docker volume inspect "$volume" >/dev/null 2>&1 || docker container inspect "$name" >/dev/null 2>&1; then
    echo "Unexpected existing private resource"; exit 1
fi
docker volume create --label "$label=$token" "$volume" >/dev/null
start_container() {
    cid=$(docker run -d --name "$name" --hostname "$name" \
        --label "$label=$token" --network none \
        --mount "type=volume,source=$volume,target=/var/opt/mssql" \
        -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_SA_PASSWORD \
        "$image_id")
    assert_owned
}
sql() {
    # Explicit return is required even when the caller uses an if/pipeline:
    # Bash may suppress errexit inside conditional functions.
    assert_owned || return 1
    # Password is inherited only within the owned container, not passed
    # as a sqlcmd argument or printed in the logs.
    docker exec -i "$cid" /bin/bash -c '
        set -e
        export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"
        tool=/opt/mssql-tools18/bin/sqlcmd
        if [[ ! -x "$tool" ]]; then tool=/opt/mssql-tools/bin/sqlcmd; fi
        exec "$tool" -S tcp:127.0.0.1,1433 -U sa -C -b -r1 -l 5 -t "$2" -d "$1" -i /dev/stdin
    ' bash "$1" "$2"
}
ready() {
    for attempt in $(seq 1 36); do
        if printf 'SET NOCOUNT ON; SELECT 1;\nGO\n' | sql master 10 >"$out/readiness.log" 2>&1; then
            echo "[PASS] Developer SQL readiness attempt=$attempt"; return
        fi
        sleep 5
    done
    cat "$out/readiness.log"
    return 1
}
start_container
ready
sql master 60 <<SQL | tee "$out/engine-identity.log"
SET NOCOUNT ON;
IF CONVERT(int,SERVERPROPERTY('ProductMajorVersion')) <> 16
 OR CONVERT(nvarchar(128),SERVERPROPERTY('Edition')) NOT LIKE N'%Developer%'
 OR COALESCE(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0) <> 0
 THROW 51000, 'Unexpected SQL engine', 1;
IF EXISTS (SELECT 1 FROM sys.master_files WHERE physical_name NOT LIKE N'/var/opt/mssql/%')
 THROW 51001, 'System files outside container volume', 1;
SELECT SERVERPROPERTY('ProductVersion') AS version, SERVERPROPERTY('Edition') AS edition;
SELECT name,physical_name FROM sys.master_files;
IF DB_ID(N'$db') IS NOT NULL THROW 51002, 'Unexpected existing fixture', 1;
GO
CREATE DATABASE [$db] ON PRIMARY (NAME=N'$db',FILENAME=N'/var/opt/mssql/data/$db.mdf')
 LOG ON (NAME=N'$logname',FILENAME=N'/var/opt/mssql/data/$logname.ldf');
GO
SQL
sql "$db" 60 <<'SQL' | tee "$out/transaction-check.log"
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF (SELECT delayed_durability FROM sys.databases WHERE database_id=DB_ID()) <> 0
 THROW 51003,'Delayed durability is not disabled',1;
CREATE TABLE dbo.Wallet(Id int PRIMARY KEY, Gold bigint NOT NULL CHECK(Gold>=0));
CREATE TABLE dbo.Ledger(OperationId int PRIMARY KEY, Amount bigint NOT NULL);
INSERT dbo.Wallet VALUES(1,1000),(2,1000);
BEGIN TRAN;
INSERT dbo.Ledger VALUES(1,100);
UPDATE dbo.Wallet SET Gold=Gold-100 WHERE Id=1;
UPDATE dbo.Wallet SET Gold=Gold+100 WHERE Id=2;
COMMIT;
BEGIN TRAN;
INSERT dbo.Ledger VALUES(2,50);
UPDATE dbo.Wallet SET Gold=Gold-50 WHERE Id=1;
ROLLBACK;
BEGIN TRY
 BEGIN TRAN;
 INSERT dbo.Ledger VALUES(1,100);
 UPDATE dbo.Wallet SET Gold=Gold-100 WHERE Id=1;
 COMMIT;
 THROW 51004,'Duplicate accepted',1;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 IF ERROR_NUMBER() NOT IN (2601,2627) THROW;
END CATCH;
IF (SELECT SUM(Gold) FROM dbo.Wallet)<>2000 OR (SELECT COUNT(*) FROM dbo.Ledger)<>1
 THROW 51005,'Transaction/uniqueness check failed',1;
PRINT '[PASS] Infrastructure commit, rollback and unique-key check';
GO
SQL
# Open a real uncommitted transaction. Wait for its explicit marker
# before forcibly stopping only our own container.
sql "$db" 150 >"$out/uncommitted.log" 2>&1 <<'SQL' &
SET NOCOUNT ON;
BEGIN TRAN;
INSERT dbo.Ledger VALUES(3,25);
UPDATE dbo.Wallet SET Gold=Gold-25 WHERE Id=1;
RAISERROR('NOSGM_UNCOMMITTED_READY',10,1) WITH NOWAIT;
WAITFOR DELAY '00:02:00';
ROLLBACK;
GO
SQL
worker=$!
for attempt in $(seq 1 30); do
    if grep -q NOSGM_UNCOMMITTED_READY "$out/uncommitted.log"; then break; fi
    kill -0 "$worker" 2>/dev/null || { cat "$out/uncommitted.log"; exit 1; }
    sleep 1
done
grep -q NOSGM_UNCOMMITTED_READY "$out/uncommitted.log"
assert_owned
docker kill --signal KILL "$cid" >/dev/null
[[ "$(docker inspect -f '{{.State.ExitCode}}' "$cid")" == 137 ]]
if wait "$worker"; then echo "Uncommitted client unexpectedly exited successfully"; exit 1; fi
worker=""
docker logs "$cid" >"$out/engine-before-recreate.log" 2>&1
docker rm "$cid" >/dev/null
cid=""
# Recreate the process/container, reusing only the verified named volume.
start_container
ready
sql "$db" 60 <<SQL | tee "$out/recovery-check.log"
SET NOCOUNT ON;
IF CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))<>16
 OR CONVERT(nvarchar(128),SERVERPROPERTY('Edition')) NOT LIKE N'%Developer%'
 OR COALESCE(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0)<>0
 THROW 51006,'Unexpected recovered engine',1;
IF (SELECT delayed_durability FROM sys.databases WHERE database_id=DB_ID())<>0
 THROW 51007,'Durability changed',1;
IF (SELECT COUNT(*) FROM sys.database_files)<>2 OR EXISTS
 (SELECT 1 FROM sys.database_files WHERE physical_name NOT IN
 (N'/var/opt/mssql/data/$db.mdf',N'/var/opt/mssql/data/$logname.ldf'))
 THROW 51008,'Unexpected fixture paths',1;
IF (SELECT COUNT(*) FROM dbo.Wallet)<>2
 OR (SELECT Gold FROM dbo.Wallet WHERE Id=1)<>900
 OR (SELECT Gold FROM dbo.Wallet WHERE Id=2)<>1100
 OR (SELECT COUNT(*) FROM dbo.Ledger)<>1
 OR NOT EXISTS(SELECT 1 FROM dbo.Ledger WHERE OperationId=1 AND Amount=100)
 THROW 51009,'Crash recovery/conservation failed',1;
PRINT '[PASS] Infrastructure committed data survived container recreation; uncommitted data rolled back';
GO
SQL
echo "Infrastructure-only smoke test: no NosGM EF6 scenarios or economic soak credited."
