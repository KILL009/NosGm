$ErrorActionPreference = "Stop"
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
$privateStorageRoot = Join-Path $env:RUNNER_TEMP "NosGMStorage-$token"
$privateDiskPath = Join-Path $privateStorageRoot "LocalDB.vhdx"
$privateStorageTarget = $null
$privateStorageCreated = $false
$privateDiskCreated = $false
$privateJunctionAttempted = $false
$privateVolumeGuid = $null
$privatePartitionNumber = $null
$accessFixtureActive = $false
$accessFixture = Join-Path $work "LocalDBAccessFixture-$token"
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
    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity {
        public uint Attributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerial, SizeHigh, SizeLow, LinkCount, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileIdentity result);
    public static void AssertSingleOrdinaryFile(string path) {
        // Query the file itself, without following a reparse point.
        using (var h = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero)) {
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            FileIdentity result;
            if (!GetFileInformationByHandle(h, out result))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (result.LinkCount != 1 || (result.Attributes & 0x410u) != 0)
                throw new InvalidOperationException("Private SQL file is linked or not an ordinary file.");
        }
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
# Controls adapted from PR #292, without merging its infrastructure experiments.
# The private directory may live on the compatible runner temp volume OR a
# pinned private image. Never grant access to the volume root or shared profile.
function Test-SamePrivatePath([string]$Left, [string]$Right) {
    if ([string]::IsNullOrWhiteSpace($Left) -or [string]::IsNullOrWhiteSpace($Right)) { return $false }
    return [string]::Equals([IO.Path]::GetFullPath($Left).TrimEnd([char]92,[char]47),
        [IO.Path]::GetFullPath($Right).TrimEnd([char]92,[char]47), [StringComparison]::OrdinalIgnoreCase)
}
function Assert-OrdinaryPrivateDirectory([string]$Directory) {
    # Reject reparse points along the backing path, not just at its leaf.
    $current = [IO.Path]::GetFullPath($Directory)
    while (-not [string]::IsNullOrEmpty($current)) {
        $entry = Get-Item -LiteralPath $current -Force
        if (-not $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Unexpected non-ordinary private storage directory: $current"
        }
        $parent = [IO.DirectoryInfo]::new($current).Parent
        if ($null -eq $parent) { break }
        $current = $parent.FullName
    }
}
function Assert-PrivateBackingIdentity([string]$Directory) {
    if ($instance -cne "NosGMTestKit_$token" -or $token -cnotmatch '^[0-9a-f]{32}$' -or
        $env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
        throw "Refusing non-private SQL backing identity."
    }
    if ($accessFixtureActive -and -not $instanceAttempted -and
        (Test-SamePrivatePath $work (Join-Path $env:RUNNER_TEMP "NosGMTrade-$token")) -and
        (Test-SamePrivatePath $Directory $accessFixture)) {
        Assert-OrdinaryPrivateDirectory $Directory
        return
    }
    if (-not $privateStorageCreated -or -not (Test-SamePrivatePath $Directory $privateStorageTarget) -or
        -not (Test-SamePrivatePath $privateStorageRoot (Join-Path $env:RUNNER_TEMP "NosGMStorage-$token"))) {
        throw "Refusing access changes outside the unique private backing target."
    }
    Assert-OrdinaryPrivateDirectory $privateStorageRoot
    if ($privateDiskCreated) {
        # Re-resolve the owned image and pinned partition before touching files;
        # a drive letter alone is not proof that a disk still belongs to us.
        if ([string]::IsNullOrEmpty($privateVolumeGuid) -or $null -eq $privatePartitionNumber -or
            -not (Test-SamePrivatePath (Split-Path -Parent $privateDiskPath) $privateStorageRoot) -or
            (Split-Path -Leaf $privateDiskPath) -cnotin @("LocalDB.vhdx","LocalDB.vhd")) {
            throw "Private image identity is missing."
        }
        $diskFile = Get-Item -LiteralPath $privateDiskPath -Force
        if ($diskFile.PSIsContainer -or ($diskFile.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Unexpected private image file."
        }
        $image = Get-DiskImage -ImagePath $privateDiskPath -ErrorAction Stop
        $disks = @($image | Get-Disk -ErrorAction Stop)
        if (-not $image.Attached -or $disks.Count -ne 1 -or $disks[0].IsBoot -or $disks[0].IsSystem) {
            throw "Private mounted disk identity mismatch."
        }
        $parts = @($disks[0] | Get-Partition -ErrorAction Stop | Where-Object {
            $_.PartitionNumber -eq $privatePartitionNumber -and $_.DriveLetter -and @($_.AccessPaths) -contains $privateVolumeGuid
        })
        $volumeRoot = [IO.Path]::GetPathRoot($Directory)
        if ($parts.Count -ne 1 -or -not (Test-SamePrivatePath $volumeRoot (([string]$parts[0].DriveLetter) + ":\")) -or
            [NosGMPrivateStorageProbe]::VolumeName($volumeRoot) -cne $privateVolumeGuid -or
            -not (Test-SamePrivatePath $Directory (Join-Path $volumeRoot $instance))) {
            throw "Private image partition or backing path identity mismatch."
        }
    } elseif (-not (Test-SamePrivatePath $Directory (Join-Path $privateStorageRoot $instance))) {
        throw "Unexpected runner-temp backing target."
    }
    Assert-OrdinaryPrivateDirectory $Directory
}
function Assert-PrivateAccessTarget([string]$Directory) {
    if ($databaseMayExist) { throw "Refusing SQL file access changes after economic database creation." }
    Assert-PrivateBackingIdentity $Directory
}
function Test-PrivateAccessProbe([string]$Directory) {
    if (Test-SamePrivatePath $Directory $instancePath) {
        if (-not $privateJunctionAttempted) { throw "Private junction not established." }
        Assert-PrivateStartupStorage
        Assert-PrivateAccessTarget $privateStorageTarget
    } else {
        Assert-PrivateAccessTarget $Directory
    }
    $probePath = Join-Path $Directory ("access-probe-" + $token + ".tmp")
    $probe = [IO.File]::Open($probePath,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $probe.WriteByte(123)
        $probe.Flush()
        $probe.Position = 0
        if ($probe.ReadByte() -ne 123) { throw "Private storage read/write access probe failed." }
    } finally { $probe.Dispose(); [IO.File]::Delete($probePath) }
    if (Test-Path -LiteralPath $probePath) { throw "Private storage probe could not be deleted." }
    Write-Host "[PASS] Effective private SQL directory create/read/write/delete: $Directory"
}
function Get-CurrentSqlOwner {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { return @{ Sid = $identity.User; Account = $identity.Name } } finally { $identity.Dispose() }
}
function Set-PrivateDirectoryAccess([string]$Directory) {
    Assert-PrivateAccessTarget $Directory
    $owner = Get-CurrentSqlOwner
    $acl = Get-Acl -LiteralPath $Directory
    Add-Content -LiteralPath $diagnostics -Value ("Private directory before: " + $Directory + " ACL=" + $acl.Sddl)
    $rule = [Security.AccessControl.FileSystemAccessRule]::new(
        $owner.Sid, [Security.AccessControl.FileSystemRights]::FullControl,
        ([Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [Security.AccessControl.InheritanceFlags]::ObjectInherit),
        [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow)
    $acl.SetAccessRule($rule)
    Set-Acl -LiteralPath $Directory -AclObject $acl
    $actual = Get-Acl -LiteralPath $Directory
    $explicit = @($actual.GetAccessRules($true,$false,[Security.Principal.SecurityIdentifier]) | Where-Object {
        $_.IdentityReference -eq $owner.Sid -and $_.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow -and
        ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -eq [Security.AccessControl.FileSystemRights]::FullControl -and
        ($_.InheritanceFlags -band $rule.InheritanceFlags) -eq $rule.InheritanceFlags
    })
    if ($explicit.Count -eq 0) { throw "Explicit inheritable current SID rule was not persisted." }
    Add-Content -LiteralPath $diagnostics -Value ("Private directory after: " + $Directory + " ACL=" + $actual.Sddl)
    Write-Host "[Private SQL access] LocalDB owner=$($owner.Account) SID=$($owner.Sid); explicit inheritable rule set."
    Test-PrivateAccessProbe $Directory
}
function Test-PrivateSystemFileName([string]$Name) {
    return @("master.mdf","mastlog.ldf","model.mdf","modellog.ldf",
        "msdbdata.mdf","msdblog.ldf","tempdb.mdf","templog.ldf") -contains $Name
}
function Repair-PrivateSystemFile([string]$Directory, [string]$Name) {
    Assert-PrivateAccessTarget $Directory
    if (-not (Test-PrivateSystemFileName $Name)) { throw "Unexpected private SQL system file name." }
    $file = Get-Item -LiteralPath (Join-Path $Directory $Name) -Force
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
        -not (Test-SamePrivatePath $file.DirectoryName $Directory)) {
        throw "Unexpected private SQL system file identity."
    }
    [NosGMPrivateStorageProbe]::AssertSingleOrdinaryFile($file.FullName)
    $owner = Get-CurrentSqlOwner
    $acl = Get-Acl -LiteralPath $file.FullName
    Add-Content -LiteralPath $diagnostics -Value ("Private SQL file before: " + $file.Name + " attributes=" + $file.Attributes + " ACL=" + $acl.Sddl)
    $rule = [Security.AccessControl.FileSystemAccessRule]::new(
        $owner.Sid,[Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow)
    $acl.SetAccessRule($rule)
    Set-Acl -LiteralPath $file.FullName -AclObject $acl
    if ($file.IsReadOnly) { $file.IsReadOnly = $false }
    [NosGMPrivateStorageProbe]::AssertSingleOrdinaryFile($file.FullName)
    # No bytes are modified. Exclusive open fails if another process holds it.
    $handle = [IO.File]::Open($file.FullName,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $handle.Dispose()
    $file.Refresh()
    Add-Content -LiteralPath $diagnostics -Value ("Private SQL file after: " + $file.Name + " attributes=" + $file.Attributes + " ACL=" + (Get-Acl -LiteralPath $file.FullName).Sddl)
    Write-Host "[PASS] Private SQL system file exclusive read/write open: $($file.Name)"
}
function Test-PrivateAccessFailure([string]$Message) {
    return ($Message -match '(?im)\b(?:17204|5120)\b' -and
        $Message -match '(?im)\b(?:OS error:\s*5\b|Operating system error\s*5\b)' -and
        $Message -match '(?i)\b(?:master\.mdf|mastlog\.ldf)\b')
}
function Find-PrivateAccessFailure {
    Assert-PrivateAccessTarget $privateStorageTarget
    $logs = @(Get-ChildItem -LiteralPath $privateStorageTarget -File -Force |
        Where-Object { $_.Name -match '^(error\.log|ERRORLOG)$' -and ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 })
    foreach ($log in $logs) {
        if (Test-PrivateAccessFailure ((Get-Content -LiteralPath $log.FullName -Tail 100) -join [Environment]::NewLine)) { return $true }
    }
    return $false
}
function Test-PrivateStoppedState([string]$Info) {
    return ($Info -match '(?im)^\s*State:\s*Stopped\s*$' -and
        $Info -match ('(?im)^\s*Name:\s*' + [regex]::Escape($instance) + '\s*$'))
}
function Set-PrivateSqlFileAccess([bool]$RepairFiles) {
    Assert-PrivateAccessTarget $privateStorageTarget
    if ($RepairFiles) {
        # No repair if registration or stopped state cannot be established.
        if (-not $instanceAttempted -or -not (Test-PrivateInstance)) { throw "Private instance registration required for file repair." }
        Assert-PrivateStartupStorage
        $info = @(Invoke-LocalDb @("info",$instance)) -join [Environment]::NewLine
        if (-not (Test-PrivateStoppedState $info)) {
            throw "Private instance is not confirmed stopped; refusing system file changes."
        }
    }
    Set-PrivateDirectoryAccess $privateStorageTarget
    if ($RepairFiles) {
        $files = @(Get-ChildItem -LiteralPath $privateStorageTarget -Force |
            Where-Object { Test-PrivateSystemFileName $_.Name })
        if ($files.Count -eq 0) { throw "Access failure reported but no private system files exist." }
        foreach ($file in $files) { Repair-PrivateSystemFile $privateStorageTarget $file.Name }
        Test-PrivateAccessProbe $instancePath
        Write-Host "[PASS] Private SQL access repair completed before economic database creation."
    }
}
function Test-PrivateAccessControls {
    # Execute on every runner, even when native LocalDB needs no redirection.
    # Use synthetic files only, and the same guarded access implementation.
    if (Test-Path -LiteralPath $accessFixture) { throw "Private access fixture already exists." }
    New-Item -ItemType Directory -Path $accessFixture | Out-Null
    $script:accessFixtureActive = $true
    try {
        Set-PrivateDirectoryAccess $accessFixture
        $system = Join-Path $accessFixture "master.mdf"
        $sentinel = Join-Path $accessFixture "NosGMTrade-sentinel.mdf"
        [IO.File]::WriteAllBytes($system,[byte[]]@(42,17))
        [IO.File]::WriteAllBytes($sentinel,[byte[]]@(12))
        (Get-Item -LiteralPath $system).IsReadOnly = $true
        (Get-Item -LiteralPath $sentinel).IsReadOnly = $true
        $sentinelAcl = (Get-Acl -LiteralPath $sentinel).Sddl
        Repair-PrivateSystemFile $accessFixture "master.mdf"
        if ((Get-Item -LiteralPath $system).IsReadOnly -or
            [Convert]::ToBase64String([IO.File]::ReadAllBytes($system)) -cne "KhE=") {
            throw "Private file repair did not preserve contents and clear read-only."
        }
        $rejected = $false
        try { Repair-PrivateSystemFile $accessFixture "NosGMTrade-sentinel.mdf" } catch { $rejected = $true }
        if (-not $rejected -or -not (Get-Item -LiteralPath $sentinel).IsReadOnly -or
            (Get-Acl -LiteralPath $sentinel).Sddl -cne $sentinelAcl) { throw "Non-system file repair was not rejected." }
        $linked = Join-Path $accessFixture "mastlog.ldf"
        New-Item -ItemType HardLink -Path $linked -Target $sentinel | Out-Null
        $rejected = $false
        try { Repair-PrivateSystemFile $accessFixture "mastlog.ldf" } catch { $rejected = $true }
        if (-not $rejected -or (Get-Acl -LiteralPath $sentinel).Sddl -cne $sentinelAcl -or
            -not (Get-Item -LiteralPath $sentinel).IsReadOnly) { throw "Hard-linked system file repair was not rejected." }
        $rejected = $false
        try { Assert-PrivateAccessTarget $work } catch { $rejected = $true }
        if (-not $rejected -or (Test-PrivateSystemFileName "..\master.mdf") -or (Test-PrivateSystemFileName "master.ldf") -or
            -not (Test-PrivateAccessFailure "Error: 17204; master.mdf; OS error: 5(Access is denied.)") -or
            -not (Test-PrivateAccessFailure "Error: 5120; mastlog.ldf; Operating system error 5") -or
            (Test-PrivateAccessFailure "Error: 5120; master.mdf; Operating system error 53") -or
            (Test-PrivateAccessFailure "Error: 5120; other.mdf; Operating system error 5")) {
            throw "Private access classification or path guard self-test failed."
        }
        if (-not (Test-PrivateStoppedState "Name: $instance`nState: Stopped") -or
            (Test-PrivateStoppedState "Name: $instance`nState: Running") -or
            (Test-PrivateStoppedState "Name: MSSQLLocalDB`nState: Stopped")) {
            throw "Private stopped-state guard self-test failed."
        }
        $rejected = $false
        try {
            $script:databaseMayExist = $true
            try { Assert-PrivateAccessTarget $accessFixture } catch { $rejected = $true }
        } finally { $script:databaseMayExist = $false }
        if (-not $rejected) { throw "Post-workload access guard self-test failed." }
        Write-Host "[PASS] LocalDB 7.0 access regressions: scoped ACL, effective access, read-only repair, preserved bytes, rejected non-system/hard-linked file and path, error classification."
    } finally {
        $script:accessFixtureActive = $false
        Remove-Item -LiteralPath $accessFixture -Recurse -Force
    }
}

function Initialize-PrivateStorage {
    if ($instance -cne "NosGMTestKit_$token" -or $token -cnotmatch '^[0-9a-f]{32}$' -or
        $env:GITHUB_ACTIONS -ne "true" -or $env:RUNNER_ENVIRONMENT -ne "github-hosted") {
        throw "Refusing storage changes outside the private hosted runner."
    }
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
    if (Get-StorageCompatibility $instanceParent) {
        Write-Host "[PASS] Native LocalDB storage compatible; no redirection required."
        return
    }

    # Prefer the existing runner temp volume if it has compatible sectors.
    # Otherwise create a new, private virtual disk. Never change a physical
    # disk, registry key, existing LocalDB directory, or default instance.
    if (Test-Path -LiteralPath $privateStorageRoot) { throw "Private storage path already exists." }
    New-Item -ItemType Directory -Path $privateStorageRoot | Out-Null
    $script:privateStorageCreated = $true
    if (Get-StorageCompatibility $privateStorageRoot) {
        $script:privateStorageTarget = Join-Path $privateStorageRoot $instance
    } else {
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
            # Classic VHD is available through Windows' built-in diskpart,
            # even when the optional Hyper-V service or module is absent.
            # Only create the image; no diskpart select/format commands.
            $script:privateDiskPath = Join-Path $privateStorageRoot "LocalDB.vhd"
            $diskpartScript = Join-Path $privateStorageRoot "create-vhd.txt"
            Set-Content -LiteralPath $diskpartScript -Encoding ASCII -Value ('create vdisk file="' + $privateDiskPath + '" maximum=4096 type=expandable')
            $script:privateDiskCreated = $true
            & diskpart.exe /s $diskpartScript
            if ($LASTEXITCODE -ne 0) { throw "Private VHD creation failed." }
        }
        if (-not (Test-Path -LiteralPath $privateDiskPath -PathType Leaf)) { throw "Private disk image was not created." }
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
        # Only the disk reached through the newly created image is initialized.
        $disk | Initialize-Disk -PartitionStyle GPT -PassThru -ErrorAction Stop |
            New-Partition -UseMaximumSize -AssignDriveLetter -ErrorAction Stop |
            Format-Volume -FileSystem NTFS -NewFileSystemLabel "NosGMTestKit" -Confirm:$false -Force -ErrorAction Stop | Out-Null
        $volumes = @(Get-DiskImage -ImagePath $privateDiskPath | Get-Disk | Get-Partition |
            Get-Volume -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter -and $_.FileSystem -eq "NTFS" -and $_.FileSystemLabel -eq "NosGMTestKit" })
        if ($volumes.Count -ne 1) { throw "Private formatted volume was not found." }
        $volumeRoot = ([string]$volumes[0].DriveLetter) + ":\"
        Assert-CompatibleStorage $volumeRoot
        $script:privateVolumeGuid = [NosGMPrivateStorageProbe]::VolumeName($volumeRoot)
        $partitions = @(Get-DiskImage -ImagePath $privateDiskPath | Get-Disk | Get-Partition |
            Where-Object { $_.DriveLetter -eq $volumes[0].DriveLetter -and @($_.AccessPaths) -contains $privateVolumeGuid })
        if ($partitions.Count -ne 1) { throw "Private image partition identity could not be pinned." }
        $script:privatePartitionNumber = $partitions[0].PartitionNumber
        $script:privateStorageTarget = Join-Path $volumeRoot ("NosGMTestKit_" + $token)
    }
    New-Item -ItemType Directory -Path $privateStorageTarget | Out-Null
    Assert-CompatibleStorage $privateStorageTarget
    Set-PrivateSqlFileAccess $false
    $script:privateJunctionAttempted = $true
    New-Item -ItemType Junction -Path $instancePath -Target $privateStorageTarget | Out-Null
    # Verify the actual redirected directory, not just the backing volume.
    Assert-PrivateStartupStorage
    Test-PrivateAccessProbe $instancePath
    Write-Host "[PASS] Private LocalDB instance redirected to compatible disposable storage."
}
function Remove-PrivateStorage {
    if ($privateJunctionAttempted -and (Test-Path -LiteralPath $instancePath)) {
        if ($instance -cne "NosGMTestKit_$token") { throw "Unexpected private junction name." }
        $junction = Get-Item -LiteralPath $instancePath -Force
        if (($junction.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -or
            $junction.LinkType -ne "Junction" -or
            -not (@($junction.Target | ForEach-Object { ([string]$_).TrimEnd([char]92) }) -contains $privateStorageTarget.TrimEnd([char]92))) {
            throw "Refusing to remove an unexpected directory or junction."
        }
        # Nonrecursive deletion removes the junction, never follows its target.
        [IO.Directory]::Delete($instancePath, $false)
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
    try {
        $ErrorActionPreference = "Continue"
        $output = @(& $localdb @Arguments 2>&1)
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previousPreference
    }
    $lines = @($output | ForEach-Object { $_.ToString() })
    $message = $lines -join [Environment]::NewLine
    Write-Host "[LocalDB] $($Arguments[0]) exit=$code"
    foreach ($line in $lines) { Write-Host $line }
    Add-Content -LiteralPath $diagnostics -Value ("[LocalDB] " + $Arguments[0] + " exit=" + $code + [Environment]::NewLine + $message)
    if ($code -ne 0 -or $message -match '(?i)\b(failed|failure|error occurred|does not exist|cannot be|could not|not found)\b') {
        throw "LocalDB command failed: $($Arguments[0]) ($code). $message"
    }
    return $lines
}
function Test-PrivateInstance {
    $names = @(Invoke-LocalDb @("info"))
    return @($names | Where-Object { $_.Trim() -ceq $instance }).Count -eq 1
}
function Write-PrivateDiagnostics {
    # Only inspect paths owned by this invocation; never read another instance.
    try {
        $heading = "[LocalDB diagnostic] time=$([DateTime]::UtcNow.ToString('o')) expected_instance=$instance"
        Write-Host $heading
        Add-Content -LiteralPath $diagnostics -Value $heading
        $directories = @($instancePath)
        if ($privateStorageCreated -and -not [string]::IsNullOrEmpty($privateStorageTarget)) {
            $directories += $privateStorageTarget
        }
        foreach ($directory in $directories) {
            if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
                Add-Content -LiteralPath $diagnostics -Value ("Missing private path: " + $directory)
                continue
            }
            $entry = Get-Item -LiteralPath $directory -Force
            Add-Content -LiteralPath $diagnostics -Value ("Private directory: " + $entry.FullName + " attributes=" + $entry.Attributes)
            foreach ($log in @(Get-ChildItem -LiteralPath $directory -File -Force |
                    Where-Object { $_.Name -match '^(error\.log|ERRORLOG)(\.\d+)?$' } |
                    Sort-Object LastWriteTime -Descending | Select-Object -First 3)) {
                $tail = @(Get-Content -LiteralPath $log.FullName -Tail 100)
                Add-Content -LiteralPath $diagnostics -Value ("Private engine log: " + $log.FullName)
                Add-Content -LiteralPath $diagnostics -Value $tail
                $tail | ForEach-Object { Write-Host $_ }
            }
        }
        # Native startup can fail before creating an engine log. Include only
        # recent application events explicitly referencing this private name.
        try {
            $events = @(Get-WinEvent -FilterHashtable @{LogName="Application"; StartTime=(Get-Date).AddMinutes(-10)} -MaxEvents 150 -ErrorAction Stop |
                Where-Object { $_.Message -and $_.Message.IndexOf($instance,[StringComparison]::OrdinalIgnoreCase) -ge 0 })
            foreach ($event in $events) {
                Add-Content -LiteralPath $diagnostics -Value ("Private event " + $event.Id + " " + $event.ProviderName + ": " + $event.Message)
            }
        } catch {
            Add-Content -LiteralPath $diagnostics -Value ("Private event diagnostics unavailable: " + $_.Exception.Message)
        }
    } catch {
        Write-Warning "Unable to collect private LocalDB diagnostics: $($_.Exception.Message)"
    }
}
function Assert-PrivateStartupStorage {
    if ($privateJunctionAttempted) {
        Assert-PrivateBackingIdentity $privateStorageTarget
        if ((Split-Path -Leaf $privateStorageTarget) -cne $instance) {
            throw "Private storage target must preserve the exact instance name."
        }
        if (-not (Test-Path -LiteralPath $instancePath -PathType Container)) {
            throw "Private LocalDB junction disappeared before startup."
        }
        $entry = Get-Item -LiteralPath $instancePath -Force
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -or
            $entry.LinkType -ne "Junction" -or
            -not (@($entry.Target | ForEach-Object { ([string]$_).TrimEnd([char]92) }) -contains $privateStorageTarget.TrimEnd([char]92))) {
            throw "Private LocalDB startup junction identity mismatch."
        }
        Assert-CompatibleStorage $privateStorageTarget
        Assert-CompatibleStorage $instancePath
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
    $builder["Data Source"] = "(localdb)\$instance"
    $builder["Initial Catalog"] = $Catalog
    $builder["Integrated Security"] = $true
    if ($UsePool) { throw "Pooling is not allowed in ordinary SQL integration." }
    $builder["Pooling"] = $UsePool
    $builder["Max Pool Size"] = 16
    $builder["Min Pool Size"] = 0
    $builder["Connect Timeout"] = $TimeoutSeconds
    $value = $builder.get_ConnectionString()
    $roundTrip = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($value)
    if ([string]$roundTrip["Data Source"] -cne "(localdb)\$instance" -or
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
    # The only server this probe can reach is our randomly named LocalDB.
    $client = [System.Data.SqlClient.SqlConnection]::new($readinessConnection)
    try {
        $client.Open()
        $command = $client.CreateCommand()
        try {
            $command.CommandTimeout = 5
            $command.CommandText = "SELECT CASE WHEN DB_NAME() = N'master' AND SERVERPROPERTY('IsLocalDB') = 1 THEN 1 ELSE 0 END"
            if ([int]($command.ExecuteScalar()) -ne 1) { throw "Unexpected LocalDB readiness response." }
            $command.CommandText = "SELECT physical_name FROM sys.master_files WHERE database_id IN (1,2,3,4)"
            $reader = $command.ExecuteReader()
            $paths = @()
            try { while ($reader.Read()) { $paths += $reader.GetString(0) } }
            finally { $reader.Dispose() }
            if ($paths.Count -lt 8) { throw "Unexpected system database file count." }
            foreach ($file in $paths) {
                $directory = Split-Path -Parent $file
                Assert-CompatibleStorage $directory
            }
            $command.CommandText = "SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath')), CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultLogPath'))"
            $reader = $command.ExecuteReader()
            try {
                if (-not $reader.Read()) { throw "SQL default data and log paths unavailable." }
                for ($i = 0; $i -lt 2; $i++) {
                    if ($reader.IsDBNull($i)) { throw "SQL default database path unavailable." }
                    Assert-CompatibleStorage ($reader.GetString($i))
                }
            } finally { $reader.Dispose() }
            Write-Host "[PASS] Private SQL system files and default data/log storage validated"

        } finally { $command.Dispose() }
    } finally { $client.Dispose() }
}
function Start-PrivateInstance([bool]$AllowCreate) {
    $maximumAttempts = 4
    $accessRepairAttempted = $false
    for ($attempt = 1; $attempt -le $maximumAttempts; $attempt++) {
        try {
            Assert-PrivateStartupStorage
            if (-not (Test-PrivateInstance)) {
                if (-not $AllowCreate) { throw "Private instance disappeared; refusing to recreate a database during recovery." }
                Invoke-LocalDb @("create",$instance) | Out-Null
                # The failing runner reported a generic name after creation.
                # Never start or clean an alias; require exact registration.
                if (-not (Test-PrivateInstance)) { throw "Private LocalDB registration did not match the expected instance name." }
            }
            Invoke-LocalDb @("start",$instance) | Out-Null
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
                    if ($probe -eq 3) { throw }
                    Start-Sleep -Seconds (2 * $probe)
                }
            }
        } catch {
            Write-Warning "Private LocalDB readiness attempt ${attempt}/$maximumAttempts failed: $($_.Exception.Message)"
            Write-PrivateDiagnostics
            if ($attempt -eq $maximumAttempts) { throw }
            # Before any test database exists, restart only the registered,
            # exact private instance. No destructive recreation, no default
            # instance, and never restart or repeat a failed economic probe.
            if ($AllowCreate -and -not $databaseMayExist -and (Test-PrivateInstance)) {
                $stopped = $false
                try {
                    Invoke-LocalDb @("stop",$instance) | Out-Null
                    $stopped = $true
                } catch { Write-Warning "Private startup stop failed: $($_.Exception.Message)" }
                # A semantic create failure can still register the instance.
                # Repair once, only after the known access-denied signature
                # and a verified stop, then retry the same private instance.
                if ($stopped -and $privateJunctionAttempted -and -not $accessRepairAttempted -and
                    (Find-PrivateAccessFailure)) {
                    $accessRepairAttempted = $true
                    Set-PrivateSqlFileAccess $true
                }
            }
            Start-Sleep -Seconds ([int](3 * [Math]::Pow(2,$attempt-1)))
        }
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
    & $exe $Mode $token
    if ($LASTEXITCODE -ne 0) { throw "SQL integration mode $Mode failed ($LASTEXITCODE)." }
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

# Build and round-trip the private connection strings before touching LocalDB.
$readinessConnection = New-PrivateConnectionString "master" 5
$testConnection = New-PrivateConnectionString $db 30
$escapedTestConnection = [System.Security.SecurityElement]::Escape($testConnection)
Write-Host "[PASS] Isolated SQL connection string preflight (PowerShell $($PSVersionTable.PSVersion))"
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $diagnostics) | Out-Null
    Set-Content -LiteralPath $diagnostics -Value "Private LocalDB startup diagnostics" -Encoding UTF8
    Add-Content -LiteralPath $diagnostics -Value ("Executable: " + $localdb + "; PS=" + $PSVersionTable.PSVersion)
    $localDbVersion = @(& $localdb versions 2>&1)
    if ($LASTEXITCODE -ne 0) { throw "Unable to list installed LocalDB versions." }
    Add-Content -LiteralPath $diagnostics -Value ($localDbVersion | ForEach-Object { $_.ToString() })
    # Copy binaries only. Do not load World.exe.config or any real settings.
    Get-ChildItem -LiteralPath $world -Filter "*.dll" -File | Copy-Item -Destination $work
    Copy-Item -LiteralPath (Join-Path $root "Database/Migrations/20260720_TradeOperation.sql") -Destination (Join-Path $work "TradeOperation.sql")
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
        "NosGm.Data.dll","NosGm.Domain.dll","NosGm.Mapper.dll")
    $compilerArgs = @("/nologo","/target:exe","/platform:x64","/out:$exe",
        "/reference:System.Data.dll","/reference:System.Configuration.dll","/reference:System.Core.dll",
        "/reference:System.ComponentModel.DataAnnotations.dll")
    foreach ($name in $references) {
        $path = Join-Path $work $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing compiled dependency: $name" }
        $compilerArgs += "/reference:$path"
    }
    $compilerArgs += (Join-Path $root "tests/NosGM.TestKit/SqlIntegration/TradeSqlIntegration.cs")
    & $csc @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "SQL integration harness compilation failed." }

    Initialize-StorageProbe
    Test-PrivateAccessControls
    Initialize-PrivateStorage
    $instanceAttempted = $true
    Start-PrivateInstance $true
    $databaseMayExist = $true
    Invoke-Probe "run"
    # Restart the same instance; never recreate or retry a failed workload.
    Invoke-LocalDb @("stop",$instance) | Out-Null
    Start-PrivateInstance $false
    Invoke-Probe "verify"
    Write-Host "[PASS] SQL Server LocalDB integration and recovery"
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
                Write-Host "[PASS] Private storage released"
            }
        } catch {
            if ($null -eq $cleanupFailure) { $cleanupFailure = $_ }
            Write-Warning "Private storage cleanup failed: $($_.Exception.Message)"
        }
        try {
            if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
        } catch {
            if ($null -eq $cleanupFailure) { $cleanupFailure = $_ }
            Write-Warning "Private test directory cleanup failed: $($_.Exception.Message)"
        }
    }
    if ($null -ne $cleanupFailure -and $null -eq $primaryFailure) { throw $cleanupFailure }
}
