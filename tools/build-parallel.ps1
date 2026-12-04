# Adaptive resource allocation and process lifetime for Windows PowerShell 5.1.
function Get-KpcBuildBudget([switch]$NativeOnly) {
    $logical = [Math]::Max(1, [Environment]::ProcessorCount)
    $physical = $logical
    $freeMiB = 0; $totalMiB = 0
    try {
        $cpu = @(Get-CimInstance Win32_Processor -ErrorAction Stop)
        $physical = [int](($cpu | Measure-Object NumberOfCores -Sum).Sum)
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $freeMiB = [int][Math]::Floor($os.FreePhysicalMemory / 1024)
        $totalMiB = [int][Math]::Floor($os.TotalVisibleMemorySize / 1024)
    } catch { Write-Warning 'Resource query failed; using conservative serial allocation.' }
    # Do not consume the OS reserve or assume installed RAM is available RAM.
    # AOT is more memory intensive than ordinary native compiler processes.
    $perThread = if ($NativeOnly) { 512 } else { 768 }
    $reserve = 2048
    $memoryCap = if ($freeMiB -gt 0) { [Math]::Max(1, [int][Math]::Floor(($freeMiB - $reserve) / $perThread)) } else { 1 }
    $threads = [Math]::Min($logical, $memoryCap)
    $manual = 0
    if (-not [string]::IsNullOrWhiteSpace($env:KPC_BUILD_THREADS)) {
        if (-not [int]::TryParse($env:KPC_BUILD_THREADS,[ref]$manual) -or $manual -lt 1) { throw 'KPC_BUILD_THREADS must be a positive integer.' }
        $threads = [Math]::Min($threads, $manual)
    }
    $overlap = -not $NativeOnly -and $threads -ge 3 -and $freeMiB -ge 8192
    $reason = if ($NativeOnly) { 'native-only: managed/AOT completed; RAM measured again' } elseif ($freeMiB -lt 8192) { 'sequential: less than 8192 MiB free for simultaneous AOT and native compilation' } elseif ($threads -lt 3) { 'sequential: fewer than 3 budgeted threads' } else { 'overlap: sufficient available RAM and CPU budget' }
    $manualText = if ($manual -gt 0) { [string]$manual } else { 'auto' }
    Write-Host "BUILD RESOURCES: CPU=$physical physical/$logical logical; RAM=$freeMiB/$totalMiB MiB free/total; budget=$threads; overlap=$overlap"
    Write-Host "[PLAN] CPU cap=$logical; RAM cap=$memoryCap ($reserve MiB reserve, $perThread MiB/thread); user cap=$manualText; $reason"
    return [pscustomobject]@{Threads=[int]$threads; Overlap=$overlap; FreeMiB=$freeMiB}
}

