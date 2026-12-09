# Dot-sourced only by the parent build while it owns the checkout mutex.
# No shared obj directories, independent test mode, no runtime CPU cap.
function Test-KpcBuildOverlap([int]$Cpu, [double]$TotalGiB, [double]$FreeGiB) {
    return ($Cpu -ge 16 -and $TotalGiB -ge 24 -and $FreeGiB -ge 14)
}

function Get-KpcBuildOverlap {
    $cpu = [Environment]::ProcessorCount
    if ($env:KPC_BUILD_PARALLEL -eq 'off' -or $env:GITHUB_ACTIONS -eq 'true') {
        return @{ Enabled = $false; Description = 'sequential (override or CI)' }
    }
    try {
        $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
        $total = [double]$os.TotalVisibleMemorySize / 1MB # WMI returns KiB
        $free = [double]$os.FreePhysicalMemory / 1MB
        $enabled = Test-KpcBuildOverlap $cpu $total $free
        $mode = if ($enabled) { 'parallel (2 independent build graphs)' } else { 'sequential (resource guard)' }
        return @{ Enabled = $enabled; Description = ('{0}; CPU {1}; RAM {2:F1}/{3:F1} GiB available' -f $mode, $cpu, $free, $total) }
    } catch {
        return @{ Enabled = $false; Description = 'sequential (memory availability unknown)' }
    }
}

function Start-KpcApplicationPublish {
    param([Parameter(Mandatory=$true)][string]$Root,
          [Parameter(Mandatory=$true)][string]$Project,
          [Parameter(Mandatory=$true)][string]$Publish)
    $dotnet = Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $dotnet.Source
    $start.WorkingDirectory = $Root
    # Windows paths cannot contain a quote. Trim the trailing directory separator
    # so a closing command-line quote is never escaped by the final backslash.
    $target = $Publish.TrimEnd('\')
    $start.Arguments = 'publish "' + $Project + '" -c Release -r win-x64 --self-contained true -p:PublishAot=true --no-restore --tl:off -nr:false -o "' + $target + '"'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $start.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $start
    $stdout = $null
    $stderr = $null
    $started = $false
    try {
        if (-not $process.Start()) { throw 'Application publish process did not start.' }
        $started = $true
        # Retain the process handle, and drain both streams concurrently to avoid
        # a full stdout/stderr pipe stalling the compiler while regressions run.
        $null = $process.Handle
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        return @{ Process = $process; Stdout = $stdout; Stderr = $stderr }
    } catch {
        # Failed setup must not leave an unowned build graph running.
        try {
            if ($started) {
                # Start any missing pipe readers before waiting for the child.
                if ($null -eq $stdout) { $stdout = $process.StandardOutput.ReadToEndAsync() }
                if ($null -eq $stderr) { $stderr = $process.StandardError.ReadToEndAsync() }
                $process.WaitForExit()
            }
        } finally { $process.Dispose() }
        throw
    }
}

function Complete-KpcApplicationPublish {
    param([Parameter(Mandatory=$true)][hashtable]$Worker)
    $process = $Worker.Process
    try {
        if (-not $process.HasExited) {
            Write-Host 'Waiting for application Native AOT publish ...' -ForegroundColor Cyan
        }
        # Wait for the actual process before reading its exit code. Both pipe
        # readers have been active since launch. No log text crosses the output
        # pipeline: the caller receives exactly one numeric exit code.
        $process.WaitForExit()
        $exitCode = $process.ExitCode
        if ($null -eq $exitCode) { throw 'Application publish exit code unavailable.' }
        $output = $Worker.Stdout.GetAwaiter().GetResult()
        $errors = $Worker.Stderr.GetAwaiter().GetResult()
        Write-Host ''
        Write-Host 'Application Native AOT publish (buffered compiler output)' -ForegroundColor Cyan
        if (-not [string]::IsNullOrWhiteSpace($output)) { Write-Host $output.TrimEnd() }
        if (-not [string]::IsNullOrWhiteSpace($errors)) {
            $color = if ($exitCode -eq 0) { 'Yellow' } else { 'Red' }
            Write-Host $errors.TrimEnd() -ForegroundColor $color
        }
        # The join may be later than compiler exit; report the actual process
        # wall duration rather than counting time spent waiting for regressions.
        $elapsed = ($process.ExitTime - $process.StartTime).TotalSeconds
        $status = if ($exitCode -eq 0) { 'BUILT' } else { 'FAIL' }
        $color = if ($exitCode -eq 0) { 'Green' } else { 'Red' }
        Write-Host ('[{0}] Application Native AOT publish ({1:F1} s; exit {2})' -f $status, $elapsed, $exitCode) -ForegroundColor $color
        return [int]$exitCode
    } finally {
        $process.Dispose()
    }
}
