param(
    [ValidateSet(0,5,15,30)][int]$SoakMinutes = 0,
    [switch]$Pooled,
    [switch]$ForcePrivateVhdx,
    [switch]$RequireNativeStorage,
    [ValidateSet("baseline","APPDATA","TEMP","TMP","HOME","HOMEDRIVE","HOMEPATH","working-directory")][string]$ProfileExperiment = "baseline",
    [switch]$StartupOnly
)
$ErrorActionPreference = "Stop"
if ($ForcePrivateVhdx -and $RequireNativeStorage) { throw "Storage comparison modes are mutually exclusive." }
if ($Pooled -and $SoakMinutes -eq 0) { throw "Pooling is limited to isolated soak mode." }
if ($ProfileExperiment -ne "baseline" -and (-not $ForcePrivateVhdx -or -not $StartupOnly)) { throw "Additional profile paths are restricted to isolated forced VHDX startup experiments." }
if ($StartupOnly -and (-not $ForcePrivateVhdx -or $SoakMinutes -ne 0 -or $Pooled)) { throw "Startup-only diagnostics require a forced private VHDX and no workload." }
Set-StrictMode -Version Latest

# No database parameters or production connection strings are accepted.
# Run only on an ephemeral GitHub-hosted Windows runner.
if ($env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
    throw "SQL integration requires an ephemeral GitHub-hosted runner."
}
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$world = (Resolve-Path (Join-Path $root "bin/Release/World")).Path
$token = [guid]::NewGuid().ToString("N")
$instance = "NosGMTestKit_$token"
$db = "NosGMTrade_$token"
$work = Join-Path $env:RUNNER_TEMP "NosGMTrade-$token"
$exe = Join-Path $work "TradeSqlIntegration.exe"
$instanceAttempted = $false
$databaseMayExist = $false
$primaryFailure = $null
$diagnostics = Join-Path $root "artifacts/localdb-startup.log"
$instanceParent = Join-Path $env:LOCALAPPDATA "Microsoft\Microsoft SQL Server Local DB\Instances"
$instancePath = Join-Path $instanceParent $instance
$nativeInstancePath = $instancePath
$profileEnvironmentNames = @("USERPROFILE","LOCALAPPDATA","APPDATA","TEMP","TMP","HOME","HOMEDRIVE","HOMEPATH")
$overriddenProfileNames = @("USERPROFILE","LOCALAPPDATA")
if ($ProfileExperiment -cin @("APPDATA","TEMP","TMP","HOME","HOMEDRIVE","HOMEPATH")) { $overriddenProfileNames += $ProfileExperiment }
$privateStartupValidated = $false
$originalProfileEnvironment = @{}
foreach ($name in $profileEnvironmentNames) {
    $originalProfileEnvironment[$name] = [Environment]::GetEnvironmentVariable($name,"Process")
}
$privateProfileEnvironment = @{}
$privateTemp = $null
$privateProfile = $null
$privateLocalAppData = $null
$identityMismatch = $false
$privateStorageRoot = Join-Path $env:RUNNER_TEMP "NosGMStorage-$token"
$privateDiskPath = Join-Path $privateStorageRoot "LocalDB.vhdx"
$privateStorageTarget = $null
$privateStorageCreated = $false
$privateDiskCreated = $false
$privateProfileActive = $false
$privateVolumeGuid = $null
$privatePartitionNumber = $null
$privateVolumeRoot = $null
$privateStartupStarted = [DateTime]::UtcNow
$privateSqlDirectory = $null
$privatePipe = $null
$privateEnginePid = 0
$privateEndpointValidated = $false
$privateReadinessStage = "not-started"
$local = Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue
if ($null -ne $local) {
    $localdb = $local.Source
} else {
    $candidates = @(Get-ChildItem -Path (Join-Path $env:ProgramFiles "Microsoft SQL Server\*\Tools\Binn\SqlLocalDB.exe") -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending)
    if ($candidates.Count -eq 0) { throw "SQL Server LocalDB is required on the hosted runner." }
    $localdb = $candidates[0].FullName
}
# Query the actual directory handle, including junction targets, instead of
# inferring SQL compatibility from NTFS cluster size or the drive letter.
# FileStorageInfo is supported on Windows Server 2022 and Windows PS 5.1.
function Initialize-StorageProbe {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class NosGMPrivateStorageProbe {
    [StructLayout(LayoutKind.Sequential)]
    public struct StorageInfo {
        public uint LogicalBytesPerSector;
        public uint PhysicalBytesPerSectorForAtomicity;
        public uint PhysicalBytesPerSectorForPerformance;
        public uint FileSystemEffectivePhysicalBytesPerSectorForAtomicity;
        public uint Flags;
        public uint ByteOffsetForSectorAlignment;
        public uint ByteOffsetForPartitionAlignment;
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access,
        uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,
        int infoClass, out StorageInfo info, uint size);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string path, StringBuilder name, uint length);
    public static string VolumeName(string path) {
        var name = new StringBuilder(1024);
        if (!GetVolumeNameForVolumeMountPointW(path, name, (uint)name.Capacity))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return name.ToString();
    }
    public static StorageInfo Query(string path) {
        using (var h = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            StorageInfo result;
            if (!GetFileInformationByHandleEx(h, 16, out result,
                (uint)Marshal.SizeOf(typeof(StorageInfo))))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return result;
        }
    }
}
'@
}
function Test-SupportedSectorSizes([uint32[]]$Sizes) {
    return ($Sizes.Count -eq 4 -and @($Sizes | Where-Object { $_ -ne 512 -and $_ -ne 4096 }).Count -eq 0)
}
function Get-StorageCompatibility([string]$Path) {
    $fullPath = [IO.Path]::GetFullPath($Path)
    if ($fullPath.Length -gt [IO.Path]::GetPathRoot($fullPath).Length) {
        $fullPath = $fullPath.TrimEnd([char]92,[char]47)
    }
    $info = [NosGMPrivateStorageProbe]::Query($fullPath)
    $line = "[Storage] $Path logical=$($info.LogicalBytesPerSector) atomic=$($info.PhysicalBytesPerSectorForAtomicity) performance=$($info.PhysicalBytesPerSectorForPerformance) effective=$($info.FileSystemEffectivePhysicalBytesPerSectorForAtomicity)"
    Write-Host $line
    Add-Content -LiteralPath $diagnostics -Value $line
    $sizes = @($info.LogicalBytesPerSector, $info.PhysicalBytesPerSectorForAtomicity,
        $info.PhysicalBytesPerSectorForPerformance, $info.FileSystemEffectivePhysicalBytesPerSectorForAtomicity)
    return (Test-SupportedSectorSizes $sizes)
}
function Assert-CompatibleStorage([string]$Path) {
    if (-not (Get-StorageCompatibility $Path)) {
        throw "SQL storage sector preflight failed for $Path. SQL Server requires 512/4096-byte sectors."
    }
}
# LocalDB runs as the current user. Apply explicit access only to the new
# private backing directory and its own database files, never shared ACLs.
function Set-PrivateSqlFileAccess([bool]$RepairFiles) {
    if (-not $privateStorageCreated -or [string]::IsNullOrEmpty($privateStorageTarget) -or
        $instance -cne "NosGMTestKit_$token" -or $token -cnotmatch '^[0-9a-f]{32}$' -or
        $privateStorageTarget -cne $privateVolumeRoot -or
        $env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
        throw "Refusing non-private SQL file access changes."
    }
    Assert-PrivateVolumeIdentity
    $target = Get-Item -LiteralPath $privateStorageTarget -Force
    if (-not $target.PSIsContainer -or ($target.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Private backing directory is not an ordinary directory."
    }
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $identity.User; $account = $identity.Name } finally { $identity.Dispose() }
    $acl = Get-Acl -LiteralPath $target.FullName
    $rule = [System.Security.AccessControl.FileSystemAccessRule]::new(
        $sid, [System.Security.AccessControl.FileSystemRights]::FullControl,
        ([System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [System.Security.AccessControl.InheritanceFlags]::ObjectInherit),
        [System.Security.AccessControl.PropagationFlags]::None,
        [System.Security.AccessControl.AccessControlType]::Allow)
    $acl.SetAccessRule($rule)
    Set-Acl -LiteralPath $target.FullName -AclObject $acl
    Write-Host "[Private SQL access] LocalDB owner=$account SID=$sid; private directory ACL set."
    Add-Content -LiteralPath $diagnostics -Value ("Private directory ACL: " + (Get-Acl -LiteralPath $target.FullName).Sddl)
    # A write/read/delete probe checks effective access, not just ACL syntax.
    $probePath = Join-Path $target.FullName ("access-probe-" + $token + ".tmp")
    $probe = [IO.File]::Open($probePath,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $probe.WriteByte(123); $probe.Position = 0
        if ($probe.ReadByte() -ne 123) { throw "Private storage access probe failed." }
    } finally { $probe.Dispose(); [IO.File]::Delete($probePath) }
    if ($RepairFiles) {
        # Only invoked after the exact private instance is stopped, before
        # any economic database exists. Do not repair arbitrary children.
        foreach ($file in @(Get-ChildItem -LiteralPath $target.FullName -File -Force |
                Where-Object { $_.Name -match '^(master|mastlog|model|modellog|msdbdata|msdblog|tempdb|templog)\.(mdf|ldf)$' })) {
            if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Unexpected reparse point on a private SQL system file."
            }
            Add-Content -LiteralPath $diagnostics -Value ("Private system file before repair: " + $file.Name + " attributes=" + $file.Attributes + " ACL=" + (Get-Acl -LiteralPath $file.FullName).Sddl)
            $fileAcl = Get-Acl -LiteralPath $file.FullName
            $fileRule = [System.Security.AccessControl.FileSystemAccessRule]::new(
                $sid,[System.Security.AccessControl.FileSystemRights]::FullControl,
                [System.Security.AccessControl.AccessControlType]::Allow)
            $fileAcl.SetAccessRule($fileRule)
            Set-Acl -LiteralPath $file.FullName -AclObject $fileAcl
            if ($file.IsReadOnly) { $file.IsReadOnly = $false }
            $handle = [IO.File]::Open($file.FullName,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::ReadWrite)
            $handle.Dispose()
            Write-Host "[Private SQL access] Verified read/write access to $($file.Name)"
        }
    }
}
# Resolve only the partition belonging to the newly created image.
function Get-PrivateVolumePartition {
    if (-not $privateDiskCreated -or [string]::IsNullOrEmpty($privateVolumeGuid) -or
        (Split-Path -Parent $privateDiskPath) -cne $privateStorageRoot -or
        (Split-Path -Leaf $privateStorageRoot) -cne "NosGMStorage-$token") {
        throw "Private volume identity missing."
    }
    $image = Get-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop
    $disks = @($image | Get-Disk -ErrorAction Stop)
    if (-not $image.Attached -or $disks.Count -ne 1 -or $disks[0].IsBoot -or $disks[0].IsSystem) {
        throw "Private volume image identity mismatch."
    }
    $parts = @($disks[0] | Get-Partition -ErrorAction Stop | Where-Object { $_.PartitionNumber -eq $privatePartitionNumber })
    if ($parts.Count -ne 1 -or -not (@($parts[0].AccessPaths) -contains $privateVolumeGuid)) {
        throw "Private volume partition identity mismatch."
    }
    return $parts[0]
}
function Assert-PrivateVolumeIdentity {
    $null = Get-PrivateVolumePartition
    if ([NosGMPrivateStorageProbe]::VolumeName($privateVolumeRoot) -cne $privateVolumeGuid) {
        throw "Private drive letter no longer identifies the owned image."
    }
}
# Process-only environment overrides. Never edit the registry, Windows
# known-folder registration, machine/user environment or real profile.
function Set-PrivateProcessEnvironment([bool]$UsePrivate) {
    $values = if ($UsePrivate) { $privateProfileEnvironment } else { $originalProfileEnvironment }
    foreach ($name in $overriddenProfileNames) {
        [Environment]::SetEnvironmentVariable($name,$values[$name],"Process")
    }
    foreach ($name in $overriddenProfileNames) {
        $actual = [Environment]::GetEnvironmentVariable($name,"Process")
        if ([string]$actual -cne [string]$values[$name]) {
            throw "Process environment round-trip mismatch: $name"
        }
    }
}
function Write-RunnerFingerprint {
    # Read-only diagnostics. Never enumerate arbitrary environment variables,
    # credentials, other instance configuration or change Windows settings.
    $lines = @()
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $lines += "[Runner fingerprint] os=$($os.Caption) version=$($os.Version) build=$($os.BuildNumber) architecture=$($os.OSArchitecture)"
    } catch { $lines += "[Runner fingerprint] OS inventory unavailable: $($_.Exception.Message)" }
    $image = [Environment]::GetEnvironmentVariable("ImageOS","Process")
    $version = [Environment]::GetEnvironmentVariable("ImageVersion","Process")
    $lines += "[Runner fingerprint] image=$image image_version=$version powershell=$($PSVersionTable.PSVersion) clr=$([Environment]::Version) processors=$([Environment]::ProcessorCount)"
    try {
        $binaries = @((Get-Item -LiteralPath $localdb -ErrorAction Stop))
        $binaries += @(Get-ChildItem -Path (Join-Path $env:ProgramFiles "Microsoft SQL Server\*\LocalDB\Binn\sqlservr.exe") -File -ErrorAction SilentlyContinue)
        foreach ($binary in $binaries) {
            $lines += "[Runner fingerprint] binary=$($binary.FullName) file_version=$($binary.VersionInfo.FileVersion) product_version=$($binary.VersionInfo.ProductVersion) sha256=$((Get-FileHash -LiteralPath $binary.FullName -Algorithm SHA256).Hash)"
        }
    } catch { $lines += "[Runner fingerprint] binary inventory unavailable: $($_.Exception.Message)" }
    foreach ($line in $lines) {
        Write-Host $line
        Add-Content -LiteralPath $diagnostics -Value $line
    }
}
function Write-StartupPathInventory {
    # Read-only: these observations are not proof that sqlservr used a path.
    $paths = [ordered]@{}
    foreach ($name in $profileEnvironmentNames) {
        if ($name -notin @("HOMEDRIVE","HOMEPATH")) {
            $paths["env:$name"] = [Environment]::GetEnvironmentVariable($name,"Process")
        }
    }
    $paths["environment-home"] = $env:HOMEDRIVE + $env:HOMEPATH
    $paths["original-localappdata"] = $originalProfileEnvironment["LOCALAPPDATA"]
    $paths["original-userprofile"] = $originalProfileEnvironment["USERPROFILE"]
    $paths["process-temp"] = [IO.Path]::GetTempPath()
    $paths["localdb-binary-directory"] = Split-Path -Parent $localdb
    $paths["system-root"] = $env:SystemRoot
    $paths["program-data"] = $env:ProgramData
    foreach ($folder in @("UserProfile","LocalApplicationData","ApplicationData","CommonApplicationData")) {
        try {
            $kind = [Environment+SpecialFolder]([Enum]::Parse([Environment+SpecialFolder],$folder))
            $paths["known-folder:$folder"] = [Environment]::GetFolderPath($kind,[Environment+SpecialFolderOption]::DoNotVerify)
        } catch { Write-Warning "Known-folder lookup unavailable: $folder" }
    }
    foreach ($label in $paths.Keys) {
        $path = [string]$paths[$label]
        try {
            if ([string]::IsNullOrWhiteSpace($path) -or -not [IO.Path]::IsPathRooted($path) -or -not (Test-Path -LiteralPath $path -PathType Container)) {
                $line = "[Startup path] $label path=$path status=missing-or-unavailable"
            } else {
                $compatible = Get-StorageCompatibility $path
                $line = "[Startup path] $label path=$path compatible=$compatible"
            }
            Write-Host $line
            Add-Content -LiteralPath $diagnostics -Value $line
        } catch {
            $line = "[Startup path] $label probe unavailable: $($_.Exception.Message)"
            Write-Warning $line
            Add-Content -LiteralPath $diagnostics -Value $line
        }
    }
}
function Initialize-PrivateStorage {
    if ($instance -cne "NosGMTestKit_$token" -or $token -cnotmatch '^[0-9a-f]{32}$' -or
        $env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
        throw "Refusing storage changes outside the private hosted runner."
    }
    Initialize-StorageProbe
    if (-not (Test-SupportedSectorSizes @(512,512,512,512)) -or
        -not (Test-SupportedSectorSizes @(512,4096,4096,4096)) -or
        -not (Test-SupportedSectorSizes @(4096,4096,4096,4096)) -or
        (Test-SupportedSectorSizes @(4096,8192,8192,4096)) -or
        (Test-SupportedSectorSizes @(512,4096,4096,0))) {
        throw "SQL sector compatibility classifier self-test failed."
    }
    Write-Host "[PASS] SQL sector compatibility classification (512/4096 accepted; 8192/unknown rejected)"
    if (-not (Test-Path -LiteralPath $instanceParent -PathType Container)) {
        New-Item -ItemType Directory -Force -Path $instanceParent | Out-Null
    }
    if ((Test-Path -LiteralPath $instancePath) -or (Test-PrivateInstance)) { throw "Private instance name or path already exists." }
    $nativeCompatible = Get-StorageCompatibility $instanceParent
    if ($RequireNativeStorage -and -not $nativeCompatible) {
        throw "Native comparison arm requires compatible storage; refusing to label redirected storage as native."
    }
    if ($nativeCompatible -and -not $ForcePrivateVhdx) {
        Write-Host "[PASS] Native LocalDB storage compatible; no redirection required."
        return
    }
    if ($ForcePrivateVhdx) {
        Write-Host "[Storage] Controlled VHDX validation requested; nativeCompatible=$nativeCompatible"
    }

    # Native storage is incompatible, or controlled redirection was requested.
    # Prefer a dedicated private virtual disk
    # rather than the shared runner temp volume: the latter had OS error 5
    # opening master.mdf and mastlog.ldf despite compatible sector geometry.
    # Never change a physical disk, registry key or default instance.
    if (Test-Path -LiteralPath $privateStorageRoot) { throw "Private storage path already exists." }
    New-Item -ItemType Directory -Path $privateStorageRoot | Out-Null
    $script:privateStorageCreated = $true
    $tempCompatible = Get-StorageCompatibility $privateStorageRoot
    Write-Host "[Storage] Runner temp compatibility=$tempCompatible; using private disk for redirected instance."
    & {
        $newVhd = Get-Command New-VHD -ErrorAction SilentlyContinue
        $imageCreated = $false
        if ($null -ne $newVhd) {
            try {
                # Specify both logical and physical geometry for the VHDX.
                $script:privateDiskCreated = $true
                New-VHD -Path $privateDiskPath -Dynamic -SizeBytes 4GB -LogicalSectorSizeBytes 512 -PhysicalSectorSizeBytes 4096 -ErrorAction Stop | Out-Null
                $imageCreated = Test-Path -LiteralPath $privateDiskPath -PathType Leaf
            } catch {
                Write-Warning "Hyper-V VHDX creation unavailable: $($_.Exception.Message)"
                # New-VHD never mounts a disk. Remove only the newly attempted
                # private image, never an image obtained from external input.
                if (Test-Path -LiteralPath $privateDiskPath -PathType Leaf) {
                    if ((Get-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop).Attached) {
                        throw "Refusing fallback while private VHDX remains attached."
                    }
                    Remove-Item -LiteralPath $privateDiskPath -Force
                }
            }
        }
        if (-not $imageCreated) {
            # DiskPart supports VHDX creation without the optional Hyper-V
            # module. Controlled mode must exercise VHDX, never classic VHD.
            # Normal mode retains the prior VHD fallback. Only create the
            # private image; no diskpart select/format commands.
            if (-not $ForcePrivateVhdx) {
                $script:privateDiskPath = Join-Path $privateStorageRoot "LocalDB.vhd"
            }
            $diskpartScript = Join-Path $privateStorageRoot "create-vhd.txt"
            Set-Content -LiteralPath $diskpartScript -Encoding ASCII -Value ('create vdisk file="' + $privateDiskPath + '" maximum=4096 type=expandable')
            $script:privateDiskCreated = $true
            & diskpart.exe /s $diskpartScript
            if ($LASTEXITCODE -ne 0) { throw "Private virtual disk creation failed." }
        }
        if (-not (Test-Path -LiteralPath $privateDiskPath -PathType Leaf)) { throw "Private disk image was not created." }
        if ($ForcePrivateVhdx -and [IO.Path]::GetExtension($privateDiskPath) -cne ".vhdx") {
            throw "Controlled validation requires a VHDX image."
        }
        $previousDisks = @(Get-Disk | ForEach-Object { $_.Number })
        Mount-DiskImage -ImagePath $privateDiskPath -Access ReadWrite -NoDriveLetter -ErrorAction Stop | Out-Null
        $image = Get-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop
        $disks = @($image | Get-Disk -ErrorAction Stop)
        if (-not $image.Attached -or $disks.Count -ne 1) { throw "Private image did not resolve to exactly one mounted disk." }
        $disk = $disks[0]
        if ($previousDisks -contains $disk.Number -or $disk.IsBoot -or $disk.IsSystem -or
            $disk.PartitionStyle -ne "RAW" -or $disk.Size -lt 3GB -or $disk.Size -gt 4GB -or
            ($disk.LogicalSectorSize -ne 512 -and $disk.LogicalSectorSize -ne 4096) -or
            ($disk.PhysicalSectorSize -ne 512 -and $disk.PhysicalSectorSize -ne 4096)) {
            throw "Refusing to initialize disk: private image identity or sector geometry invalid."
        }
        Write-Host "[Storage] Private image=$([IO.Path]::GetExtension($privateDiskPath)) logical=$($disk.LogicalSectorSize) physical=$($disk.PhysicalSectorSize)"
        # Only the disk reached through the newly created image is initialized.
        $disk | Initialize-Disk -PartitionStyle GPT -PassThru -ErrorAction Stop |
            New-Partition -UseMaximumSize -AssignDriveLetter -ErrorAction Stop |
            Format-Volume -FileSystem NTFS -NewFileSystemLabel "NosGMTestKit" -Confirm:$false -Force -ErrorAction Stop | Out-Null
        $volumes = @(Get-DiskImage -ImagePath $privateDiskPath | Get-Disk | Get-Partition |
            Get-Volume -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter -and $_.FileSystem -eq "NTFS" -and $_.FileSystemLabel -eq "NosGMTestKit" })
        if ($volumes.Count -ne 1) { throw "Private formatted volume was not found." }
        $volumeRoot = ([string]$volumes[0].DriveLetter) + ":\"
        Assert-CompatibleStorage $volumeRoot
        $script:privateVolumeRoot = $volumeRoot
        $script:privateStorageTarget = $volumeRoot
        $script:privateVolumeGuid = [NosGMPrivateStorageProbe]::VolumeName($volumeRoot)
        $partitions = @(Get-DiskImage -ImagePath $privateDiskPath | Get-Disk | Get-Partition | Where-Object { $_.DriveLetter -eq $volumes[0].DriveLetter })
        if ($partitions.Count -ne 1) { throw "Private partition not found." }
        $script:privatePartitionNumber = $partitions[0].PartitionNumber
    }
    Assert-PrivateVolumeIdentity
    Assert-CompatibleStorage $privateStorageTarget
    Set-PrivateSqlFileAccess $false
    # Test process-local profile paths on the owned volume. Never change
    # Windows known-folder registration or the real user profile.
    $script:privateProfile = Join-Path $privateVolumeRoot ("Profile-" + $token)
    $script:privateLocalAppData = Join-Path $privateProfile "AppData\Local"
    if (Test-Path -LiteralPath $privateProfile) { throw "Private profile path already exists." }
    $script:instanceParent = Join-Path $privateLocalAppData "Microsoft\Microsoft SQL Server Local DB\Instances"
    $script:instancePath = Join-Path $instanceParent $instance
    New-Item -ItemType Directory -Path $instanceParent -Force | Out-Null
    Assert-CompatibleStorage $instanceParent
    $script:privateTemp = Join-Path $privateLocalAppData "Temp"
    $roaming = Join-Path $privateProfile "AppData\Roaming"
    foreach ($directory in @($privateTemp,$roaming)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        Assert-CompatibleStorage $directory
    }
    $script:privateProfileEnvironment = @{
        USERPROFILE=$privateProfile; LOCALAPPDATA=$privateLocalAppData; APPDATA=$roaming
        TEMP=$privateTemp; TMP=$privateTemp; HOME=$privateProfile
        HOMEDRIVE=([IO.Path]::GetPathRoot($privateProfile).TrimEnd([char]92))
        HOMEPATH=$privateProfile.Substring(2)
    }
    $script:privateProfileActive = $true
    Set-PrivateProcessEnvironment $true
    Assert-PrivateStartupStorage
    Write-StartupPathInventory
    Write-Host "[PASS] Private VHDX process-profile storage verified: $privateVolumeGuid"
    Write-Host "[Profile experiment] mode=$ProfileExperiment overridden=$($overriddenProfileNames -join ',') private_working_directory=$($ProfileExperiment -ceq 'working-directory')"
    if ($ForcePrivateVhdx -and (-not $privateDiskCreated -or -not $privateProfileActive -or [IO.Path]::GetExtension($privateDiskPath) -cne ".vhdx")) {
        throw "Controlled VHDX validation did not establish private redirection."
    }
}
function Remove-PrivateStorage {
    if ($privateProfileActive) {
        Assert-PrivateVolumeIdentity
        if ($instanceAttempted -and (Test-PrivateInstance)) {
            throw "Private instance remains registered; refusing to release its storage."
        }
        # Check the original process environment too. An implementation that
        # ignores the overrides must not leave a registered native instance
        # unnoticed. This is a read-only name enumeration, never an alias action.
        # Restore all process paths before detaching the disk. In particular,
        # TEMP/TMP must not point at a volume that is being dismounted.
        Set-PrivateProcessEnvironment $false
        if (Test-PrivateInstance) {
            throw "Private name remains registered in the native profile; refusing to release its storage."
        }
        if (Test-Path -LiteralPath $nativeInstancePath) {
            throw "Unexpected native private instance directory remains; refusing storage release."
        }
        if ($identityMismatch) {
            throw "Unexpected LocalDB identity: retain the disposable image for runner teardown rather than risk detaching storage from an unidentified instance."
        }
        if (Test-Path -LiteralPath $instancePath) {
            $entry = Get-Item -LiteralPath $instancePath -Force
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Unexpected private instance reparse point."
            }
        }
        # The disposable image contains the entire experimental profile.
    }
    if ($privateDiskCreated -and (Test-Path -LiteralPath $privateDiskPath -PathType Leaf)) {
        $image = Get-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop
        if ($image.Attached) {
            Dismount-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop | Out-Null
        }
        if ((Get-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop).Attached) {
            throw "Private virtual disk remains attached."
        }
    }
    if ($privateStorageCreated -and (Test-Path -LiteralPath $privateStorageRoot)) {
        if ((Split-Path -Leaf $privateStorageRoot) -cne "NosGMStorage-$token") { throw "Unexpected storage cleanup path." }
        Remove-Item -LiteralPath $privateStorageRoot -Recurse -Force
    }
}