function New-KpcWorkerJob {
    # Kill-on-close includes grandchildren (cl, MSBuild, ninja, vcpkg, git).
    if (-not ('KpcBuild.WorkerJob' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace KpcBuild {
    public static class WorkerJob {
        [StructLayout(LayoutKind.Sequential)] struct Basic {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)] struct Io {
            public ulong ReadOperations, WriteOperations, OtherOperations;
            public ulong ReadBytes, WriteBytes, OtherBytes;
        }
        [StructLayout(LayoutKind.Sequential)] struct Extended {
            public Basic Limits;
            public Io Counters;
            public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetInformationJobObject(IntPtr job, int kind, ref Extended info, uint size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool CloseHandle(IntPtr handle);
        public static IntPtr Create() {
            IntPtr h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            Extended e = new Extended(); e.Limits.Flags = 0x2000; // KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(h, 9, ref e, (uint)Marshal.SizeOf(typeof(Extended)))) {
                int error = Marshal.GetLastWin32Error(); CloseHandle(h); throw new Win32Exception(error);
            }
            return h;
        }
        public static void Assign(IntPtr job, IntPtr process) {
            if (!AssignProcessToJobObject(job, process)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public static void Close(IntPtr h) { if (h != IntPtr.Zero) CloseHandle(h); }
    }
}
'@
    }
    return [KpcBuild.WorkerJob]::Create()
}

function Initialize-KpcBuildMonitor([string]$Cache, [string]$Work, [string[]]$Names) {
    $script:kpcLogDir = Join-Path (Join-Path $Cache 'logs') ([IO.Path]::GetFileName($Work))
    New-KpcDirectory $script:kpcLogDir
    $script:kpcStatus = [ordered]@{}
    foreach ($name in (@('nuget','managed','regression','native-aot') + $Names)) {
        $script:kpcStatus[$name] = [pscustomobject]@{Name=$name; State='QUEUED'; Detail=''; Started=$null; Seconds=0; Threads=0; ErrorLine=''}
    }
    $script:kpcQueue = New-Object 'System.Collections.Generic.Queue[string]'
    $script:kpcSlots = @()
    $script:kpcNativeConfig = $null
    $script:kpcDashboardTop = -1
    $script:kpcDashboardRows = 0
    $script:kpcInteractive = $false
    if ($env:GITHUB_ACTIONS -ne 'true' -and $env:KPC_BUILD_PLAIN -ne '1') {
        try { $script:kpcInteractive = -not [Console]::IsOutputRedirected -and [Console]::WindowWidth -ge 70 -and [Console]::WindowHeight -ge 16 } catch {}
    }
    Write-Host "BUILD LOGS: $script:kpcLogDir"
    if (-not $script:kpcInteractive) { Write-Host '[PLAN] Plain streaming console output.' }
}

function Set-KpcBuildState([string]$Name,[string]$State,[string]$Detail='') {
    $row = $script:kpcStatus[$Name]
    $row.State = $State; $row.Detail = $Detail
    if ($State -eq 'RUNNING') { $row.Started = [DateTime]::UtcNow }
    elseif ($null -ne $row.Started) { $row.Seconds = ([DateTime]::UtcNow - $row.Started).TotalSeconds; $row.Started = $null }
}

function Start-KpcLoggedProcess($Config,[string]$Name,[int]$Threads,[string]$ScriptName,$Payload,$Workers,[IntPtr]$Job,[int]$Slot=-1) {
    $path = Join-Path $Config.Work ($Name + '.json')
    [IO.File]::WriteAllText($path,(ConvertTo-Json -InputObject $Payload -Depth 8),[Text.UTF8Encoding]::new($false))
    $outLog = Join-Path $script:kpcLogDir ($Name + '.out.log')
    $errLog = Join-Path $script:kpcLogDir ($Name + '.err.log')
    $scriptPath = Join-Path $Config.Root ('tools\' + $ScriptName)
    $command = "& '" + $scriptPath.Replace("'","''") + "' -ConfigPath '" + $path.Replace("'","''") + "'"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $proc = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList @('-NoProfile','-NonInteractive','-OutputFormat','Text','-ExecutionPolicy','Bypass','-EncodedCommand',$encoded) -RedirectStandardOutput $outLog -RedirectStandardError $errLog -PassThru -WindowStyle Hidden
    $worker = [pscustomobject]@{Process=$proc; Path=$path; Name=$Name; Slot=$Slot; Done=$false; Native=($Slot -ge 0); Readers=@(); Logs=@($outLog,$errLog)}
    $Workers.Add($worker)
    try {
        [KpcBuild.WorkerJob]::Assign($Job,$proc.Handle)
        [IO.File]::WriteAllText(($path+'.go'),'go')
        $script:kpcStatus[$Name].Threads = $Threads
        Set-KpcBuildState $Name 'RUNNING' 'Starting process'
        if (-not $script:kpcInteractive) {
            $allocation = if ($Threads -gt 0) { "$Threads thread budget" } else { 'tool default parallelism' }
            Write-Host "[START][$Name] $allocation"
        }
    } catch {
        if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
        throw
    }
    return $worker
}

function Start-KpcNextNative($Workers,[IntPtr]$Job,[int]$Slot) {
    if ($script:kpcQueue.Count -eq 0) { return }
    $name = $script:kpcQueue.Dequeue(); $config = $script:kpcNativeConfig
    $share = [int]$script:kpcSlots[$Slot]
    $payload = @{Root=$config.Root; Cache=$config.Cache; Work=$config.Work; ToolchainKey=$config.ToolchainKey; VsInstall=$config.VsInstall; VcVars=$config.VcVars; Names=@($name); Threads=$share}
    [void](Start-KpcLoggedProcess $config $name $share 'native-worker.ps1' $payload $Workers $Job $Slot)
}

function Start-KpcNativeWorkers($Config,[string[]]$Names,[int]$Threads,$Workers,[IntPtr]$Job) {
    if ($Names.Count -eq 0) { return }
    $script:kpcNativeConfig = $Config
    foreach ($name in $Names) { $script:kpcQueue.Enqueue($name) }
    # Reserve at least one thread per lane; two lanes are useful even with 3
    # threads. Keep large SRT compilation on the first (largest) allocation.
    $lanes = [Math]::Min($Names.Count, [Math]::Min(3, [Math]::Max(1, [int][Math]::Ceiling($Threads / 2.0))))
    $script:kpcSlots = @(for ($i=0; $i -lt $lanes; $i++) {
        $share = [int][Math]::Floor($Threads / $lanes)
        if ($i -lt ($Threads % $lanes)) { $share++ }; $share
    })
    Write-Host "[PLAN] Native components=$($Names.Count); lanes=$lanes; thread allocations=$($script:kpcSlots -join '+'); queue=$($Names -join ', ')"
    for ($i=0; $i -lt $lanes; $i++) { Start-KpcNextNative $Workers $Job $i }
}

# Display filtering only. Raw stdout/stderr files are never rewritten.
function Get-KpcVisibleLogLine([string]$Line) {
    $trimmed = $Line.Trim()
    if ([string]::IsNullOrWhiteSpace($trimmed) -or $trimmed -ceq '#< CLIXML') { return }
    # A nested Windows PowerShell process can emit a progress-only CLIXML
    # document even when its parent uses text output. Never hide errors or
    # unrecognized/malformed XML, including documents with mixed streams.
    if ($trimmed.StartsWith('<Objs ') -and $trimmed.Length -le 1048576 -and $trimmed -notmatch '<!DOCTYPE') {
        try {
            $doc = [System.Xml.XmlDocument]::new()
            $doc.XmlResolver = $null
            $doc.LoadXml($trimmed)
            if ($doc.DocumentElement.LocalName -ceq 'Objs' -and
                $doc.DocumentElement.NamespaceURI -ceq 'http://schemas.microsoft.com/powershell/2004/04') {
                $records = @($doc.DocumentElement.ChildNodes | Where-Object { $_.NodeType -eq [System.Xml.XmlNodeType]::Element })
                if ($records.Count -gt 0 -and @($records | Where-Object { $_.GetAttribute('S') -ine 'progress' }).Count -eq 0) { return }
            }
        } catch {} # Preserve the original diagnostic if parsing fails.
    }
    return [regex]::Replace($Line.TrimEnd(),'\x1B\[[0-?]*[ -/]*[@-~]|[\x00-\x08\x0B\x0C\x0E-\x1F]','')
}

function Get-KpcBuildLogTail([string]$Path) {
    # Without -Encoding, Windows PowerShell 5.1 decodes BOM-less UTF-8 as ANSI.
    foreach ($line in (Get-Content -LiteralPath $Path -Encoding UTF8 -Tail 35)) {
        $visible = Get-KpcVisibleLogLine $line
        if (-not [string]::IsNullOrWhiteSpace($visible)) { $visible }
    }
}

function Assert-KpcBuildLogDisplay {
    # Build a Unicode fixture without requiring a BOM in this ASCII script.
    $message = 'error CS1061: ' + [string][char]0x041E + [string][char]0x0448 + [string][char]0x0438 + [string][char]0x0431 + [string][char]0x043A + [string][char]0x0430
    $progress = '<Objs Version="1.1.0.1" xmlns="http://schemas.microsoft.com/powershell/2004/04"><Obj S="progress"><MS><I64 N="SourceId">1</I64></MS></Obj></Objs>'
    $mixed = $progress.Replace('</Objs>','<S S="Error">compiler failure</S></Objs>')
    $temp = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllLines($temp,[string[]]@($message,'#< CLIXML',$progress,$mixed),[Text.UTF8Encoding]::new($false))
        $lines = @(Get-KpcBuildLogTail $temp)
        if ($lines.Count -ne 2 -or $lines[0] -cne $message -or $lines[1] -cne $mixed -or
            (Get-KpcVisibleLogLine $message) -cne $message) {
            throw 'Build log display regression: UTF-8 or diagnostic filtering failed.'
        }
    } finally { Remove-Item -LiteralPath $temp -Force }
    Write-Host '[PASS] UTF-8 build log display and progress filtering.' -ForegroundColor Green
}

function Read-KpcWorkerLogs($Worker,[switch]$Final) {
    # Readers are kept open with sharing enabled. Only newly appended text is
    # consumed; partial lines are retained until completed, including at EOF.
    if ($Worker.Readers.Count -eq 0) {
        $Worker.Readers = @(foreach ($path in $Worker.Logs) {
            [pscustomobject]@{Path=$path; Reader=$null; Pending=''}
        })
    }
    for ($i=0; $i -lt $Worker.Readers.Count; $i++) {
        $entry = $Worker.Readers[$i]
        if ($null -eq $entry.Reader) {
            if (-not (Test-Path -LiteralPath $entry.Path -PathType Leaf)) { continue }
            try {
                $stream = [IO.File]::Open($entry.Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                $entry.Reader = [IO.StreamReader]::new($stream,[Text.Encoding]::UTF8,$true)
            } catch [IO.IOException] { continue }
        }
        $chunk = $entry.Reader.ReadToEnd()
        $parts = @([regex]::Split(($entry.Pending + $chunk),'\r\n|\n|\r'))
        $entry.Pending = $parts[-1]
        $limit = $parts.Count - 1
        if ($Final -and $entry.Pending.Length -gt 0) { $limit++; $entry.Pending = '' }
        for ($j=0; $j -lt $limit; $j++) {
            $safe = Get-KpcVisibleLogLine $parts[$j]
            if ([string]::IsNullOrWhiteSpace($safe)) { continue }
            $row = $script:kpcStatus[$Worker.Name]
            $row.Detail = $safe.Trim()
            if ($safe -match '(?i)(?:\[FAIL\]|\berror\s+(?:[A-Z]+\d+|:)|fatal error|CMake Error)' -and -not $row.ErrorLine) { $row.ErrorLine = $safe.Trim() }
            if (-not $script:kpcInteractive) {
                $prefix = if ($i -eq 1) { 'stderr' } else { 'stdout' }
                Write-Host "[$($Worker.Name)][$prefix] $safe"
            }
        }
    }
}

function Close-KpcLogReaders($Worker) {
    foreach ($entry in $Worker.Readers) { if ($null -ne $entry.Reader) { $entry.Reader.Dispose(); $entry.Reader = $null } }
}

function Show-KpcDashboard {
    if (-not $script:kpcInteractive) { return }
    try {
        $width = [Math]::Min(160,[Console]::WindowWidth - 1)
        if ($width -lt 60 -or [Console]::WindowHeight -lt 16) { throw 'Console too small.' }
        $rows = @('BUILD PROGRESS  |  last reported operation  |  full logs in .build-cache/logs', ('{0,-15} {1,-9} {2,8} {3,4}  {4}' -f 'Component','Status','Elapsed','CPU','Last output'))
        foreach ($r in $script:kpcStatus.Values) {
            $seconds = if ($null -ne $r.Started) { ([DateTime]::UtcNow - $r.Started).TotalSeconds } else { $r.Seconds }
            $elapsed = if ($seconds -gt 0) { [TimeSpan]::FromSeconds($seconds).ToString('hh\:mm\:ss') } else { '--:--:--' }
            $detail = if ($r.ErrorLine -and $r.State -eq 'RUNNING') { $r.ErrorLine } else { $r.Detail }
            $rows += ('{0,-15} {1,-9} {2,8} {3,4}  {4}' -f $r.Name,$r.State,$elapsed,$(if ($r.Threads -gt 0) { $r.Threads } else { '-' }),$detail)
        }
        if ($script:kpcDashboardTop -lt 0) {
            # Allocate the block once, letting the console scroll before saving
            # the actual cursor position. Keep one blank row below the table.
            for ($i=0; $i -lt $rows.Count; $i++) { [Console]::WriteLine('') }
            $script:kpcDashboardTop = [Console]::CursorTop - $rows.Count
            $script:kpcDashboardRows = $rows.Count
        }
        if ($script:kpcDashboardTop -lt 0 -or $script:kpcDashboardTop + $rows.Count -ge [Console]::BufferHeight) { throw 'Console position changed.' }
        [Console]::SetCursorPosition(0,$script:kpcDashboardTop)
        foreach ($line in $rows) {
            $visible = $line.Replace("`t",' ')
            if ($visible.Length -gt $width) { $visible = $visible.Substring(0,$width) }
            [Console]::WriteLine($visible.PadRight($width))
        }
    } catch {
        $script:kpcInteractive = $false
        $script:kpcDashboardTop = -1
        Write-Host '[PLAN] Console dashboard unavailable; switching to plain streaming output.'
    }
}

function End-KpcDashboard {
    if ($script:kpcInteractive -and $script:kpcDashboardTop -ge 0) {
        try { [Console]::SetCursorPosition(0,$script:kpcDashboardTop + $script:kpcDashboardRows) } catch {}
    }
    $script:kpcDashboardTop = -1
}

function Update-KpcBuildWorkers($Workers,[IntPtr]$Job) {
    # Snapshot because a completed native slot can enqueue a new process.
    foreach ($worker in @($Workers.ToArray())) {
        if ($worker.Done) { continue }
        Read-KpcWorkerLogs $worker
        if (-not $worker.Process.HasExited) { continue }
        $worker.Process.WaitForExit()
        Read-KpcWorkerLogs $worker -Final
        Close-KpcLogReaders $worker
        $exitCode = $worker.Process.ExitCode
        if ($exitCode -ne 0 -or ($worker.Native -and -not (Test-Path -LiteralPath ($worker.Path+'.result') -PathType Leaf))) {
            Set-KpcBuildState $worker.Name 'FAILED' "Exit code $exitCode"
            Show-KpcDashboard; End-KpcDashboard
            foreach ($log in $worker.Logs) {
                Write-Host "--- $log ---"
                if (Test-Path -LiteralPath $log) {
                    foreach ($line in (Get-KpcBuildLogTail $log)) {
                        if ($line -match '(?i)(?:\[FAIL\]|\berror\s+(?:[A-Z]+\d+|:)|fatal error|CMake Error)') {
                            Write-Host $line -ForegroundColor Red
                        } else { Write-Host $line }
                    }
                }
            }
            throw "Build component $($worker.Name) failed (exit $exitCode). Logs: $script:kpcLogDir"
        }
        if ($worker.Native) {
            $rows = Get-Content -LiteralPath ($worker.Path+'.result') -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($row in $rows) { $script:kpcTimings.Add($row) }
        }
        $worker.Done = $true
        Set-KpcBuildState $worker.Name 'DONE' 'Completed successfully'
        if (-not $script:kpcInteractive) { Write-Host "[DONE][$($worker.Name)]" }
        if ($worker.Native) { Start-KpcNextNative $Workers $Job $worker.Slot }
    }
}

function Invoke-KpcManagedCommand($Config,[string]$Name,[string]$Executable,[string[]]$Arguments,[int]$Threads,$Workers,[IntPtr]$Job) {
    $payload = @{Executable=$Executable; Arguments=$Arguments; Root=$Config.Root}
    $worker = Start-KpcLoggedProcess $Config $Name $Threads 'managed-build-worker.ps1' $payload $Workers $Job
    try {
        while (-not $worker.Done) {
            Update-KpcBuildWorkers $Workers $Job
            Show-KpcDashboard
            if (-not $worker.Done) { Start-Sleep -Milliseconds 500 }
        }
    } finally { End-KpcDashboard }
    $global:LASTEXITCODE = 0
}

function Wait-KpcNativeWorkers($Workers,[IntPtr]$Job) {
    try {
        while (@($Workers.ToArray() | Where-Object { -not $_.Done }).Count -gt 0) {
            Update-KpcBuildWorkers $Workers $Job
            Show-KpcDashboard
            if (@($Workers.ToArray() | Where-Object { -not $_.Done }).Count -gt 0) { Start-Sleep -Milliseconds 500 }
        }
    } finally { End-KpcDashboard }
}

function Close-KpcNativeWorkers($Workers,[IntPtr]$Job) {
    End-KpcDashboard
    if ($Job -ne [IntPtr]::Zero) { [KpcBuild.WorkerJob]::Close($Job) }
    $shutdownFailed = $false
    foreach ($worker in $Workers) {
        try {
            if (-not $worker.Process.WaitForExit(15000)) { $shutdownFailed = $true }
        } finally { Close-KpcLogReaders $worker; $worker.Process.Dispose() }
    }
    if ($shutdownFailed) { throw 'One or more build workers did not terminate.' }
}
