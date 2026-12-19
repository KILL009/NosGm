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
barrier=""
stage="initialize"
trap 'echo "[FAIL] SQL Developer stage=$stage line=$LINENO status=$?" >&2' ERR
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
    for child in "$worker" "$barrier"; do
        if [[ -n "$child" ]]; then
            if kill -0 "$child" 2>/dev/null; then kill "$child" 2>/dev/null || true; fi
            wait "$child" 2>/dev/null || true
        fi
    done
    if docker volume inspect "$volume" >/dev/null 2>&1; then
        if [[ "$(docker volume inspect -f '{{index .Labels "org.nosgm.testkit.token"}}' "$volume")" == "$token" ]]; then
            docker volume rm "$volume" >/dev/null || rc=1
            if docker volume inspect "$volume" >/dev/null 2>&1; then rc=1; fi
        else
            echo "Refusing cleanup: volume ownership unverified"; rc=1
        fi
    fi
    unset MSSQL_SA_PASSWORD
    if [[ "$rc" == 0 ]]; then echo "[PASS] SQL Developer isolated infrastructure and cleanup"; else echo "[FAIL] SQL Developer stage=$stage exit=$rc" >&2; fi
    exit "$rc"
}
trap cleanup EXIT
# Pin the exact official digest observed in the previous Developer run.
# Use the same image for both container generations.
stage="pull-pinned-image"
image=mcr.microsoft.com/mssql/server@sha256:aa8b3d8c1fcfbc2613c30c9f47df4cdb83cca7d1af3793809be23d9268dc8aff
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
        exec "$tool" -S tcp:127.0.0.1,1433 -U sa -C -b -r1 -W -w 512 -l 5 -t "$2" -d "$1" -i /dev/stdin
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
stage="initial-start"
start_container
ready
stage="engine-identity"
sql master 60 <<SQL | tee "$out/engine-identity.log"
SET NOCOUNT ON;
IF CONVERT(int,SERVERPROPERTY('ProductMajorVersion')) <> 16
 OR CONVERT(nvarchar(128),SERVERPROPERTY('Edition')) NOT LIKE N'%Developer%'
 OR COALESCE(CONVERT(int,SERVERPROPERTY('IsLocalDB')),0) <> 0
 THROW 51000, 'Unexpected SQL engine', 1;
IF EXISTS (SELECT 1 FROM sys.master_files WHERE physical_name NOT LIKE N'/var/opt/mssql/%')
 THROW 51001, 'System files outside container volume', 1;
SELECT CONVERT(nvarchar(32),SERVERPROPERTY('ProductVersion')) AS version, CONVERT(nvarchar(128),SERVERPROPERTY('Edition')) AS edition;
SELECT name,CONVERT(nvarchar(512),physical_name) AS physical_name FROM sys.master_files;
IF DB_ID(N'$db') IS NOT NULL THROW 51002, 'Unexpected existing fixture', 1;
GO
CREATE DATABASE [$db] ON PRIMARY (NAME=N'$db',FILENAME=N'/var/opt/mssql/data/$db.mdf')
 LOG ON (NAME=N'$logname',FILENAME=N'/var/opt/mssql/data/$logname.ldf');
GO
SQL
stage="transaction-check"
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
# Use an explicit database-scoped application lock as a barrier.
# Separate session tags distinguish the blocker and the writer. The
# private lock is held until the engine is killed, never released to
# allow an accidental commit. Timeouts deliberately fail the test.
stage="acquire-private-barrier"
resource="NosGMCrashBarrier_$token"
# Normalize CONTEXT_INFO to binary(128) on both sides of the comparison.
# DMV exposes varbinary(128); use explicit padding to avoid length ambiguity.
# Explicit input files avoid background stdin surprises.
cat >"$out/barrier.sql" <<SQL
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @tag binary(128)=CONVERT(binary(128),0x01$token);
SET CONTEXT_INFO @tag;
DECLARE @rc int;
EXEC @rc=sys.sp_getapplock @Resource=N'$resource', @LockMode='Exclusive',
 @LockOwner='Session', @LockTimeout=0, @DbPrincipal='public';