# Native SqlLocalDB may print a failure even when returning exit code 0.
# Capture both streams and check the semantic result in addition to exit code.
function Invoke-LocalDb([string[]]$Arguments) {
    # Do not act on a generic alias even if LocalDB resolves a junction to it.
    if ($Arguments.Count -lt 1 -or $Arguments[0] -cnotin @("info","create","start","stop","delete") -or
        $instance -cne "NosGMTestKit_$token" -or $token -cnotmatch '^[0-9a-f]{32}$' -or
        ($Arguments[0] -cne "info" -and ($Arguments.Count -lt 2 -or $Arguments[1] -cne $instance)) -or
        ($Arguments[0] -ceq "info" -and $Arguments.Count -gt 1 -and $Arguments[1] -cne $instance)) {
        throw "Refusing non-private LocalDB command."
    }
    $previousPreference = $ErrorActionPreference
    $pushed = $false
    try {
        # SqlLocalDB and its child process inherit a compatible working
        # directory when the private profile is active. The read-only
        # native-profile cleanup enumeration keeps its original directory.
        if ($ProfileExperiment -ceq "working-directory" -and $privateProfileActive -and $env:USERPROFILE -ceq $privateProfile) {
            Assert-PrivateVolumeIdentity
            Push-Location -LiteralPath $privateProfile
            $pushed = $true
        }
        $ErrorActionPreference = "Continue"
        $output = @(& $localdb @Arguments 2>&1)
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previousPreference
        if ($pushed) { Pop-Location }
    }
    $lines = @($output | ForEach-Object { $_.ToString() })
    $message = $lines -join [Environment]::NewLine
    Write-Host "[LocalDB] $($Arguments[0]) exit=$code"
    foreach ($line in $lines) { Write-Host $line }
    Add-Content -LiteralPath $diagnostics -Value ("[LocalDB] " + $Arguments[0] + " exit=" + $code + [Environment]::NewLine + $message)
    if ($Arguments[0] -ceq "create" -and $message -match '(?im)LocalDB instance "([^"]+)" created' -and $Matches[1] -cne $instance) {
        $script:identityMismatch = $true
        throw "LocalDB returned a different instance name; refusing further creation attempts."
    }
    if ($code -ne 0 -or $message -match '(?i)\b(failed|failure|error occurred|does not exist|cannot be|could not|not found)\b') {
        throw "LocalDB command failed: $($Arguments[0]) ($code). $message"
    }
    return $lines
}
function Test-PrivateInstance {
    $names = @(Invoke-LocalDb @("info"))
    return @($names | Where-Object { $_.Trim() -ceq $instance }).Count -eq 1
}
# Resolve a local pipe only from the exact private instance metadata.
# The pipe identifier must also belong to an owned, live LocalDB engine
# whose three startup paths are the exact randomized private paths.
function Convert-PrivatePipeMetadata([string[]]$Info, [string]$ExpectedName) {
    if ($ExpectedName -cnotmatch '^NosGMTestKit_[0-9a-f]{32}$') { throw "Unexpected private instance name." }
    $names = @($Info | Where-Object { $_ -match '^\s*Name:\s*' })
    $states = @($Info | Where-Object { $_ -match '^\s*State:\s*' })
    $pipes = @($Info | Where-Object { $_ -match '^\s*Instance pipe name:\s*' })
    if ($names.Count -ne 1 -or $names[0] -cnotmatch ('^\s*Name:\s*' + [regex]::Escape($ExpectedName) + '\s*$') -or
        $states.Count -ne 1 -or $states[0] -notmatch '^\s*State:\s*Running\s*$' -or $pipes.Count -ne 1) {
        throw "Exact private running instance metadata is unavailable."
    }
    $match = [regex]::Match($pipes[0],'^\s*Instance pipe name:\s*(np:\\\\\.\\pipe\\LOCALDB#([0-9a-f]{8})\\tsql\\query)\s*$',
        [Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if (-not $match.Success) { throw "Expected a single local LocalDB pipe." }
    return [pscustomobject]@{ Pipe=$match.Groups[1].Value; EngineName=("LOCALDB#" + $match.Groups[2].Value) }
}
function Test-PrivatePipeMetadataParser {
    $name = "NosGMTestKit_00000000000000000000000000000001"
    $sample = @("Name:               $name","State:              Running",'Instance pipe name: np:\\.\pipe\LOCALDB#F8F5E086\tsql\query')
    $parsed = Convert-PrivatePipeMetadata $sample $name
    if ($parsed.Pipe -cne 'np:\\.\pipe\LOCALDB#F8F5E086\tsql\query' -or $parsed.EngineName -cne "LOCALDB#F8F5E086") {
        throw "Private pipe parser positive test failed."
    }
    $invalid = @(
        @{Lines=@("Name: MSSQLLocalDB",$sample[1],$sample[2])},
        @{Lines=@($sample[0],"State: Stopped",$sample[2])},
        @{Lines=@($sample[0],$sample[1],'Instance pipe name: np:\\remote\pipe\LOCALDB#F8F5E086\tsql\query')},
        @{Lines=@($sample[0],$sample[1],'Instance pipe name: tcp:localhost,1433')},
        @{Lines=@($sample[0],$sample[1],$sample[2],$sample[2])},
        @{Lines=@($sample[0],$sample[1],'Instance pipe name: np:\\.\pipe\LOCALDB#INVALID\tsql\query')}
    )
    foreach ($case in $invalid) {
        $rejected = $false
        try { Convert-PrivatePipeMetadata $case.Lines $name | Out-Null } catch { $rejected = $true }
        if (-not $rejected) { throw "Private pipe parser accepted invalid metadata." }
    }
    Write-Host "[PASS] Private pipe metadata parser (valid local pipe and six rejected cases)"
}
function Get-PrivatePipeEndpoint {
    if (-not $privateProfileActive -or -not (Test-PrivateInstance)) {
        throw "Private redirected instance is not registered."
    }
    Assert-PrivateStartupStorage
    $info = @(Invoke-LocalDb @("info",$instance))
    $metadata = Convert-PrivatePipeMetadata $info $instance
    $pipe = $metadata.Pipe
    $engineName = $metadata.EngineName
    $processes = @(Get-CimInstance Win32_Process -Filter "Name = 'sqlservr.exe'" -ErrorAction Stop |
        Where-Object { $_.CommandLine -and $_.CommandLine -match ('(?i)(?:^|\s)-s' + [regex]::Escape($engineName) + '(?:\s|$)') })
    if ($processes.Count -ne 1) { throw "Private pipe does not identify exactly one live SQL process." }
    $engine = $processes[0]
    if ([string]::IsNullOrWhiteSpace($engine.ExecutablePath) -or
        [IO.Path]::GetFileName($engine.ExecutablePath) -ine "sqlservr.exe" -or
        $engine.ExecutablePath -notmatch '(?i)\\Microsoft SQL Server\\[0-9]+\\LocalDB\\Binn\\+sqlservr\.exe$') {
        throw "Unexpected private SQL engine executable."
    }
    $owner = Invoke-CimMethod -InputObject $engine -MethodName GetOwnerSid -ErrorAction Stop
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        if ($owner.ReturnValue -ne 0 -or $owner.Sid -cne $identity.User.Value) {
            $script:identityMismatch = $true
            throw "Private SQL engine is not owned by the current runner identity."
        }
    } finally { $identity.Dispose() }
    $startupFiles = @{d="master.mdf";l="mastlog.ldf";e="error.log"}
    foreach ($flag in $startupFiles.Keys) {
        $expected = Join-Path $instancePath $startupFiles[$flag]
        $arguments = [regex]::Matches($engine.CommandLine,('(?i)(?:^|\s)-' + $flag + '\s*"([^"]+)"'))
        if ($arguments.Count -ne 1 -or [IO.Path]::GetFullPath($arguments[0].Groups[1].Value) -ine [IO.Path]::GetFullPath($expected)) {
            $script:identityMismatch = $true
            throw "Private SQL engine startup file mismatch: $flag"
        }
        $file = Get-Item -LiteralPath $expected -Force
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Unexpected private SQL engine startup file type."
        }
    }
    Assert-PrivateVolumeIdentity
    Write-Host "[Private SQL endpoint] exact instance=$instance pid=$($engine.ProcessId) transport=local-named-pipe"
    return [pscustomobject]@{ Pipe=$pipe; ProcessId=[int]$engine.ProcessId }
}
function Write-PrivateDiagnostics {
    # Only inspect paths owned by this invocation; never read another instance.
    try {
        $heading = "[LocalDB diagnostic] time=$([DateTime]::UtcNow.ToString('o')) expected_instance=$instance"
        Write-Host $heading
        Add-Content -LiteralPath $diagnostics -Value $heading
        if ($privateDiskCreated -and $null -ne $privateVolumeGuid) {
            try {
                $partition = Get-PrivateVolumePartition
                $message = "Private image volume=$privateVolumeGuid access_paths=" + ($partition.AccessPaths -join ";")
                Write-Host $message
                Add-Content -LiteralPath $diagnostics -Value $message
            } catch { Add-Content -LiteralPath $diagnostics -Value ("Private volume diagnostic: " + $_.Exception.Message) }
        }
        if ($privateProfileActive) { Write-StartupPathInventory }
        $directories = @($instancePath)
        # Only inspect the random private name, not other native instances.
        if ($nativeInstancePath -cne $instancePath -and (Test-Path -LiteralPath $nativeInstancePath -PathType Container)) {
            Write-Warning "Unexpected native directory for exact private instance exists."
            $directories += $nativeInstancePath
        }
        if ($privateStorageCreated -and -not [string]::IsNullOrEmpty($privateStorageTarget)) {
            $directories += $privateStorageTarget
        }
        foreach ($directory in $directories) {
            if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
                Add-Content -LiteralPath $diagnostics -Value ("Missing private path: " + $directory)
                continue
            }
            $entry = Get-Item -LiteralPath $directory -Force
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                Write-Warning "Refusing diagnostic traversal of unexpected private reparse point."
                continue
            }
            Add-Content -LiteralPath $diagnostics -Value ("Private directory: " + $entry.FullName + " attributes=" + $entry.Attributes)
            $files = @(Get-ChildItem -LiteralPath $directory -File -Force)
            foreach ($file in $files | Select-Object -First 30) {
                Add-Content -LiteralPath $diagnostics -Value ("Private file: " + $file.Name + " bytes=" + $file.Length + " attributes=" + $file.Attributes)
            }
            foreach ($log in @($files |
                    Where-Object { $_.Name -match '^(error\.log|ERRORLOG)(\.\d+)?$' -and ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 } |
                    Sort-Object LastWriteTime -Descending | Select-Object -First 3)) {
                $tail = @(Get-Content -LiteralPath $log.FullName -Tail 100)
                Add-Content -LiteralPath $diagnostics -Value ("Private engine log: " + $log.FullName)
                Add-Content -LiteralPath $diagnostics -Value $tail
                $tail | ForEach-Object { Write-Host $_ }
            }
        }
        # A failed startup may already have exited. Capture only an extant
        # SQL process explicitly tagged with the exact private token.
        try {
            foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'sqlservr.exe'" -ErrorAction Stop |
                Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($instance,[StringComparison]::OrdinalIgnoreCase) -ge 0 })) {
                $line = "Private SQL process pid=$($process.ProcessId) command_line=$($process.CommandLine)"
                Write-Host $line
                Add-Content -LiteralPath $diagnostics -Value $line
            }
        } catch { Add-Content -LiteralPath $diagnostics -Value ("Private process diagnostics unavailable: " + $_.Exception.Message) }
        # Read-only instance metadata and API output; never change registry keys.
        try { if (Test-PrivateInstance) { Invoke-LocalDb @("info",$instance) | Out-Null } } catch { Add-Content -LiteralPath $diagnostics -Value ("Private instance info unavailable: " + $_.Exception.Message) }
        # Native startup can fail before creating an engine log. Include only
        # recent application events explicitly referencing this private name.
        try {
            $events = @(Get-WinEvent -FilterHashtable @{LogName="Application"; StartTime=$privateStartupStarted.ToLocalTime()} -MaxEvents 500 -ErrorAction Stop |
                Where-Object { $_.Message -and $_.Message.IndexOf($instance,[StringComparison]::OrdinalIgnoreCase) -ge 0 })
            foreach ($event in $events | Select-Object -First 30) {
                $line = "Private event " + $event.Id + " " + $event.ProviderName + ": " + $event.Message
                Add-Content -LiteralPath $diagnostics -Value $line
                Write-Host $line
            }
            # LocalDB API errors may omit the private token. Record only
            # provider, ID and timestamp for unattributed events, not messages.
            $apiEvents = @(Get-WinEvent -FilterHashtable @{LogName="Application"; StartTime=$privateStartupStarted.ToLocalTime()} -MaxEvents 500 -ErrorAction Stop |
                Where-Object { $_.ProviderName -match 'SQLLocalDB|SQL Server Local DB' })
            foreach ($event in $apiEvents | Select-Object -First 30) {
                # Event 528 is a generic startup failure. For untagged events
                # retain only numeric error tokens, not arbitrary event payload.
                $codes = @([regex]::Matches([string]$event.Message,'(?i)\b0x[0-9a-f]{4,8}\b') | ForEach-Object { $_.Value } | Select-Object -Unique)
                $line = "LocalDB API event (unattributed) id=$($event.Id) provider=$($event.ProviderName) time=$($event.TimeCreated) codes=$($codes -join ',')"
                Add-Content -LiteralPath $diagnostics -Value $line
                Write-Host $line
            }
        } catch {
            Add-Content -LiteralPath $diagnostics -Value ("Private event diagnostics unavailable: " + $_.Exception.Message)
        }
    } catch {
        Write-Warning "Unable to collect private LocalDB diagnostics: $($_.Exception.Message)"
    }
}
function Assert-PrivateStartupStorage {
    if ($privateProfileActive) {
        Assert-PrivateVolumeIdentity
        if ($privateProfile -cne (Join-Path $privateVolumeRoot ("Profile-" + $token)) -or
            $instancePath -cne (Join-Path $instanceParent $instance) -or
            $env:USERPROFILE -cne $privateProfile -or $env:LOCALAPPDATA -cne $privateLocalAppData) {
            throw "Private process profile identity mismatch."
        }
        foreach ($name in $overriddenProfileNames) {
            if ([string]([Environment]::GetEnvironmentVariable($name,"Process")) -cne [string]$privateProfileEnvironment[$name]) {
                throw "Private process environment mismatch: $name"
            }
        }
        if (Test-Path -LiteralPath $nativeInstancePath) {
            $script:identityMismatch = $true
            throw "Unexpected native-profile directory for private instance."
        }
        # TEMP and TMP are intentionally tested individually; GetTempPath can
        # prefer TMP over TEMP. Only require the private effective path when
        # the selected TMP override is expected to take precedence.
        if ($ProfileExperiment -ceq "TMP" -and [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([char]92) -ine [IO.Path]::GetFullPath($privateTemp).TrimEnd([char]92)) {
            throw "Process temporary directory did not resolve to the private VHDX."
        }
        foreach ($directory in @($privateProfile,$privateLocalAppData,$privateTemp,$privateProfileEnvironment["APPDATA"],$instanceParent)) {
            $entry = Get-Item -LiteralPath $directory -Force
            if (-not $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Unexpected private profile directory type."
            }
            Assert-CompatibleStorage $directory
        }
        if (Test-Path -LiteralPath $instancePath) {
            $entry = Get-Item -LiteralPath $instancePath -Force
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Private SQL instance must be a real directory, not a junction."
            }
            Assert-CompatibleStorage $instancePath
        }
    } else {
        Assert-CompatibleStorage $instanceParent
    }
}
# SqlConnectionStringBuilder implements IDictionary. Windows PowerShell 5.1
# can interpret dot-property assignments as connection-string keywords, e.g.
# DataSource rather than the supported "Data Source". Use canonical indexer
# keys and the CLR getter explicitly, then round-trip every safety setting.
function New-PrivateConnectionString([string]$Catalog, [int]$TimeoutSeconds, [bool]$UsePool = $false) {
    if (($Catalog -cne "master" -and $Catalog -cne $db) -or
        ($TimeoutSeconds -ne 5 -and $TimeoutSeconds -ne 30) -or
        $instance -cnotmatch '^NosGMTestKit_[0-9a-f]{32}$' -or
        $db -cnotmatch '^NosGMTrade_[0-9a-f]{32}$' -or
        $instance -cne "NosGMTestKit_$token" -or $db -cne "NosGMTrade_$token") {
        throw "Refusing unexpected isolated SQL connection settings."
    }
    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
    $source = "(localdb)\$instance"
    if (-not [string]::IsNullOrEmpty($privatePipe)) {
        if (-not $privateProfileActive -or $privateEnginePid -le 0 -or
            $privatePipe -notmatch '^np:\\\\\.\\pipe\\LOCALDB#[0-9a-f]{8}\\tsql\\query$') {
            throw "Refusing invalid private pipe connection."
        }
        $source = $privatePipe
    }
    $builder["Data Source"] = $source
    $builder["Initial Catalog"] = $Catalog
    $builder["Integrated Security"] = $true
    if ($UsePool -and ($Catalog -cne $db -or $SoakMinutes -eq 0 -or -not $Pooled)) { throw "Unexpected pooled connection request." }
    $builder["Pooling"] = $UsePool
    $builder["Max Pool Size"] = 16
    $builder["Min Pool Size"] = 0
    $builder["Connect Timeout"] = $TimeoutSeconds
    $value = $builder.get_ConnectionString()
    $roundTrip = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($value)
    if ([string]$roundTrip["Data Source"] -cne $source -or
        [string]$roundTrip["Initial Catalog"] -cne $Catalog -or
        -not [bool]$roundTrip["Integrated Security"] -or
        ([bool]$roundTrip["Pooling"] -ne $UsePool) -or
        [int]$roundTrip["Max Pool Size"] -ne 16 -or [int]$roundTrip["Min Pool Size"] -ne 0 -or
        [int]$roundTrip["Connect Timeout"] -ne $TimeoutSeconds -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["User ID"]) -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["Password"]) -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["AttachDbFilename"]) -or
        -not [string]::IsNullOrEmpty([string]$roundTrip["Failover Partner"])) {
        throw "Isolated SQL connection string failed round-trip validation."
    }
    return $value
}
function Test-SqlReady {
    # Discard stale endpoints on every readiness probe. Native compatible
    # storage retains the ordinary exact-name connection; redirected
    # storage uses only a freshly resolved and process-validated pipe.
    $script:privateEndpointValidated = $false
    $script:privateSqlDirectory = $null
    $script:privatePipe = $null
    $script:privateEnginePid = 0
    $script:privateReadinessStage = "pipe-resolution"
    if ($privateProfileActive) {
        $endpoint = Get-PrivatePipeEndpoint
        $script:privatePipe = $endpoint.Pipe
        $script:privateEnginePid = $endpoint.ProcessId
    }
    $script:privateReadinessStage = "client-connect"
    $client = [System.Data.SqlClient.SqlConnection]::new((New-PrivateConnectionString "master" 5))
    try {
        $client.Open()
        $script:privateReadinessStage = "sql-identity-and-file-placement"
        $command = $client.CreateCommand()
        try {
            $command.CommandTimeout = 5
            $command.CommandText = "SELECT CASE WHEN DB_NAME() = N'master' AND SERVERPROPERTY('IsLocalDB') = 1 THEN 1 ELSE 0 END"
            if ([int]($command.ExecuteScalar()) -ne 1) { throw "Unexpected LocalDB readiness response." }
            if ($privateProfileActive) {
                $command.CommandText = "SELECT CONVERT(int,SERVERPROPERTY('ProcessID'))"
                if ([int]($command.ExecuteScalar()) -ne $privateEnginePid) { $script:identityMismatch = $true; throw "SQL endpoint process identity mismatch." }
            }
            $command.CommandText = "SELECT physical_name FROM sys.master_files WHERE database_id IN (1,2,3,4)"
            $reader = $command.ExecuteReader()
            $paths = @()
            try { while ($reader.Read()) { $paths += $reader.GetString(0) } }
            finally { $reader.Dispose() }
            if ($paths.Count -lt 8) { throw "Unexpected system database file count." }
            $allowedDirectories = @($instancePath)
            # Require exact instance directory, never a volume root or native alias.
            $allowedDirectories = @($allowedDirectories | ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd([char]92) })
            foreach ($file in $paths) {
                $directory = [IO.Path]::GetFullPath((Split-Path -Parent $file)).TrimEnd([char]92)
                if ($allowedDirectories -notcontains $directory) { $script:identityMismatch = $true; throw "SQL system file escaped the private instance directory." }
                Assert-CompatibleStorage (Split-Path -Parent $file)
            }
            $command.CommandText = "SELECT physical_name FROM sys.master_files WHERE database_id=1 AND file_id=1"
            $masterFile = [string]$command.ExecuteScalar()
            $masterDirectory = [IO.Path]::GetFullPath((Split-Path -Parent $masterFile)).TrimEnd([char]92)
            if ($allowedDirectories -notcontains $masterDirectory) { throw "Unexpected master database directory." }
            if ($privateProfileActive) { Assert-PrivateStartupStorage }
            $script:privateSqlDirectory = [IO.Path]::GetFullPath((Split-Path -Parent $masterFile))
            Assert-CompatibleStorage $privateSqlDirectory
            if ($privateProfileActive) {
                if (Test-Path -LiteralPath $nativeInstancePath) { throw "LocalDB ignored the isolated process profile." }
                $marker = Join-Path $privateVolumeRoot ("NosGM-private-" + $token + ".marker")
                if (Test-Path -LiteralPath $marker) {
                    if ((Get-Content -LiteralPath $marker -Raw).Trim() -cne $token) {
                        throw "Unexpected private volume token."
                    }
                } else { Set-Content -LiteralPath $marker -Value $token -Encoding ASCII }
            }
            $command.CommandText = "SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath')), CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultLogPath'))"
            $reader = $command.ExecuteReader()
            try {
                if (-not $reader.Read()) { throw "SQL default data and log paths unavailable." }
                for ($i = 0; $i -lt 2; $i++) {
                    if ($reader.IsDBNull($i)) { throw "SQL default database path unavailable." }
                    $defaultPath = $reader.GetString($i)
                    if ($privateProfileActive) {
                        # LocalDB may retain its native user-profile default
                        # on an 8 KB volume. The harness creates every database
                        # with explicit files beside verified private master.
                        $compatible = Get-StorageCompatibility $defaultPath
                        Write-Host "[Storage] SQL default path compatible=$compatible; not used for fixture creation."
                    } else { Assert-CompatibleStorage $defaultPath }
                }
            } finally { $reader.Dispose() }
            $command.CommandText = "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion')), CONVERT(nvarchar(128),SERVERPROPERTY('Edition')), CONVERT(int,SERVERPROPERTY('ProcessID'))"
            $reader = $command.ExecuteReader()
            try {
                if (-not $reader.Read()) { throw "SQL engine fingerprint unavailable." }
                $line = "[SQL engine fingerprint] version=$($reader.GetString(0)) edition=$($reader.GetString(1)) pid=$($reader.GetInt32(2))"
                Write-Host $line
                Add-Content -LiteralPath $diagnostics -Value $line
            } finally { $reader.Dispose() }
            $script:privateEndpointValidated = $true
            $script:privateReadinessStage = "validated"
            Write-Host "[PASS] Private SQL system files and default data/log storage validated"
            if ($privateProfileActive) { Write-Host "[PASS] Private named pipe SQL identity and physical file placement validated" }

        } finally { $command.Dispose() }
    } finally { $client.Dispose() }
}
function Start-PrivateInstance([bool]$AllowCreate) {
    $script:privateEndpointValidated = $false
    $script:privatePipe = $null
    $script:privateEnginePid = 0
    $script:privateSqlDirectory = $null
    [System.Data.SqlClient.SqlConnection]::ClearAllPools()
    $maximumAttempts = 4
    $script:privateStartupStarted = [DateTime]::UtcNow
    for ($attempt = 1; $attempt -le $maximumAttempts; $attempt++) {
        $stage = "storage-and-registration"
        try {
            Assert-PrivateStartupStorage
            if (-not (Test-PrivateInstance)) {
                if (-not $AllowCreate) { throw "Private instance disappeared; refusing to recreate a database during recovery." }
                $stage = "engine-create"
                Invoke-LocalDb @("create",$instance) | Out-Null
                # The failing runner reported a generic name after creation.
                # Never start or clean an alias; require exact registration.
                if (-not (Test-PrivateInstance)) {
                    $script:identityMismatch = $true
                    throw "Private LocalDB registration did not match the expected instance name."
                }
                if ($privateProfileActive -and ((Test-Path -LiteralPath $nativeInstancePath) -or -not (Test-Path -LiteralPath $instancePath -PathType Container))) {
                    $script:identityMismatch = $true
                    throw "LocalDB did not create the expected private profile directory."
                }
            }
            $stage = "engine-start"
            Invoke-LocalDb @("start",$instance) | Out-Null
            $stage = "client-readiness-and-identity"
            if (-not (Test-PrivateInstance)) { throw "Private LocalDB identity lost during startup." }
            # Running is not sufficient. Poll actual SQL readiness, including
            # all existing system-file and default storage geometry guards.
            for ($probe = 1; $probe -le 3; $probe++) {
                try {
                    Test-SqlReady
                    Write-Host "[PASS] Private LocalDB SQL readiness (attempt $attempt, probe $probe)"
                    return
                } catch {
                    Write-Warning "Private SQL readiness probe ${probe}/3 failed: $($_.Exception.Message)"
                    Write-Host "[LocalDB readiness failure] stage=$privateReadinessStage probe=$probe"
                    Add-Content -LiteralPath $diagnostics -Value "[LocalDB readiness failure] stage=$privateReadinessStage probe=$probe"
                    if ($identityMismatch -or $probe -eq 3) { throw }
                    Start-Sleep -Seconds (2 * $probe)
                }
            }
        } catch {
            $script:privateEndpointValidated = $false
            $script:privateSqlDirectory = $null
            $script:privatePipe = $null
            $script:privateEnginePid = 0
            Write-Warning "Private LocalDB readiness attempt ${attempt}/$maximumAttempts failed: $($_.Exception.Message)"
            Write-Host "[LocalDB failure stage] stage=$stage attempt=$attempt"
            Add-Content -LiteralPath $diagnostics -Value "[LocalDB failure stage] stage=$stage attempt=$attempt"
            Write-PrivateDiagnostics
            if ($identityMismatch -or $attempt -eq $maximumAttempts) { throw }
            # Before any test database exists, restart only the registered,
            # exact private instance. No destructive recreation, no default
            # instance, and never restart or repeat a failed economic probe.
            if ($AllowCreate -and -not $databaseMayExist -and (Test-PrivateInstance)) {
                $stopped = $false
                try { Invoke-LocalDb @("stop",$instance) | Out-Null; $stopped = $true }
                catch { Write-Warning "Private startup stop failed: $($_.Exception.Message)" }
                # Never repair native-profile files or retry a mismatched identity.
                if ($privateProfileActive -and (Test-Path -LiteralPath $nativeInstancePath)) {
                    $script:identityMismatch = $true
                    throw "LocalDB left a directory in the native profile; aborting retries."
                }
            }
            Start-Sleep -Seconds ([int](3 * [Math]::Pow(2,$attempt-1)))
        }
    }
}
function Restart-VerifiedPrivateInstance {
    # The endpoint is valid only for the current engine generation.
    if (-not $privateEndpointValidated) { throw "Cannot restart an unverified private endpoint." }
    $oldPipe = $privatePipe
    $oldEnginePid = $privateEnginePid
    $script:privateEndpointValidated = $false
    Invoke-LocalDb @("stop",$instance) | Out-Null
    Start-PrivateInstance $false
    if ($privateProfileActive) {
        if ($privatePipe -ceq $oldPipe -and $privateEnginePid -eq $oldEnginePid) {
            throw "Recovery did not establish a new private SQL engine generation."
        }
        Write-Host "[PASS] Private named pipe endpoint refreshed after restart"
    }
}
function Remove-RegisteredPrivateInstance {
    # All mutations remain tied to the unique token, and deletion is verified.
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        if (-not (Test-PrivateInstance)) { return }
        try {
            try { Invoke-LocalDb @("stop",$instance) | Out-Null }
            catch {
                if (Test-PrivateInstance) { Invoke-LocalDb @("stop",$instance,"-k") | Out-Null }
                else { return }
            }
            if (Test-PrivateInstance) { Invoke-LocalDb @("delete",$instance) | Out-Null }
            if (Test-PrivateInstance) { throw "Private LocalDB instance still exists after cleanup." }
            return
        } catch {
            Write-Warning "Private LocalDB cleanup attempt ${attempt}/3 failed: $($_.Exception.Message)"
            Write-PrivateDiagnostics
            if ($attempt -eq 3) { throw }
            Start-Sleep -Seconds (3 * $attempt)
        }
    }
}
function Invoke-Probe([string]$Mode) {
    if (-not $privateEndpointValidated -or [string]::IsNullOrEmpty($privateSqlDirectory)) { throw "Private SQL endpoint and file placement not verified." }
    $previous = [Environment]::GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_DIRECTORY","Process")
    $previousVolume = [Environment]::GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_VOLUME_ROOT","Process")
    $previousPipe = [Environment]::GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PIPE","Process")
    $previousPid = [Environment]::GetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PID","Process")
    if ($privateProfileActive) {
        $current = Get-PrivatePipeEndpoint
        if ($current.Pipe -cne $privatePipe -or $current.ProcessId -ne $privateEnginePid) {
            throw "Private SQL endpoint changed after readiness; refusing workload."
        }
    }
    # Every child process (including recovery/cleanup and crash workers)
    # receives a freshly written configuration after readiness validation.
    $testConnection = New-PrivateConnectionString $db 30 ([bool]$Pooled)
    [xml]$written = Get-Content -LiteralPath "$exe.config" -Raw
    $entry = $written.SelectSingleNode("/configuration/connectionStrings/add[@name='NosGmContext']")
    if ($null -eq $entry -or $entry.GetAttribute("providerName") -cne "System.Data.SqlClient" -or
        $written.SelectNodes("/configuration/connectionStrings/add").Count -ne 1 -or
        $written.SelectNodes("/configuration/connectionStrings/clear").Count -ne 1) {
        throw "Private child configuration structure changed."
    }
    $entry.SetAttribute("connectionString",$testConnection)
    $written.Save("$exe.config")
    [xml]$verified = Get-Content -LiteralPath "$exe.config" -Raw
    if ($verified.SelectSingleNode("/configuration/connectionStrings/add[@name='NosGmContext']").GetAttribute("connectionString") -cne $testConnection) {
        throw "Private child endpoint configuration failed round-trip validation."
    }
    try {
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_DIRECTORY",$privateSqlDirectory,"Process")
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_VOLUME_ROOT",$privateVolumeRoot,"Process")
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PIPE",$privatePipe,"Process")
        $pidValue = if ($privateProfileActive) { [string]$privateEnginePid } else { $null }
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PID",$pidValue,"Process")
        & $exe $Mode $token
        if ($LASTEXITCODE -ne 0) { throw "SQL integration mode $Mode failed ($LASTEXITCODE)." }
    } finally {
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_DIRECTORY",$previous,"Process")
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_VOLUME_ROOT",$previousVolume,"Process")
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PIPE",$previousPipe,"Process")
        [Environment]::SetEnvironmentVariable("NOSGM_TESTKIT_PRIVATE_SQL_PID",$previousPid,"Process")
    }
}

