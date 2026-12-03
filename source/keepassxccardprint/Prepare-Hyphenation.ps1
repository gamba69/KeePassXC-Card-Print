param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$revision = '5684c0f51c0b81133db2efbe60a408b4155a3ff5'
$base = "https://raw.githubusercontent.com/hyphenation/tex-hyphen/$revision/hyph-utf8/tex/generic/hyph-utf8/patterns/"
$files = @{
 'txt/hyph-ru.pat.txt' = 'e110fb4be87a213fd045612e4bdb8ae9e1492cb7'
 'txt/hyph-ru.hyp.txt' = '5c32449ca1c9d00930a91399fb020447c774f4c5'
 'tex/hyph-ru.tex' = '207e39bc0834f2262bf131006149eedc8f992930'
 'txt/hyph-uk.pat.txt' = 'b476200658d182398021ec6e1c586e835bc3de0d'
 'tex/hyph-uk.tex' = '68b6f101e76702fa9289bec30cc45b53c3455af6'
 'txt/hyph-en-us.pat.txt' = 'f69e835d9dacea688fdc51956ea9243b9d042e51'
 'txt/hyph-en-us.hyp.txt' = 'b87163d4425b7b5b7e2d9f170e486131988706c4'
 'tex/hyph-en-us.tex' = 'bd9b757d89074e3e11b590311ce13ba6667544aa'
}
function Get-GitBlob([string]$Path) {
 $bytes = [IO.File]::ReadAllBytes($Path)
 $header = [Text.Encoding]::ASCII.GetBytes("blob $($bytes.Length)`0")
 $combined = New-Object byte[] ($header.Length + $bytes.Length)
 [Array]::Copy($header, 0, $combined, 0, $header.Length)
 [Array]::Copy($bytes, 0, $combined, $header.Length, $bytes.Length)
 $sha = [Security.Cryptography.SHA1]::Create()
 try { return ([BitConverter]::ToString($sha.ComputeHash($combined))).Replace('-', '').ToLowerInvariant() }
 finally { $sha.Dispose() }
}
# Reuse immutable verified files across the product and isolated test builds.
. (Join-Path $PSScriptRoot '../../tools/native-cache.ps1')
New-KpcDirectory $Destination
$pending = @()
foreach ($relative in @($files.Keys | Sort-Object)) {
 $target = Join-Path $Destination ([IO.Path]::GetFileName($relative))
 if (Test-Path -LiteralPath $target) {
  $item = Get-Item -LiteralPath $target -Force
  if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unsafe cached hyphenation file: $target" }
  if ((Get-GitBlob $target) -ceq $files[$relative]) { continue }
 }
 $pending += [pscustomobject]@{Relative=$relative; Target=$target}
}
if ($pending.Count -eq 0) { Write-Host '[CACHED] Bundled hyphenation'; return }
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
[Net.ServicePointManager]::DefaultConnectionLimit = [Math]::Max(4,[Net.ServicePointManager]::DefaultConnectionLimit)
for ($start=0; $start -lt $pending.Count; $start+=4) {
 $batch = @()
 try {
  for ($i=$start; $i -lt [Math]::Min($start+4,$pending.Count); $i++) {
   $entry = $pending[$i]
   $temp = $entry.Target + '.' + [Guid]::NewGuid().ToString('N') + '.download'
   $client = New-Object Net.WebClient
   $job = [pscustomobject]@{Entry=$entry; Temp=$temp; Client=$client; Task=$null}
   $batch += $job
   $job.Task = $client.DownloadFileTaskAsync([Uri]($base + $entry.Relative),$temp)
  }
  $tasks = [Threading.Tasks.Task[]]@($batch | ForEach-Object { $_.Task })
  if (-not [Threading.Tasks.Task]::WaitAll($tasks,120000)) { throw 'Hyphenation download timed out.' }
  foreach ($job in $batch) {
   if ((Get-GitBlob $job.Temp) -cne $files[$job.Entry.Relative]) { throw "Git blob checksum mismatch: $($job.Entry.Relative)" }
  }
  foreach ($job in $batch) {
   Move-Item -LiteralPath $job.Temp -Destination $job.Entry.Target -Force
   Write-Host "[DOWNLOADED] $($job.Entry.Relative)"
  }
 } finally {
  foreach ($job in $batch) {
   $job.Client.CancelAsync(); $job.Client.Dispose()
   if ($null -ne $job.Task -and -not $job.Task.IsCompleted) { try { [void]$job.Task.Wait(5000) } catch {} }
   if (Test-Path -LiteralPath $job.Temp) { Remove-Item -LiteralPath $job.Temp -Force }
  }
 }
}