IF @rc<0 THROW 51014,'Barrier lock acquisition failed',1;
WAITFOR DELAY '00:07:00';
THROW 51015,'Barrier timed out before engine termination',1;
GO
SQL
sql "$db" 450 <"$out/barrier.sql" >"$out/barrier.log" 2>&1 &
barrier=$!
observe_barrier() {
    sql "$db" 10 <<SQL
SET NOCOUNT ON;
SELECT CONVERT(varchar(160),CONCAT('NOSGM_BARRIER_GRANTED session=',s.session_id))
FROM sys.dm_exec_sessions s
JOIN sys.dm_tran_locks l ON l.request_session_id=s.session_id
WHERE s.is_user_process=1 AND s.session_id<>@@SPID
 AND CONVERT(binary(128),s.context_info)=CONVERT(binary(128),0x01$token)
 AND l.resource_type='APPLICATION' AND l.resource_database_id=DB_ID()
 AND l.request_mode='X' AND l.request_status='GRANT' AND l.request_owner_type='SESSION'
 AND APPLOCK_TEST('public',N'$resource','Exclusive','Session')=0;
GO
SQL
}
barrier_id=""
deadline=$((SECONDS+45))
while (( SECONDS < deadline )); do
    kill -0 "$barrier" || { cat "$out/barrier.log" >&2; exit 1; }
    if ! observe_barrier >"$out/barrier-observer.log" 2>&1; then
        cat "$out/barrier-observer.log" >&2; exit 1
    fi
    barrier_id=$(sed -nE 's/^[[:space:]]*NOSGM_BARRIER_GRANTED session=([0-9]+)[[:space:]]*$/\1/p' "$out/barrier-observer.log")
    if [[ "$barrier_id" =~ ^[0-9]+$ ]]; then break; fi
    sleep 1
done
if [[ ! "$barrier_id" =~ ^[0-9]+$ ]]; then
    echo "Could not verify private barrier owner" >&2
    cat "$out/barrier-observer.log" "$out/barrier.log" >&2
    exit 1
fi
echo "[PASS] Private application lock granted to session=$barrier_id"

stage="launch-uncommitted-worker"
cat >"$out/worker.sql" <<SQL
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @tag binary(128)=CONVERT(binary(128),0x02$token);
SET CONTEXT_INFO @tag;
BEGIN TRAN;
INSERT dbo.Ledger VALUES(3,25);
UPDATE dbo.Wallet SET Gold=Gold-25 WHERE Id=1;
IF @@TRANCOUNT<>1 OR XACT_STATE()<>1 THROW 51010,'Worker transaction not active',1;
DECLARE @rc int;
EXEC @rc=sys.sp_getapplock @Resource=N'$resource', @LockMode='Exclusive',
 @LockOwner='Transaction', @LockTimeout=300000, @DbPrincipal='public';