# Inspect assembly manifests without executing assemblies or importing World settings.
# Reflection-only byte loading avoids holding open files in the temporary directory.
function Get-AssemblyToken([System.Reflection.AssemblyName]$Name) {
    $bytes = $Name.GetPublicKeyToken()
    if ($null -eq $bytes -or $bytes.Length -eq 0) { return "" }
    return [BitConverter]::ToString($bytes).Replace("-", "").ToLowerInvariant()
}
function Get-IsolatedBindingRedirects([string]$Directory) {
    $assemblies = @{}
    $referencesByName = @{}
    foreach ($dll in @(Get-ChildItem -LiteralPath $Directory -Filter "*.dll" -File)) {
        try {
            $identity = [System.Reflection.AssemblyName]::GetAssemblyName($dll.FullName)
        } catch [System.BadImageFormatException] {
            Write-Host "[SQL bindings] Skipping non-managed image: $($dll.Name)"
            continue
        }
        if ($assemblies.ContainsKey($identity.Name)) {
            throw "Duplicate managed assembly identity in isolated directory: $($identity.Name)"
        }
        $assemblies[$identity.Name] = $identity
        $assembly = [System.Reflection.Assembly]::ReflectionOnlyLoad([System.IO.File]::ReadAllBytes($dll.FullName))
        $referencesByName[$identity.Name] = @($assembly.GetReferencedAssemblies())
    }
    $minimumVersions = @{}
    $externalReferences = @{}
    $unresolved = @{}
    foreach ($source in @($referencesByName.Keys | Sort-Object)) {
        foreach ($reference in $referencesByName[$source]) {
            if (-not $assemblies.ContainsKey($reference.Name)) {
                $externalReferences[$reference.FullName] = $true
                continue
            }
            $target = $assemblies[$reference.Name]
            $referenceToken = Get-AssemblyToken $reference
            $targetToken = Get-AssemblyToken $target
            if ($referenceToken -ne $targetToken -or $reference.CultureName -ne $target.CultureName) {
                $unresolved["$source -> $($reference.FullName) (identity mismatch)"] = $true
                continue
            }
            if ($reference.Version -eq $target.Version) { continue }
            if ($referenceToken.Length -eq 0) { continue } # CLR redirects apply to strong names.
            if ($reference.Version -gt $target.Version) {
                # Never silently redirect a newer reference to an older binary.
                $unresolved["$source -> $($reference.FullName) (older local $($target.Version))"] = $true
                continue
            }
            if (-not $minimumVersions.ContainsKey($target.Name) -or
                $reference.Version -lt $minimumVersions[$target.Name]) {
                $minimumVersions[$target.Name] = $reference.Version
            }
        }
    }
    # The rollback path calls the actual production logger. Verify the exact
    # identity used by Core before opening SQL, and never fall back to old packages.
    if (-not $assemblies.ContainsKey("log4net") -or -not $referencesByName.ContainsKey("NosGm.Core")) {
        throw "Missing isolated log4net or NosGm.Core assembly."
    }
    $loggerRefs = @($referencesByName["NosGm.Core"] | Where-Object { $_.Name -eq "log4net" })
    if ($loggerRefs.Count -ne 1) { throw "Expected one log4net reference in NosGm.Core." }
    $loggerRef = $loggerRefs[0]
    $loggerTarget = $assemblies["log4net"]
    if ((Get-AssemblyToken $loggerRef) -ne "669e0ddf0bb1aa2a" -or
        (Get-AssemblyToken $loggerTarget) -ne (Get-AssemblyToken $loggerRef) -or
        $loggerTarget.CultureName -ne $loggerRef.CultureName -or
        $loggerTarget.Version -lt [version]"3.0.0.0" -or
        $loggerTarget.Version -lt $loggerRef.Version) {
        throw "Unexpected or older log4net identity in isolated build output."
    }
    if ($loggerRef.Version -ne $loggerTarget.Version -and -not $minimumVersions.ContainsKey("log4net")) {
        throw "Missing required log4net binding redirect."
    }
    Write-Host "[SQL bindings] Core log4net $($loggerRef.Version) -> $($loggerTarget.Version)"
    foreach ($entry in @($unresolved.Keys | Sort-Object)) {
        Write-Host "[SQL bindings] Unresolved local reference (no redirect): $entry"
    }
    foreach ($entry in @($externalReferences.Keys | Sort-Object)) {
        Write-Host "[SQL bindings] Non-local reference (framework/GAC or optional): $entry"
    }
    Write-Host "[SQL bindings] Inspected $($assemblies.Count) managed assemblies; $($minimumVersions.Count) upward redirects; $($unresolved.Count) unresolved local references."
    $nodes = @(
        foreach ($name in @($minimumVersions.Keys | Sort-Object)) {
            $target = $assemblies[$name]
            $culture = $target.CultureName
            if ([string]::IsNullOrEmpty($culture)) { $culture = "neutral" }
            $escapedName = [System.Security.SecurityElement]::Escape($target.Name)
            $escapedCulture = [System.Security.SecurityElement]::Escape($culture)
            $tokenText = Get-AssemblyToken $target
            $from = $minimumVersions[$name]
            $to = $target.Version
            Write-Host "[SQL bindings] Redirect $name $from-$to -> $to"
            "      <dependentAssembly><assemblyIdentity name=`"$escapedName`" publicKeyToken=`"$tokenText`" culture=`"$escapedCulture`"/><bindingRedirect oldVersion=`"$from-$to`" newVersion=`"$to`"/></dependentAssembly>"
        }
    )
    return ($nodes -join [Environment]::NewLine)
}

