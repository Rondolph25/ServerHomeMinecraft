param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function G($o, $n) { $ty = $o.GetType(); $f = $ty.GetField($n, $flags); if ($f) { return $f.GetValue($o) }; $ty.GetProperty($n, $flags).GetValue($o) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')

# --- Ressource et analyseurs --------------------------------------------------------------------------
Check ($null -ne $assembly.GetManifestResourceStream('ServerHome.BackupRestore.sh')) 'embedded restore script'
foreach ($ok in 'auto-20240101-120000.tar.gz', 'manual-20240101-120000.tar.gz', 'pre-restore-20240101-120000.tar.gz') { Check (Invoke-Static 'BackupRestore' 'IsValidName' @($ok)) "valid name: $ok" }
foreach ($bad in '', 'x.tar.gz', '../manual-20240101-120000.tar.gz', 'manual-20240101-120000.tar.gz/x', 'manual-2024-120000.tar.gz', 'auto-20240101-120000.tar.gz ', "auto-20240101-120000.tar.gz`n", 'other-20240101-120000.tar.gz', $null) {
	Check (-not (Invoke-Static 'BackupRestore' 'IsValidName' @($bad))) "invalid name: [$bad]"
}
$list = Invoke-Static 'BackupRestore' 'ParseList' @("1700000000 2048 auto-20240101-120000.tar.gz`r`nbad line`n1700000100 10 ../evil.tar.gz`n1700000200 5 manual-20240102-010203.tar.gz`n")
Check ($list.Count -eq 2) 'list keeps only valid lines'
Check ((G $list[0] 'Kind') -eq 'auto' -and (G $list[0] 'Size') -eq 2048 -and (G $list[1] 'Kind') -eq 'manual') 'list fields parsed'
$r = Invoke-Static 'BackupRestore' 'ParseResult' @("OK manual-20240101-120000.tar.gz pre-restore-20240102-000000.tar.gz 2`n")
Check ((G $r 'Name') -eq 'manual-20240101-120000.tar.gz' -and (G $r 'Safety') -eq 'pre-restore-20240102-000000.tar.gz' -and (G $r 'Worlds') -eq 2) 'result parsed'
foreach ($bad in 'FAIL', 'OK a b c', 'OK manual-20240101-120000.tar.gz ../x.tar.gz 1', '', "OK manual-20240101-120000.tar.gz pre-restore-20240102-000000.tar.gz -1") {
	Check ($null -ne (Throws { Invoke-Static 'BackupRestore' 'ParseResult' @($bad) })) "bad result refused: [$bad]"
}

# --- Mode local ---------------------------------------------------------------------------------------
$local = (T 'HostMode').GetProperty('IsLocal', $flags)
$oldLocal = $local.GetValue($null)
$local.SetValue($null, $true)
try {
	$service = [Activator]::CreateInstance((T 'BackupRestore'), $flags, $null, @('/home/u/VosServeurs/s', 's'), $null)
	Check ((Throws { $service.GetType().GetMethod('List', $flags).Invoke($service, @()) }) -match 'only available') 'local mode refused'
	Check ((Throws { $service.GetType().GetMethod('Restore', $flags).Invoke($service, @('bad')) }) -match 'Invalid backup name') 'bad name refused before any connection'
}
finally { $local.SetValue($null, $oldLocal) }

# --- Script bash reel (Git Bash, faux tmux/pgrep/flock) ------------------------------------------------
$bash = 'C:\Program Files\Git\bin\bash.exe'
$python = $null
foreach ($candidate in (@(Get-Command python, python3 -All -ErrorAction SilentlyContinue) + @(if ($env:SERVERHOME_PYTHON) { Get-Command $env:SERVERHOME_PYTHON -ErrorAction SilentlyContinue }))) {
	if ($candidate.Source -like '*\WindowsApps\*') { continue }
	& $candidate.Source -c 'import tarfile' 2>$null | Out-Null
	if ($LASTEXITCODE -eq 0) { $python = $candidate; break }
}
if (-not (Test-Path $bash)) {
	Write-Host "Restore tests: $results/$results OK (bash script not executed: Git Bash missing)"
	return
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Restore-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
function Unix($p) { $full = [IO.Path]::GetFullPath($p); '/' + $full.Substring(0, 1).ToLowerInvariant() + $full.Substring(2).Replace('\', '/') }
function WriteLf($path, $text) { [IO.File]::WriteAllText($path, ($text -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding($false))) }
function SQ($s) { "'" + ([string]$s).Replace("'", "'\''") + "'" }
function RunBash($script, [string[]]$arguments) {
	$wrapper = Join-Path $work ('run-' + [Guid]::NewGuid().ToString('N') + '.sh')
	$body = "export PATH=$(SQ (Unix $fake)):`$PATH`nexport HOME=$(SQ (Unix $home1))`nexport FAKE_SESSION=$(SQ (Unix (Join-Path $work 'session')))`nexec bash $(SQ (Unix $script))" + (($arguments | ForEach-Object { ' ' + (SQ $_) }) -join '')
	WriteLf $wrapper $body
	$info = New-Object Diagnostics.ProcessStartInfo $bash, (Unix $wrapper)
	$info.UseShellExecute = $false; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true; $info.CreateNoWindow = $true
	$process = [Diagnostics.Process]::Start($info)
	$out = $process.StandardOutput.ReadToEnd(); $err = $process.StandardError.ReadToEnd()
	$process.WaitForExit()
	[pscustomobject]@{ Out = $out.Replace("`r", ''); Err = $err.Replace("`r", ''); Exit = $process.ExitCode }
}
function Text($path) { [IO.File]::ReadAllText($path).Replace("`r", '').Trim() }
try {
	$fake = Join-Path $work 'fake'
	[IO.Directory]::CreateDirectory($fake) | Out-Null
	WriteLf (Join-Path $fake 'tmux') "#!/bin/bash`ncase `"`$1`" in has-session) [ -f `"`$FAKE_SESSION`" ];; esac`n"
	WriteLf (Join-Path $fake 'pgrep') "#!/bin/bash`nexit 1`n"
	WriteLf (Join-Path $fake 'flock') "#!/bin/bash`nexit 0`n"
	$home1 = Join-Path $work 'home'
	$server = Join-Path $home1 'VosServeurs\srv'
	$encoded = Invoke-Static 'ServerRegistry' 'EncodeName' @('srv')
	$store = Join-Path $home1 ('ServerHomeData\backups\' + $encoded)
	[IO.Directory]::CreateDirectory($store) | Out-Null
	$service = [Activator]::CreateInstance((T 'BackupRestore'), $flags, $null, @((Unix $server), 'srv'), $null)
	$script = Join-Path $work 'restore.sh'
	WriteLf $script (G $service 'Script')
	function Reset-Server {
		if (Test-Path $server) { Remove-Item $server -Recurse -Force }
		foreach ($d in 'world\region', 'world_nether\DIM-1', 'plugins') { [IO.Directory]::CreateDirectory((Join-Path $server $d)) | Out-Null }
		WriteLf (Join-Path $server 'world\level.dat') 'CURRENT'
		WriteLf (Join-Path $server 'world\region\r.0.0.mca') 'CURRENT-CHUNK'
		WriteLf (Join-Path $server 'world\stale.dat') 'STALE'
		WriteLf (Join-Path $server 'world_nether\DIM-1\x.mca') 'CURRENT-NETHER'
		WriteLf (Join-Path $server 'server.properties') 'motd=current'
		WriteLf (Join-Path $server 'extra.txt') 'EXTRA'
		if (Test-Path (Join-Path $work 'session')) { Remove-Item (Join-Path $work 'session') }
	}
	function Make-Good-Backup($name) {
		$src = Join-Path $work 'src'
		if (Test-Path $src) { Remove-Item $src -Recurse -Force }
		foreach ($d in 'world\region', 'world_nether\DIM-1') { [IO.Directory]::CreateDirectory((Join-Path $src $d)) | Out-Null }
		WriteLf (Join-Path $src 'world\level.dat') 'BACKUP'
		WriteLf (Join-Path $src 'world\region\r.0.0.mca') 'BACKUP-CHUNK'
		WriteLf (Join-Path $src 'world_nether\DIM-1\x.mca') 'BACKUP-NETHER'
		WriteLf (Join-Path $src 'server.properties') 'motd=backup'
		$r = RunBash (Join-Path $work 'mk.sh') @()
		$mk = "cd $(SQ (Unix $src)) && tar -czf $(SQ (Unix (Join-Path $store $name))) ."
		WriteLf (Join-Path $work 'mk.sh') $mk
		$r = RunBash (Join-Path $work 'mk.sh') @()
		Assert ($r.Exit -eq 0) "backup created: $($r.Err)"
	}
	function Make-Crafted($name, $code) {
		$py = Join-Path $work 'craft.py'
		WriteLf $py ("import tarfile, io, sys`nt = tarfile.open(sys.argv[1], 'w:gz')`n" + $code + "`nt.close()`n")
		& $python.Source $py (Join-Path $store $name)
		Assert ($LASTEXITCODE -eq 0) 'crafted archive'
	}
	$good = 'manual-20240101-120000.tar.gz'

	# Liste
	Make-Good-Backup $good
	$r = RunBash $script @('list')
	Check ($r.Exit -eq 0 -and $r.Out -match [regex]::Escape($good)) "list shows the backup: $($r.Out)$($r.Err)"
	[IO.File]::WriteAllText((Join-Path $store '.partial.tar.gz'), 'x')
	$r = RunBash $script @('list')
	Check ($r.Out -notmatch 'partial') 'hidden partial files are not listed'

	# Restauration normale
	Reset-Server
	$r = RunBash $script @('restore', $good)
	Check ($r.Exit -eq 0 -and $r.Out -match '^OK manual-20240101-120000\.tar\.gz pre-restore-\d{8}-\d{6}\.tar\.gz 1') "restore succeeds: $($r.Out)$($r.Err)"
	Check ((Text (Join-Path $server 'world\level.dat')) -eq 'BACKUP') 'world replaced by the backup'
	Check (-not (Test-Path (Join-Path $server 'world\stale.dat'))) 'stale world file removed'
	Check ((Text (Join-Path $server 'world_nether\DIM-1\x.mca')) -eq 'BACKUP-NETHER') 'nether replaced'
	Check ((Text (Join-Path $server 'server.properties')) -eq 'motd=backup') 'configuration restored'
	Check ((Text (Join-Path $server 'extra.txt')) -eq 'EXTRA') 'files absent from the backup are kept'
	$safety = @(Get-ChildItem $store -Filter 'pre-restore-*.tar.gz')
	Check ($safety.Count -eq 1) 'a safety copy was made'
	$r2 = RunBash (Join-Path $work 'mk.sh') @()
	WriteLf (Join-Path $work 'ls.sh') "tar -tzf $(SQ (Unix $safety[0].FullName))"
	$r = RunBash (Join-Path $work 'ls.sh') @()
	Check ($r.Out -match 'stale\.dat' -and $r.Out -match 'extra\.txt') 'the safety copy holds the previous state'

	# Serveur en marche
	Reset-Server
	[IO.File]::WriteAllText((Join-Path $work 'session'), 'x')
	$r = RunBash $script @('restore', $good)
	Check ($r.Exit -ne 0 -and $r.Err -match 'Stop the server') "refused while the server runs: $($r.Err)"
	Check ((Text (Join-Path $server 'world\level.dat')) -eq 'CURRENT') 'nothing changed while the server runs'
	Remove-Item (Join-Path $work 'session')

	# Noms refuses
	foreach ($bad in '../manual-20240101-120000.tar.gz', 'manual-1.tar.gz', 'manual-20240101-120000.tar.gz; id', '', 'missing-20240101-120000.tar.gz') {
		$r = RunBash $script @('restore', $bad)
		Check ($r.Exit -ne 0) "name refused: [$bad]"
	}
	$r = RunBash $script @('restore', 'manual-20240101-999999.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'not found') 'unknown backup refused'

	if (-not $python) { Write-Host 'Restore tests: python not found, crafted-archive cases skipped' }
	if ($python) {
	# Archives dangereuses
	Make-Crafted 'manual-20240102-000000.tar.gz' "i = tarfile.TarInfo('../evil.txt'); d = b'x'; i.size = len(d); t.addfile(i, io.BytesIO(d))"
	Reset-Server
	$r = RunBash $script @('restore', 'manual-20240102-000000.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'unsafe paths') "path traversal refused: $($r.Err)"
	Check (-not (Test-Path (Join-Path $home1 'VosServeurs\evil.txt'))) 'nothing written outside the server folder'
	Make-Crafted 'manual-20240103-000000.tar.gz' "i = tarfile.TarInfo('ok.txt'); d = b'x'; i.size = len(d); t.addfile(i, io.BytesIO(d))`ni = tarfile.TarInfo('link'); i.type = tarfile.SYMTYPE; i.linkname = '/etc'; t.addfile(i)"
	$r = RunBash $script @('restore', 'manual-20240103-000000.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'unsafe links') "absolute symlink refused: $($r.Err)"
	Make-Crafted 'manual-20240104-000000.tar.gz' "i = tarfile.TarInfo('link'); i.type = tarfile.SYMTYPE; i.linkname = '../../x'; t.addfile(i)"
	$r = RunBash $script @('restore', 'manual-20240104-000000.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'unsafe links') 'relative escaping symlink refused'
	Make-Crafted 'manual-20240105-000000.tar.gz' "i = tarfile.TarInfo('/abs.txt'); d = b'x'; i.size = len(d); t.addfile(i, io.BytesIO(d))"
	$r = RunBash $script @('restore', 'manual-20240105-000000.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'unsafe paths') 'absolute path refused'
	[IO.File]::WriteAllBytes((Join-Path $store 'manual-20240106-000000.tar.gz'), [byte[]](1..200))
	$r = RunBash $script @('restore', 'manual-20240106-000000.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'damaged') 'corrupt archive refused'
	Check ((Text (Join-Path $server 'world\level.dat')) -eq 'CURRENT') 'dangerous archives never touched the server'
	Check (@(Get-ChildItem $store -Filter 'pre-restore-*.tar.gz').Count -eq 1) 'no safety copy for refused archives'

	# Echec d'extraction : retour automatique a l'etat precedent
	Make-Crafted 'manual-20240107-000000.tar.gz' ("i = tarfile.TarInfo('server.properties'); d = b'motd=broken'; i.size = len(d); t.addfile(i, io.BytesIO(d))`n" + "i = tarfile.TarInfo('world/level.dat'); d = b'BROKEN'; i.size = len(d); t.addfile(i, io.BytesIO(d))`n" + "i = tarfile.TarInfo('blocked/file.txt'); d = b'x'; i.size = len(d); t.addfile(i, io.BytesIO(d))")
	Reset-Server
	WriteLf (Join-Path $server 'blocked') 'I am a file'
	$r = RunBash $script @('restore', 'manual-20240107-000000.tar.gz')
	Check ($r.Exit -ne 0 -and $r.Err -match 'put back') "failed restore is rolled back: $($r.Err)"
	Check ((Text (Join-Path $server 'server.properties')) -eq 'motd=current') 'configuration rolled back'
	Check ((Text (Join-Path $server 'world\level.dat')) -eq 'CURRENT' -and (Test-Path (Join-Path $server 'world\stale.dat'))) 'world rolled back'
	Check ((Text (Join-Path $server 'blocked')) -eq 'I am a file') 'other files unchanged after rollback'

	}
	# Seules les 3 dernieres copies de securite sont conservees
	foreach ($i in 1..4) { Start-Sleep -Milliseconds 1100; Reset-Server; $r = RunBash $script @('restore', $good); Check ($r.Exit -eq 0) "restore $i" }
	Check (@(Get-ChildItem $store -Filter 'pre-restore-*.tar.gz').Count -le 3) 'only the last 3 safety copies are kept'
	$r = RunBash $script @('explode')
	Check ($r.Exit -ne 0) 'unknown operation refused'
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Restore tests: $results/$results OK"