ROLLBACK;
THROW 51011,'Worker escaped private barrier without engine termination',1;
GO
SQL
sql "$db" 330 <"$out/worker.sql" >"$out/uncommitted.log" 2>&1 &
worker=$!
stage="observe-uncommitted-transaction"
# Capture all individual predicates using LEFT JOINs before filtering.
# Match the exact pending application lock against the holder's granted
# lock using the resource identity, and require the same blocking SPID.
observe_transaction() {
    sql "$db" 10 <<SQL
SET NOCOUNT ON;
SELECT CONVERT(varchar(500),CONCAT('SESSION session=',s.session_id,
 ' context=',COALESCE(CONVERT(varchar(256),s.context_info,2),'NULL'),
 ' context_length=',COALESCE(CONVERT(varchar(12),DATALENGTH(s.context_info)),'NULL'),
 ' status=',s.status,' open=',s.open_transaction_count,
 ' command=',COALESCE(r.command,'NULL'),
 ' request_status=',COALESCE(r.status,'NULL'),
 ' wait=',COALESCE(r.wait_type,'NULL'),
 ' blocking=',COALESCE(CONVERT(varchar(12),r.blocking_session_id),'NULL'),
 ' request_open=',COALESCE(CONVERT(varchar(12),r.open_transaction_count),'NULL')))
FROM sys.dm_exec_sessions s
LEFT JOIN sys.dm_exec_requests r ON r.session_id=s.session_id
WHERE s.is_user_process=1 AND s.session_id<>@@SPID;
SELECT CONVERT(varchar(400),CONCAT('TRANSACTION session=',s.session_id,
 ' transaction=',COALESCE(CONVERT(varchar(30),st.transaction_id),'NULL'),
 ' user=',COALESCE(CONVERT(varchar(12),st.is_user_transaction),'NULL'),
 ' type=',COALESCE(CONVERT(varchar(12),a.transaction_type),'NULL'),
 ' state=',COALESCE(CONVERT(varchar(12),a.transaction_state),'NULL'),
 ' db=',COALESCE(CONVERT(varchar(12),d.database_id),'NULL'),
 ' db_state=',COALESCE(CONVERT(varchar(12),d.database_transaction_state),'NULL'),
 ' log_records=',COALESCE(CONVERT(varchar(30),d.database_transaction_log_record_count),'NULL')))
FROM sys.dm_exec_sessions s
LEFT JOIN sys.dm_tran_session_transactions st ON st.session_id=s.session_id
LEFT JOIN sys.dm_tran_active_transactions a ON a.transaction_id=st.transaction_id
LEFT JOIN sys.dm_tran_database_transactions d ON d.transaction_id=st.transaction_id
WHERE s.is_user_process=1 AND s.session_id<>@@SPID;
SELECT CONVERT(varchar(400),CONCAT('LOCK session=',request_session_id,
 ' resource=',resource_description,' mode=',request_mode,
 ' status=',request_status,' owner=',request_owner_type))
FROM sys.dm_tran_locks WHERE resource_type='APPLICATION' AND resource_database_id=DB_ID();
DECLARE @observed TABLE(session_id int, transaction_id bigint, log_records bigint);
INSERT @observed
SELECT DISTINCT s.session_id,st.transaction_id,d.database_transaction_log_record_count
FROM sys.dm_exec_sessions s
JOIN sys.dm_exec_requests r ON r.session_id=s.session_id
JOIN sys.dm_tran_session_transactions st ON st.session_id=s.session_id
JOIN sys.dm_tran_active_transactions a ON a.transaction_id=st.transaction_id
JOIN sys.dm_tran_database_transactions d ON d.transaction_id=st.transaction_id
JOIN sys.dm_tran_locks w ON w.request_session_id=s.session_id
JOIN sys.dm_tran_locks h ON h.request_session_id=$barrier_id
 AND h.resource_type=w.resource_type AND h.resource_database_id=w.resource_database_id
 AND h.resource_description=w.resource_description
 AND h.resource_associated_entity_id=w.resource_associated_entity_id
JOIN sys.dm_exec_sessions b ON b.session_id=h.request_session_id
WHERE s.is_user_process=1 AND s.session_id<>@@SPID
 AND CONVERT(binary(128),s.context_info)=CONVERT(binary(128),0x02$token)
 AND CONVERT(binary(128),b.context_info)=CONVERT(binary(128),0x01$token)
 AND s.open_transaction_count=1 AND r.open_transaction_count=1
 AND r.database_id=DB_ID() AND r.status=N'suspended'
 AND r.blocking_session_id=$barrier_id AND r.wait_type LIKE N'LCK[_]M[_]%'
 AND st.is_user_transaction=1 AND a.transaction_type=1 AND a.transaction_state=2
 AND d.database_id=DB_ID() AND d.database_transaction_state=4
 AND d.database_transaction_log_record_count>0
 AND w.resource_type='APPLICATION' AND w.resource_database_id=DB_ID()
 AND w.request_mode='X' AND w.request_status='WAIT'
 AND w.request_owner_type='TRANSACTION' AND w.request_owner_id=st.transaction_id
 AND h.request_mode='X' AND h.request_status='GRANT' AND h.request_owner_type='SESSION'
 AND APPLOCK_TEST('public',N'$resource','Exclusive','Session')=0;
IF (SELECT COUNT(*) FROM @observed)>1 THROW 51012,'Ambiguous tagged transaction',1;
SELECT CONVERT(varchar(160),CONCAT('NOSGM_ACTIVE_TRANSACTION_CONFIRMED session=',session_id,
 ' transaction=',transaction_id,' log_records=',log_records))
FROM @observed;
GO
SQL
}
confirmed=false
observer_deadline=$((SECONDS+60))
for attempt in $(seq 1 45); do
    if (( SECONDS >= observer_deadline )); then break; fi
    if ! kill -0 "$worker" 2>/dev/null || ! kill -0 "$barrier" 2>/dev/null; then
        echo "Private SQL participant exited before transaction confirmation" >&2
        cat "$out/uncommitted.log" "$out/barrier.log" >&2
        exit 1
    fi
    if observe_transaction >"$out/observer-last.log" 2>&1; then
        if grep -Eq '^[[:space:]]*NOSGM_ACTIVE_TRANSACTION_CONFIRMED session=[0-9]+ transaction=[0-9]+ log_records=[1-9][0-9]*[[:space:]]*$' "$out/observer-last.log"; then
            confirmed=true
            cp "$out/observer-last.log" "$out/observer-confirmed.log"
            grep -E 'NOSGM_ACTIVE_TRANSACTION_CONFIRMED session=[0-9]+' "$out/observer-confirmed.log"
            break
        fi
    else
        echo "Independent observer failed (attempt $attempt)" >&2
        cat "$out/observer-last.log" >&2
        exit 1
    fi
    cp "$out/observer-last.log" "$out/observer-attempt-$attempt.log"
    sleep 1
