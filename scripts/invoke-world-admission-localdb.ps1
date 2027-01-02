# Windows PowerShell 5.1. Run the original EF6 assemblies with a private
# executable configuration so no developer World connection string is used.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$instance = 'WorldAdmission_' + [Guid]::NewGuid().ToString('N')
$local = Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue
if ($local) { $db = $local.Source } else {
    $db = (Get-ChildItem "$env:ProgramFiles/Microsoft SQL Server/*/Tools/Binn/SqlLocalDB.exe" |
        Sort-Object FullName -Descending | Select-Object -First 1).FullName
}
$world = (Resolve-Path 'bin/Release/World').Path
$exe = Join-Path $world "$instance.exe"
$created = $false
$child = $null
try {
    $existing = @(& $db info)
    if ($LASTEXITCODE -ne 0 -or $existing -contains $instance) { throw 'Private LocalDB name unavailable' }
    & $db create $instance
    if ($LASTEXITCODE -ne 0) { throw 'LocalDB creation failed' }
    $created = $true
    & $db start $instance
    if ($LASTEXITCODE -ne 0) { throw 'LocalDB startup failed' }

    # A new process isolates EF configuration, RPC retries and static registries.
    Add-Type -OutputAssembly $exe -OutputType ConsoleApplication -ReferencedAssemblies ([PowerShell].Assembly.Location) -TypeDefinition @'
using System;
using System.Management.Automation;
public class WorldAdmissionHost {
    public static int Main(string[] args) {
        using (PowerShell ps = PowerShell.Create()) {
            ps.AddScript("Set-Location -LiteralPath $args[0]; & ./scripts/verify-world-master-admission.ps1 -Instance $args[1]")
              .AddArgument(Environment.CurrentDirectory).AddArgument(args[0]);
            bool passed = false;
            foreach (var item in ps.Invoke())
                if (item != null && item.ToString() == "WORLD_MASTER_ADMISSION_OK") passed = true;
            foreach (var error in ps.Streams.Error) {
                Console.Error.WriteLine(error.ScriptStackTrace);
                Console.Error.WriteLine(error.Exception);
            }
            return passed && !ps.HadErrors ? 0 : 1;
        }
    }
}
'@
    # WorldPolicyConfiguration reads the environment once per process.
    foreach ($scenario in 'manual','automatic','legacy') {
        $legacy = $scenario -eq 'legacy'
        $mode = if ($scenario -eq 'automatic') { 'true' } else { 'false' }
        $catalog = if ($legacy) { 'WorldAdmissionLegacy' } elseif ($mode -eq 'true') { 'WorldAdmissionAuto' } else { 'WorldAdmission' }
    @"
<configuration>
  <configSections>
    <section name="entityFramework" type="System.Data.Entity.Internal.ConfigFile.EntityFrameworkSection, EntityFramework" />
  </configSections>
  <connectionStrings>
    <clear />
    <add name="NosGmContext" providerName="System.Data.SqlClient" connectionString="Data Source=(localdb)\$instance;Initial Catalog=$catalog;Integrated Security=True;MultipleActiveResultSets=True;Connect Timeout=30" />
  </connectionStrings>
  <entityFramework>
    <providers>
      <provider invariantName="System.Data.SqlClient" type="System.Data.Entity.SqlServer.SqlProviderServices, EntityFramework.SqlServer" />
    </providers>
  </entityFramework>
</configuration>
"@ | Set-Content -LiteralPath "$exe.config" -Encoding UTF8
        $start = [Diagnostics.ProcessStartInfo]::new($exe,$instance)
        $start.WorkingDirectory = (Get-Location).Path
        $start.UseShellExecute = $false
        $start.EnvironmentVariables['NOSGM_AUTO_LOOT_ENABLED'] = $mode
        $start.EnvironmentVariables['NOSGM_TEST_WORLD_LISTENER'] = $scenario
        $child = [Diagnostics.Process]::Start($start)
        if (!$child.WaitForExit(180000)) { throw 'World SQL admission timed out' }
        if ($child.ExitCode -ne 0) { throw "World SQL admission failed ($($child.ExitCode))" }
        Write-Host "[PASS] World admission $scenario NOSGM_AUTO_LOOT_ENABLED=$mode"
    }
    Write-Host '[PASS] Original SQL account, character list, inactive selection, teardown, active Master registration, TCP game_start, map reply, blocked and valid walk, equipped peer appearance on entry and reconnect, SQL worn identity, pet ownership, blocked move, shared movement and ordered pet departure, NPC visibility and relocation, 32 steps across three clients after reconnect, three saved positions, shared monster strike, private HP, monster kill and respawn, single skill MP cost, level-up, second tick and saved XP, reserved pickup, replay rejection, ByOrder and Everyone, concurrent TCP pickup and party SQL totals, automatic rotation, quest ownership, SQL inventory and XP reconnect, mana cap, potion isolation and retry after cooldown, NPC buy range, sale, inventory and wallet reconnect, main-hand attack range, ring swaps and fire resistance, overlapping mvi split and merge, invalid moves, SQL split reconnect and deletion 25-2=23, worn reconnect, repeated removal and saved bag slot, PvP damage, cooldown, both skill replies, instance isolation, say counter reset, two-way map chat after reconnect without sender echo, three-client World broadcast, whisper isolation and Master round trip, missing and offline recipients, exchange disconnect, bilateral commit, replay, SQL conservation and teardown.'
} finally {
    if ($child -and !$child.HasExited) { $child.Kill(); $child.WaitForExit() }
    Remove-Item -LiteralPath $exe,"$exe.config" -Force -ErrorAction SilentlyContinue
    if ($created) {
        & $db stop $instance -k
        & $db delete $instance
        if ($LASTEXITCODE -ne 0) { throw 'Private LocalDB cleanup failed' }
    }
}