# Fail before any LocalDB creation if either connection string cannot be
# constructed or parsed on the actual Windows PowerShell runner.
Test-PrivatePipeMetadataParser
$readinessConnection = New-PrivateConnectionString "master" 5
$testConnection = New-PrivateConnectionString $db 30 ([bool]$Pooled)
$escapedTestConnection = [System.Security.SecurityElement]::Escape($testConnection)
Write-Host "[PASS] Isolated SQL connection string preflight (PowerShell $($PSVersionTable.PSVersion))"
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $diagnostics) | Out-Null
    Set-Content -LiteralPath $diagnostics -Value "Private LocalDB startup diagnostics" -Encoding UTF8
    Write-RunnerFingerprint
    # Copy binaries only. Do not load World.exe.config or any real settings.
    Get-ChildItem -LiteralPath $world -Filter "*.dll" -File | Copy-Item -Destination $work
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_TradeOperation.sql") -Destination (Join-Path $work "TradeOperation.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_BazaarListingOperation.sql") -Destination (Join-Path $work "BazaarListingOperation.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_BazaarPurchaseOperation.sql") -Destination (Join-Path $work "BazaarPurchaseOperation.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_BazaarRecollectOperation.sql") -Destination (Join-Path $work "BazaarRecollectOperation.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20261212_EconomicConcurrency.sql") -Destination (Join-Path $work "EconomicConcurrency.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20261212_WalletRevision.sql") -Destination (Join-Path $work "WalletRevision.sql")
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20261212_EconomyLockIndexes.sql") -Destination (Join-Path $work "EconomyLockIndexes.sql")
    $bindingRedirects = Get-IsolatedBindingRedirects $work
    $config = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <configSections>
    <section name="entityFramework" type="System.Data.Entity.Internal.ConfigFile.EntityFrameworkSection, EntityFramework, Version=6.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" requirePermission="false"/>
  </configSections>
  <connectionStrings>
    <clear/>
    <add name="NosGmContext" providerName="System.Data.SqlClient" connectionString="$escapedTestConnection"/>
  </connectionStrings>
  <entityFramework>
    <providers>
      <provider invariantName="System.Data.SqlClient" type="System.Data.Entity.SqlServer.SqlProviderServices, EntityFramework.SqlServer"/>
    </providers>
  </entityFramework>
  <runtime>
    <assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
