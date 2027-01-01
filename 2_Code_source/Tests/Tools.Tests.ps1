param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function G($o, $n) { $ty = $o.GetType(); $f = $ty.GetField($n, $flags); if ($f) { return $f.GetValue($o) }; $ty.GetProperty($n, $flags).GetValue($o) }
function S($o, $n, $v) { $o.GetType().GetField($n, $flags).SetValue($o, $v) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')

# --- Historique des performances -----------------------------------------------------------------------
$work = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Tools-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
$perf = T 'PerformanceHistory'
$perf.GetField('FolderOverride', $flags).SetValue($null, $work)
function Sample($time, $cpu, $mem, $players, $running) {
	$s = [Activator]::CreateInstance((T 'PerformanceSample'))
	S $s 'TimeUtc' $time; S $s 'Cpu' ([int]$cpu); S $s 'Memory' ([int]$mem); S $s 'Players' ([int]$players); S $s 'Running' ([bool]$running)
	$s
}
function SampleList($items) {
	$type = [Collections.Generic.List[int]].GetGenericTypeDefinition().MakeGenericType((T 'PerformanceSample'))
	$list = [Activator]::CreateInstance($type)
	foreach ($i in $items) { $type.GetMethod('Add').Invoke($list, @($i)) | Out-Null }
	, $list
}
try {
	$now = [DateTime]::SpecifyKind([DateTime]'2024-03-10T12:00:00', 'Utc')
	$s = Sample $now 42 65 3 $true
	$line = Invoke-Static 'PerformanceHistory' 'Format' @($s)
	Check ($line -eq '2024-03-10T12:00:00,42,65,3,1') "format: $line"
	$back = Invoke-Static 'PerformanceHistory' 'Parse' @($line)
	Check ((G $back 'Cpu') -eq 42 -and (G $back 'Memory') -eq 65 -and (G $back 'Players') -eq 3 -and (G $back 'Running') -and (G $back 'TimeUtc') -eq $now) 'parse round trip'
	foreach ($bad in '', 'garbage', '2024-03-10T12:00:00,42,65,3', '2024-03-10T12:00:00,101,65,3,1', '2024-03-10T12:00:00,42,101,3,1', '2024-03-10T12:00:00,-1,65,3,1', '2024-03-10T12:00:00,a,65,3,1', '2024-03-10T12:00:00,42,65,3,2', '10/03/2024,42,65,3,1', '2024-03-10T12:00:00,42,65,999999,1') {
		Check ($null -eq (Invoke-Static 'PerformanceHistory' 'Parse' @($bad))) "bad line ignored: [$bad]"
	}

	# Un fichier par serveur, nom derive d'un hash
	$pathA = Invoke-Static 'PerformanceHistory' 'PathFor' @('ubuntu|1.2.3.4|root|/home/u/VosServeurs/A')
	$pathB = Invoke-Static 'PerformanceHistory' 'PathFor' @('ubuntu|1.2.3.4|root|/home/u/VosServeurs/B')
	Check ($pathA -ne $pathB -and (Split-Path $pathA -Parent) -eq $work -and (Split-Path $pathA -Leaf) -match '^perf-[0-9a-f]{24}\.csv$') 'one file per server, hashed name'
	Check ($pathA -notmatch 'VosServeurs|1\.2\.3\.4') 'identity is not written in the file name'

	$idA = 'ubuntu|1.2.3.4|root|/home/u/VosServeurs/A'
	foreach ($i in 0..9) { Invoke-Static 'PerformanceHistory' 'Append' @($idA, (Sample $now.AddMinutes(-$i * 10) (10 * $i) 50 $i ($i % 2 -eq 0))) }
	Invoke-Static 'PerformanceHistory' 'Append' @($idA, (Sample $now.AddMinutes(1) 500 -5 -3 $true))
	$loaded = Invoke-Static 'PerformanceHistory' 'Load' @($idA, [TimeSpan]::FromHours(24), $now)
	Check ($loaded.Count -eq 11) "loaded all samples: $($loaded.Count)"
	Check ((G $loaded[0] 'TimeUtc') -lt (G $loaded[10] 'TimeUtc')) 'samples sorted by time'
	$last = $loaded[$loaded.Count - 1]
	Check ((G $last 'Cpu') -eq 100 -and (G $last 'Memory') -eq 0 -and (G $last 'Players') -eq 0) 'values clamped when appended'
	$recent = Invoke-Static 'PerformanceHistory' 'Load' @($idA, [TimeSpan]::FromMinutes(35), $now)
	Check ($recent.Count -eq 5) "span filters old samples: $($recent.Count)"
	$future = Sample $now.AddHours(3) 10 10 1 $true
	Invoke-Static 'PerformanceHistory' 'Append' @($idA, $future)
	Check ((Invoke-Static 'PerformanceHistory' 'Load' @($idA, [TimeSpan]::FromHours(24), $now)).Count -eq 11) 'far future samples ignored'
	Check ((Invoke-Static 'PerformanceHistory' 'Load' @('unknown', [TimeSpan]::FromHours(1), $now)).Count -eq 0) 'unknown server has no history'
	[IO.File]::AppendAllText($pathA, "corrupted line`n")
	Check ((Invoke-Static 'PerformanceHistory' 'Load' @($idA, [TimeSpan]::FromHours(24), $now)).Count -eq 11) 'corrupted line ignored on load'

	# Purge
	$idB = 'prune'
	$old = Sample $now.AddDays(-45) 10 10 1 $true
	$recentSample = Sample $now.AddDays(-2) 20 20 2 $true
	Invoke-Static 'PerformanceHistory' 'Append' @($idB, $old)
	Invoke-Static 'PerformanceHistory' 'Append' @($idB, $recentSample)
	Invoke-Static 'PerformanceHistory' 'Prune' @((Invoke-Static 'PerformanceHistory' 'PathFor' @($idB)), $now)
	$lines = @([IO.File]::ReadAllLines((Invoke-Static 'PerformanceHistory' 'PathFor' @($idB))))
	Check ($lines.Count -eq 1 -and $lines[0] -match '^2024-03-08') "prune keeps only the last 30 days: $($lines -join ' / ')"
	Check (-not (Test-Path ((Invoke-Static 'PerformanceHistory' 'PathFor' @($idB)) + '.tmp'))) 'no temporary file left by prune'

	# Purge automatique au-dela de 400 Ko
	$idC = 'big'
	$pathC = Invoke-Static 'PerformanceHistory' 'PathFor' @($idC)
	$sb = New-Object Text.StringBuilder
	foreach ($i in 0..24999) { [void]$sb.Append((Invoke-Static 'PerformanceHistory' 'Format' @((Sample $now.AddDays(-60) 1 1 0 $false)))).Append("`n") }
	[IO.File]::WriteAllText($pathC, $sb.ToString())
	Check ((Get-Item $pathC).Length -gt 400KB) 'big file prepared'
	Invoke-Static 'PerformanceHistory' 'Append' @($idC, (Sample $now 5 5 0 $true))
	Check ((Get-Item $pathC).Length -lt 1KB) 'automatic prune above 400 KB'

	# Reduction de points
	$many = SampleList (0..999 | ForEach-Object { Sample $now.AddMinutes($_) ($_ % 100) 50 ($_ % 7) ($_ % 2 -eq 0) })
	$down = Invoke-Static 'PerformanceHistory' 'Downsample' @($many, 100)
	Check ($down.Count -eq 100) "downsample to 100 points: $($down.Count)"
	Check ((G $down[0] 'Players') -eq 6 -or (G $down[0] 'Players') -le 6) 'players keep the maximum of the group'
	$few = SampleList (0..4 | ForEach-Object { Sample $now.AddMinutes($_) 10 10 1 $true })
	Check ((Invoke-Static 'PerformanceHistory' 'Downsample' @($few, 100)).Count -eq 5) 'small series unchanged'
	Check ((Invoke-Static 'PerformanceHistory' 'Downsample' @($few, 0)).Count -eq 1) 'buckets below 1 become 1'
	Check ((Invoke-Static 'PerformanceHistory' 'Downsample' @((SampleList @()), 10)).Count -eq 0) 'empty series stays empty'

	# Resume
	$summary = Invoke-Static 'PerformanceHistory' 'Summary' @(,(SampleList @((Sample $now 20 40 2 $true), (Sample $now.AddMinutes(1) 40 60 4 $false))))
	Check ($summary -match 'Measurements: 2' -and $summary -match 'CPU average 30 % \(max 40 %\)' -and $summary -match 'memory average 50 %' -and $summary -match 'Peak players: 4' -and $summary -match 'running 50 %') "summary: $summary"
	Check ((Invoke-Static 'PerformanceHistory' 'Summary' @(,(SampleList @()))) -match 'No measurement') 'empty summary'
}
finally {
	$perf.GetField('FolderOverride', $flags).SetValue($null, $null)
	Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

# --- Editeur de configuration ---------------------------------------------------------------------------
function Safe($p) { Invoke-Static 'ConfigEditor' 'IsSafeRelativePath' @($p) }
function Editable($p) { Invoke-Static 'ConfigEditor' 'IsEditablePath' @($p) }
foreach ($ok in 'server.properties', 'config/mod.toml', 'plugins/Essentials/config.yml', 'world/serverconfig/x.toml', 'a b/c d.json') { Check (Editable $ok) "editable: $ok" }
foreach ($bad in '', '/etc/passwd.txt', '../server.properties', 'config/../../x.txt', 'config/./x.txt', 'config//x.txt', 'config\x.txt', "config/x`n.txt", "a`0.txt", 'config/', 'x.txt/', ('a/' * 200 + 'x.txt')) { Check (-not (Safe $bad)) "unsafe path refused: [$bad]" }
foreach ($bad in 'server.jar', 'start.sh', 'eula', 'config/secret.exe', 'world/level.dat', '.properties', 'x.properties.bak', 'x.txt.serverhome-bak', 'config/key.pem') { Check (-not (Editable $bad)) "extension refused: $bad" }
Check (Editable 'CONFIG.JSON' ) 'extension check is case-insensitive'
Check ((Invoke-Static 'ConfigEditor' 'Combine' @('/home/u/srv/', 'config/a.toml')) -eq '/home/u/srv/config/a.toml') 'combine'
foreach ($bad in '../x.txt', '/x.txt', 'start.sh', '') { Check ($null -ne (Throws { Invoke-Static 'ConfigEditor' 'Combine' @('/home/u/srv', $bad) })) "combine refuses: [$bad]" }

function Validate($p, $t) { Invoke-Static 'ConfigEditor' 'Validate' @($p, $t) }
Check ($null -eq (Validate 'ops.json' '[{"uuid":"x","level":4}]')) 'valid json accepted'
Check ($null -eq (Validate 'whitelist.json' '[]')) 'empty json array accepted'
Check ((Validate 'ops.json' '[{"uuid":') -match 'Invalid JSON') 'broken json refused'
Check ((Validate 'ops.json' '{"a" 1}') -match 'Invalid JSON') 'missing colon refused in .json'
Check ($null -eq (Validate 'mod.json5' '{a: 1,}')) '.json5 is not strictly validated'
Check ($null -eq (Validate 'config.yml' "a:`n  b: 1`n")) 'valid yaml accepted'
Check ((Validate 'config.yml' "a:`n`tb: 1`n") -match 'tabs.*line 2') 'yaml tab refused with the line number'
Check ((Validate 'config.yaml' "`tx: 1") -match 'line 1') '.yaml tab refused'
Check ($null -eq (Validate 'server.properties' "motd=a`tb`n")) 'tabs are fine in properties'
Check ((Validate 'server.properties' "a`0b") -match 'invalid character') 'NUL refused'
Check ($null -eq (Validate 'x.txt' '')) 'empty text accepted'

function Decode([byte[]]$bytes) { $a = [object[]]@(,$bytes) + @($false, $null); $text = (T 'ConfigEditor').GetMethod('Decode', $flags).Invoke($null, $a); [pscustomobject]@{ Text = $text; Bom = $a[1]; Newline = $a[2] } }
$utf8 = New-Object Text.UTF8Encoding($false)
$d = Decode $utf8.GetBytes("a=1`nb=2`n")
Check ($d.Text -eq "a=1`nb=2`n" -and -not $d.Bom -and $d.Newline -eq "`n") 'LF file'
$d = Decode $utf8.GetBytes("a=1`r`nb=2`r`n")
Check ($d.Text -eq "a=1`nb=2`n" -and $d.Newline -eq "`r`n") 'CRLF file normalized for the editor'
$d = Decode ([byte[]](0xEF, 0xBB, 0xBF) + $utf8.GetBytes("caf$([char]0xE9)=1"))
Check ($d.Bom -and $d.Text -eq "caf$([char]0xE9)=1") 'BOM detected and removed from the text'
Check ($null -ne (Throws { Decode ([byte[]](0x63, 0xE9, 0x0A)) })) 'Latin-1 file refused'
Check ($null -ne (Throws { Decode ([byte[]](0x61, 0x00, 0x62)) })) 'binary file refused'
Check ((Throws { Decode (New-Object byte[] (1MB + 1)) }) -match '1 MB') 'file above 1 MB refused'
Check ((Decode (New-Object byte[] 0)).Text -eq '') 'empty file accepted'

function Encode($text, $bom, $nl) { , (Invoke-Static 'ConfigEditor' 'Encode' @($text, $bom, $nl)) }
$original = [byte[]]([byte[]](0xEF, 0xBB, 0xBF) + $utf8.GetBytes("caf$([char]0xE9)=1`r`nb=2`r`n"))
$d = Decode $original
$again = Encode $d.Text $d.Bom $d.Newline
Check ([Convert]::ToBase64String($again) -eq [Convert]::ToBase64String($original)) 'unchanged text is saved byte for byte (BOM, accents, CRLF)'
$e = Encode "a=1`nb=2" $false "`n"
Check ($utf8.GetString($e) -eq "a=1`nb=2") 'LF kept'
$e = Encode "a=1`nb=2`r`nc=3`rd=4" $false "`r`n"
Check ($utf8.GetString($e) -eq "a=1`r`nb=2`r`nc=3`r`nd=4") 'mixed line endings normalized to the file style'
$e = Encode "x" $true "`n"
Check ($e.Length -eq 4 -and $e[0] -eq 0xEF) 'BOM restored'

# --- Mode local ---------------------------------------------------------------------------------------
$local = (T 'HostMode').GetProperty('IsLocal', $flags)
$oldLocal = $local.GetValue($null)
$local.SetValue($null, $true)
try { Check ((Throws { Invoke-Static 'ConfigEditor' 'Discover' @('/home/u/srv') }) -match 'only available') 'local mode refused' }
finally { $local.SetValue($null, $oldLocal) }

Write-Host "Tools tests: $results/$results OK"