done
if [[ "$confirmed" != true ]]; then
    echo "Timed out waiting for tagged active transaction blocked on private lock" >&2
    cat "$out/observer-last.log" "$out/uncommitted.log" "$out/barrier.log" >&2
    exit 1
fi
stage="abrupt-termination"
assert_owned
kill -0 "$worker"
kill -0 "$barrier"
# Reconfirm directly before killing the owned container.
observe_transaction >"$out/observer-before-kill.log" 2>&1
grep -Eq '^[[:space:]]*NOSGM_ACTIVE_TRANSACTION_CONFIRMED session=[0-9]+ transaction=[0-9]+ log_records=[1-9][0-9]*[[:space:]]*$' "$out/observer-before-kill.log"
# Same session/transaction, not merely a second matching observation.
first_identity=$(grep -Eo 'session=[0-9]+ transaction=[0-9]+' "$out/observer-confirmed.log")
last_identity=$(grep -Eo 'session=[0-9]+ transaction=[0-9]+' "$out/observer-before-kill.log")
[[ "$first_identity" == "$last_identity" ]]
echo "[PASS] Independently verified active write transaction: $last_identity"
old_cid="$cid"
docker kill --signal KILL "$cid" >/dev/null
[[ "$(docker inspect -f '{{.State.ExitCode}}' "$cid")" == 137 ]]
[[ "$(docker inspect -f '{{.State.Running}}' "$cid")" == false ]]
echo "[PASS] Owned SQL container abruptly terminated (exit 137)"
if wait "$worker"; then echo "Uncommitted client unexpectedly exited successfully"; exit 1; else worker_exit=$?; fi
worker=""
echo "Interrupted SQL worker exit=$worker_exit"
if wait "$barrier"; then echo "Barrier client unexpectedly exited successfully"; exit 1; else barrier_exit=$?; fi
barrier=""
echo "Interrupted SQL barrier exit=$barrier_exit"
docker logs "$cid" >"$out/engine-before-recreate.log" 2>&1
docker rm "$cid" >/dev/null
cid=""
# Recreate the process/container, reusing only the verified named volume.
stage="recreate-and-recover"
start_container
[[ "$cid" != "$old_cid" ]]
ready
stage="verify-recovered-data"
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
IF EXISTS(SELECT 1 FROM dbo.Ledger WHERE OperationId IN (2,3))
 THROW 51013,'Rolled-back operation persisted',1;
SELECT Id,Gold FROM dbo.Wallet ORDER BY Id;
SELECT OperationId,Amount FROM dbo.Ledger ORDER BY OperationId;
PRINT '[PASS] Infrastructure committed data survived container recreation; uncommitted data rolled back';
GO
SQL
stage="completed"
echo "Infrastructure-only smoke test: no NosGM EF6 scenarios or economic soak credited."