$bindingRedirects
    </assemblyBinding>
  </runtime>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8.1"/></startup>
</configuration>
"@
    Set-Content -LiteralPath "$exe.config" -Value $config -Encoding UTF8
    # Check the actual generated configuration, not just its source string.
    [xml]$writtenConfig = Get-Content -LiteralPath "$exe.config" -Raw
    $entry = $writtenConfig.SelectSingleNode("/configuration/connectionStrings/add[@name='NosGmContext']")
    if ($null -eq $entry -or
        $entry.GetAttribute("providerName") -cne "System.Data.SqlClient" -or
        $entry.GetAttribute("connectionString") -cne $testConnection -or
        $writtenConfig.SelectNodes("/configuration/connectionStrings/add").Count -ne 1 -or
        $writtenConfig.SelectNodes("/configuration/connectionStrings/clear").Count -ne 1) {
        throw "Generated SQL harness configuration failed isolation validation."
    }
    Write-Host "[PASS] Generated private SQL configuration validated"
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Framework C# compiler missing." }
    $references = @("EntityFramework.dll","NosGm.DAL.EF.dll","NosGm.DAL.DAO.dll",
        "NosGm.Data.dll","NosGm.Domain.dll","NosGm.Mapper.dll","NosGm.DAL.Interface.dll",
        "NosGm.DAL.dll","Newtonsoft.Json.dll","NosGm.Core.dll","log4net.dll")
    $compilerArgs = @("/nologo","/target:exe","/platform:x64","/out:$exe",
        "/reference:System.Data.dll","/reference:System.Configuration.dll","/reference:System.Core.dll",
        "/reference:System.ComponentModel.DataAnnotations.dll","/reference:System.Xml.dll")
    foreach ($name in $references) {
        $path = Join-Path $work $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing compiled dependency: $name" }
        $compilerArgs += "/reference:$path"
    }
    $compilerArgs += (Join-Path $root "tests/NosGM.TestKit/SqlIntegration/TradeSqlIntegration.cs")
    $compilerArgs += (Join-Path $root "tests/NosGM.TestKit/SqlIntegration/MixedEconomySoak.cs")
    & $csc @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "SQL integration harness compilation failed." }

    Initialize-PrivateStorage
    $instanceAttempted = $true
    Start-PrivateInstance $true
    $script:privateStartupValidated = $true
    if ($StartupOnly) {
        Restart-VerifiedPrivateInstance
        Write-Host "[PASS] Isolated VHDX startup experiment $ProfileExperiment; no economic workload executed"
        return
    }
    $databaseMayExist = $true
    if ($SoakMinutes -eq 0) {
        Invoke-Probe "run"
        # Stop the actual database process after all client connections have closed.
        Restart-VerifiedPrivateInstance
        Invoke-Probe "verify"
        # Preserve all phase 6B checks before running independent 6C scenarios.
        Invoke-Probe "advanced"
        Write-Host "[PASS] SQL Server LocalDB integration and recovery"
    } else {
        $poolMode = if ($Pooled) { "pooled" } else { "unpooled" }
        Invoke-Probe "soak-$SoakMinutes-$poolMode"
        Write-Host "[PASS] Isolated mixed economy soak ($SoakMinutes minutes, $poolMode)"
    }
}
catch {
    $primaryFailure = $_
    Write-PrivateDiagnostics
    throw
}
finally {
    # Never act on an existing shared/default instance. Check our exact name,
    # including instances partially created during a failed native command.
    $cleanupFailure = $null
    try {
        if ($instanceAttempted -and (Test-PrivateInstance)) {
            try {
                if ($databaseMayExist) {
                    Start-PrivateInstance $false
                    Invoke-Probe "cleanup"
                }
            } finally {
                Remove-RegisteredPrivateInstance
            }
            if (Test-PrivateInstance) { throw "Private LocalDB instance still exists after cleanup." }
        }
    } catch {
        $cleanupFailure = $_
        Write-Warning "Private LocalDB cleanup failed: $($_.Exception.Message)"
    } finally {
        try {
            # Do not detach storage under a surviving private instance.
            if ($privateStorageCreated) {
                if ($instanceAttempted -and (Test-PrivateInstance)) {
                    throw "Private instance still exists; refusing to detach its storage."
                }
                Remove-PrivateStorage
                if ((Test-Path -LiteralPath $instancePath) -or (Test-Path -LiteralPath $privateStorageRoot)) {
                    throw "Private redirection or storage remained after cleanup."
                }
                Write-Host "[PASS] Private storage released"
            }
        } catch {
            if ($null -eq $cleanupFailure) { $cleanupFailure = $_ }
            Write-Warning "Private storage cleanup failed: $($_.Exception.Message)"
        }
        try {
            if ($privateProfileActive) {
                Set-PrivateProcessEnvironment $false
                Write-Host "[PASS] Original process profile and temporary environment restored"
            }
        } catch {
            if ($null -eq $cleanupFailure) { $cleanupFailure = $_ }
            Write-Warning "Private process environment restoration failed: $($_.Exception.Message)"
        }
        try {
            if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
        } catch {
            if ($null -eq $cleanupFailure) { $cleanupFailure = $_ }
            Write-Warning "Private test directory cleanup failed: $($_.Exception.Message)"
        }
    }
    if ($null -ne $cleanupFailure -and $null -eq $primaryFailure) { throw $cleanupFailure }
    if ($ForcePrivateVhdx -and $null -eq $primaryFailure -and $null -eq $cleanupFailure) {
        if (-not $privateDiskCreated -or -not $privateProfileActive -or -not $privateStartupValidated -or (-not $StartupOnly -and -not $databaseMayExist) -or
            [IO.Path]::GetExtension($privateDiskPath) -cne ".vhdx" -or (Test-PrivateInstance) -or
            (Test-Path -LiteralPath $instancePath) -or (Test-Path -LiteralPath $privateStorageRoot)) {
            throw "Controlled VHDX validation did not complete the private lifecycle."
        }
        if ($StartupOnly) {
            Write-Host "[PASS] Private VHDX startup-only lifecycle: $ProfileExperiment, readiness and removal."
        } else {
            Write-Host "[PASS] Controlled private VHDX lifecycle: process profile, SQL workload, recovery/cleanup and removal."
        }
    }
}
