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

function New-Task($minutes, $days, $action, [int[]]$warnings = @(), $command = '', $enabled = $true) {
	$task = [Activator]::CreateInstance((T 'ScheduledTask'))
	S $task 'Enabled' $enabled; S $task 'Minutes' ([int]$minutes); S $task 'Days' $days; S $task 'Action' $action; S $task 'Warnings' ([int[]]$warnings); S $task 'Command' $command
	$task
}
function New-TaskList($tasks) {
	$listType = [Collections.Generic.List[int]].GetGenericTypeDefinition().MakeGenericType((T 'ScheduledTask'))
	$list = [Activator]::CreateInstance($listType)
	foreach ($t in $tasks) { $listType.GetMethod('Add').Invoke($list, @($t)) | Out-Null }
	, $list
}
function Validate($task) { Invoke-Static 'ScheduledTasks' 'Validate' @($task) }

# --- Validation ---------------------------------------------------------------------------------------
Check ($null -ne $assembly.GetManifestResourceStream('ServerHome.ScheduledTasks.sh')) 'embedded scheduler script'
Check ($null -eq (Validate (New-Task 240 '1234567' 'restart' @(10, 5, 1)))) 'restart with warnings is valid'
Check ($null -eq (Validate (New-Task 0 '15' 'stop'))) 'stop without warning is valid'
Check ($null -eq (Validate (New-Task 1439 '7' 'start'))) 'start is valid'
Check ($null -eq (Validate (New-Task 60 '1' 'command' @() 'say hello'))) 'command is valid'
Check ($null -ne (Validate $null)) 'null task refused'
Check ($null -ne (Validate (New-Task 1440 '1' 'start'))) 'minute 1440 refused'
Check ($null -ne (Validate (New-Task -1 '1' 'start'))) 'negative minute refused'
foreach ($bad in '', '8', '0', '11', '21', '1a', '12345678') { Check ($null -ne (Validate (New-Task 10 $bad 'start'))) "days refused: [$bad]" }
Check ($null -ne (Validate (New-Task 10 '1' 'format'))) 'unknown action refused'
Check ($null -ne (Validate (New-Task 10 '1' 'restart' @(0)))) 'warning 0 refused'
Check ($null -ne (Validate (New-Task 10 '1' 'restart' @(121)))) 'warning 121 refused'
Check ($null -ne (Validate (New-Task 10 '1' 'restart' @(1, 2, 3, 4, 5, 6)))) 'six warnings refused'
Check ($null -ne (Validate (New-Task 10 '1' 'restart' @(5, 5)))) 'duplicate warnings refused'
Check ($null -ne (Validate (New-Task 10 '1' 'start' @(5)))) 'start with warnings refused'
Check ($null -ne (Validate (New-Task 10 '1' 'command' @(5) 'say x'))) 'command with warnings refused'
Check ($null -ne (Validate (New-Task 10 '1' 'command' @() ''))) 'empty command refused'
Check ($null -ne (Validate (New-Task 10 '1' 'command' @() "say a`nstop"))) 'multi-line command refused'
Check ($null -ne (Validate (New-Task 10 '1' 'command' @() ('x' * 251)))) 'too long command refused'
Check ($null -eq (Validate (New-Task 10 '1' 'command' @() ('x' * 250)))) 'command of 250 bytes accepted'
Check ($null -ne (Validate (New-Task 10 '1' 'restart' @() 'say x'))) 'restart with command refused'

# --- Avertissements, heures, jours ---------------------------------------------------------------------
function Warnings($text) { $a = [object[]]@($text, $null); $ok = (T 'ScheduledTasks').GetMethod('TryParseWarnings', $flags).Invoke($null, $a); [pscustomobject]@{ Ok = $ok; Values = @($a[1]) } }
$w = Warnings '10, 5;1 5'
Check ($w.Ok -and ($w.Values -join ',') -eq '10,5,1') 'warnings parsed, deduplicated, sorted descending'
Check ((Warnings '').Ok -and (Warnings '').Values.Count -eq 0) 'empty warnings accepted'
foreach ($bad in 'abc', '0', '121', '-5', '1,2,3,4,5,6', '5.5') { Check (-not (Warnings $bad).Ok) "warnings refused: [$bad]" }
Check ((Invoke-Static 'ScheduledTasks' 'TimeText' @(5)) -eq '00:05' -and (Invoke-Static 'ScheduledTasks' 'TimeText' @(1439)) -eq '23:59') 'time text'
Check ((Invoke-Static 'ScheduledTasks' 'DaysText' @('1234567')) -eq 'Every day' -and (Invoke-Static 'ScheduledTasks' 'DaysText' @('167')) -eq 'Mon Sat Sun') 'days text'

# --- Serialisation aller-retour ------------------------------------------------------------------------
$tasks = New-TaskList @(
	(New-Task 240 '1234567' 'restart' @(10, 5, 1)),
	(New-Task 1380 '5' 'stop' @(15) '' $false),
	(New-Task 90 '67' 'start'),
	(New-Task 600 '3' 'command' @() ('say caf' + [char]0xE9 + ' | x'))
)
$text = Invoke-Static 'ScheduledTasks' 'Serialize' @($tasks, 'Restart in {m}', 'Stop in {m}')
Check ($text -match '(?m)^1\|0400\|1234567\|restart\|10,5,1\|$') 'restart line format'
Check ($text -match '(?m)^0\|2300\|5\|stop\|15\|$') 'disabled stop line format'
Check ($text -match '(?m)^1\|0130\|67\|start\|\|$') 'start line format'
$state = [Activator]::CreateInstance((T 'ScheduledTasksState'))
Invoke-Static 'ScheduledTasks' 'ParseTasks' @($text, $state)
$parsed = G $state 'Tasks'
Check ($parsed.Count -eq 4) "four tasks parsed back: $($parsed.Count)"
Check ((G $state 'RestartMessage') -eq 'Restart in {m}' -and (G $state 'StopMessage') -eq 'Stop in {m}') 'messages round trip'
Check ((G $parsed[0] 'Minutes') -eq 240 -and (G $parsed[0] 'Days') -eq '1234567' -and ((G $parsed[0] 'Warnings') -join ',') -eq '10,5,1') 'task 1 round trip'
Check ((G $parsed[1] 'Enabled') -eq $false -and (G $parsed[1] 'Action') -eq 'stop') 'disabled flag round trip'
Check ((G $parsed[3] 'Command') -eq ('say caf' + [char]0xE9 + ' | x')) 'command with accent and pipe round trip'
Check ($null -ne (Throws { Invoke-Static 'ScheduledTasks' 'Serialize' @((New-TaskList @((New-Task 10 '1' 'format'))), 'a', 'b') })) 'serialize refuses invalid task'
$many = New-TaskList (1..21 | ForEach-Object { New-Task 10 '1' 'start' })
Check ($null -ne (Throws { Invoke-Static 'ScheduledTasks' 'Serialize' @($many, 'a', 'b') })) 'more than 20 tasks refused'

# Lignes corrompues ignorees
$state2 = [Activator]::CreateInstance((T 'ScheduledTasksState'))
Invoke-Static 'ScheduledTasks' 'ParseTasks' @("garbage`n1|2500|1|start||`n1|0400|9|start||`n1|0400|1|start|5|`n1|0400|1|command||!!!`n1|0400|1|start||`nMSG|restart|!!!`n", $state2)
Check ((G $state2 'Tasks').Count -eq 1) 'only the valid line survives corrupted input'

# Reponse complete
$out = "ENABLED`r`nCRON_ACTIVE`r`n---`r`n" + $text + "---`r`n2024-01-01 line one`r`n2024-01-01 line two`r`n"
$s = Invoke-Static 'ScheduledTasks' 'ParseState' @($out)
Check ((G $s 'CronEnabled') -and (G $s 'CronActive') -and (G $s 'Tasks').Count -eq 4 -and (G $s 'Log') -match 'line two') 'state parsed'
$s = Invoke-Static 'ScheduledTasks' 'ParseState' @("DISABLED`nCRON_INACTIVE`n---`n---`n")
Check (-not (G $s 'CronEnabled') -and -not (G $s 'CronActive') -and (G $s 'Tasks').Count -eq 0) 'empty state parsed'
foreach ($bad in '', 'ENABLED', "MAYBE`nCRON_ACTIVE`n---`n---", "ENABLED`nCRON_ACTIVE`nnope`n---", "ENABLED`nCRON_ACTIVE`n---`nno end") { Check ($null -ne (Throws { Invoke-Static 'ScheduledTasks' 'ParseState' @($bad) })) "bad state refused: [$bad]" }

# --- Mode local ----------------------------------------------------------------------------------------
$local = (T 'HostMode').GetProperty('IsLocal', $flags)
$oldLocal = $local.GetValue($null)
$local.SetValue($null, $true)
try {
	$service = [Activator]::CreateInstance((T 'ScheduledTasks'), $flags, $null, @('/home/u/VosServeurs/s'), $null)
	Check ((Throws { $service.GetType().GetMethod('Read', $flags).Invoke($service, @()) }) -match 'only available') 'local mode refused'
}
finally { $local.SetValue($null, $oldLocal) }

# --- Script bash reel (Git Bash, faux tmux/crontab/date) ------------------------------------------------
$bash = 'C:\Program Files\Git\bin\bash.exe'
if (-not (Test-Path $bash)) { Write-Host "Scheduler tests: $results/$results OK (bash script not executed: Git Bash missing)"; return }
$work = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Scheduler-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
function Unix($p) { $full = [IO.Path]::GetFullPath($p); '/' + $full.Substring(0, 1).ToLowerInvariant() + $full.Substring(2).Replace('\', '/') }
function WriteLf($path, $text) { [IO.File]::WriteAllText($path, ($text -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding($false))) }
function SQ($s) { "'" + ([string]$s).Replace("'", "'\''") + "'" }
function RunBash($script, [string[]]$arguments, $now = '') {
	$wrapper = Join-Path $work ('run-' + [Guid]::NewGuid().ToString('N') + '.sh')
	$body = "export PATH=$(SQ (Unix $fake)):`$PATH`nexport HOME=$(SQ (Unix $home1))`nexport TZ=UTC`nexport FAKE_SESSION=$(SQ (Unix $sessionFile))`nexport FAKE_LOG=$(SQ (Unix $tmuxLog))`nexport FAKE_CRON=$(SQ (Unix $cronFile))`n"
	if ($now) { $body += "export FAKE_NOW=$now`n" }
	$body += "exec bash $(SQ (Unix $script))" + (($arguments | ForEach-Object { ' ' + (SQ $_) }) -join '')
	WriteLf $wrapper $body
	$info = New-Object Diagnostics.ProcessStartInfo $bash, (Unix $wrapper)
	$info.UseShellExecute = $false; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true; $info.CreateNoWindow = $true
	$process = [Diagnostics.Process]::Start($info)
	$out = $process.StandardOutput.ReadToEnd(); $err = $process.StandardError.ReadToEnd()
	$process.WaitForExit()
	[pscustomobject]@{ Out = $out.Replace("`r", ''); Err = $err.Replace("`r", ''); Exit = $process.ExitCode }
}
function B64($text) { [Convert]::ToBase64String((New-Object Text.UTF8Encoding($false)).GetBytes($text)) }
function Lines($path) { if (Test-Path $path) { @([IO.File]::ReadAllText($path).Replace("`r", '').Split("`n") | Where-Object { $_ }) } else { @() } }
try {
	$fake = Join-Path $work 'fake'
	[IO.Directory]::CreateDirectory($fake) | Out-Null
	$sessionFile = Join-Path $work 'session'; $tmuxLog = Join-Path $work 'tmux.log'; $cronFile = Join-Path $work 'cron'
	WriteLf (Join-Path $fake 'tmux') @'
#!/bin/bash
echo "$*" >> "$FAKE_LOG"
case "$1" in
has-session) [ -f "$FAKE_SESSION" ];;
new-session) : > "$FAKE_SESSION";;
send-keys)
	case "$*" in
	*"-l -- stop") : > "$FAKE_SESSION.stop";;
	*Enter) if [ -f "$FAKE_SESSION.stop" ]; then rm -f "$FAKE_SESSION" "$FAKE_SESSION.stop"; fi;;
	esac;;
esac
'@
	WriteLf (Join-Path $fake 'pgrep') "#!/bin/bash`nexit 1`n"
	WriteLf (Join-Path $fake 'flock') "#!/bin/bash`nexit 0`n"
	WriteLf (Join-Path $fake 'systemctl') "#!/bin/bash`n[ -z `"`${FAKE_CRON_DOWN:-}`" ]`n"
	WriteLf (Join-Path $fake 'crontab') @'
#!/bin/bash
if [ "${1:-}" = -l ]; then
	if [ -f "$FAKE_CRON" ]; then cat "$FAKE_CRON"; else echo 'no crontab for user' >&2; exit 1; fi
else cp "$1" "$FAKE_CRON"; fi
'@
	WriteLf (Join-Path $fake 'date') @'
#!/bin/bash
real=/usr/bin/date
if [ -n "${FAKE_NOW:-}" ]; then
	if [ "${1:-}" = -d ] && [[ "$2" =~ ^\+([0-9]+)\ minutes$ ]]; then exec $real -d "@$((FAKE_NOW + BASH_REMATCH[1] * 60))" "${@:3}"; fi
	exec $real -d "@$FAKE_NOW" "$@"
fi
exec $real "$@"
'@
	$home1 = Join-Path $work 'home'
	$server = Join-Path $home1 'VosServeurs\srv'
	[IO.Directory]::CreateDirectory($server) | Out-Null
	WriteLf (Join-Path $server 'start.sh') "#!/bin/bash`nexit 0`n"
	$service = [Activator]::CreateInstance((T 'ScheduledTasks'), $flags, $null, @((Unix $server)), $null)
	$script = Join-Path $work 'tasks.sh'
	$source = G $service 'Script'
	WriteLf $script $source
	$source64 = B64 $source.Replace("`r`n", "`n")

	# Horloge figee : mardi 14 novembre 2023, 22:13 UTC (jour 2, heure 2213)
	$now = '1700000000'
	function Write-Tasks($enabled, $tasksText) { RunBash $script @('write', $enabled, $source64, (B64 $tasksText)) }
	$msgs = 'MSG|restart|' + (B64 'Restart {m} min') + "`n" + 'MSG|stop|' + (B64 'Stop {m} min') + "`n"
	$root = $null
	function Root { (Get-ChildItem (Join-Path $home1 '.serverhome\schedules') -Directory | Select-Object -First 1).FullName }

	# Validation du script a l'ecriture
	$good = $msgs + "1|2213|2|command||$(B64 'say hello')`n"
	$r = Write-Tasks 1 $good
	Check ($r.Exit -eq 0) "write accepted a valid list: $($r.Err)"
	$root = Root
	Check ((Test-Path (Join-Path $root 'tasks')) -and (Test-Path (Join-Path $root 'tasks.sh'))) 'tasks and script stored'
	$cron = [IO.File]::ReadAllText($cronFile)
	Check ($cron -match 'tasks\.sh" run # serverhome-tasks-') 'cron entry installed'
	$r = RunBash $script @('read')
	$st = Invoke-Static 'ScheduledTasks' 'ParseState' @($r.Out)
	Check ($r.Exit -eq 0 -and (G $st 'CronEnabled') -and (G $st 'CronActive') -and (G $st 'Tasks').Count -eq 1) "read returns what was written: $($r.Out)$($r.Err)"
	Check ((G $st 'RestartMessage') -eq 'Restart {m} min') 'messages read back'

	$invalid = @(
		"1|2460|2|start||", "1|2213|8|start||", "1|2213|2|format||", "1|2213|2|restart|0|", "1|2213|2|restart|121|", "1|2213|2|restart|1,2,3,4,5,6|",
		"1|2213|2|start|5|", "1|2213|2|start||$(B64 'x')", "1|2213|2|command||", "1|2213|2|command|5|$(B64 'say x')",
		("1|2213|2|command||" + (B64 "say a`nstop")), "1|2213|2|command||!!!!", "1|2213|2|restart||`$(id)", "2|2213|2|start||",
		('MSG|restart|' + (B64 "a`nb")), "1|2213|2|start||;id", "1|2213|2|start|||"
	)
	foreach ($row in $invalid) {
		$r = Write-Tasks 1 ($row + "`n")
		Check ($r.Exit -ne 0 -and $r.Err -match 'invalid') "invalid row refused: [$row]"
	}
	$r = Write-Tasks 1 ((1..31 | ForEach-Object { '1|2213|2|start||' }) -join "`n")
	Check ($r.Exit -ne 0) 'more than 30 rows refused'
	$r = RunBash $script @('read')
	Check ((G (Invoke-Static 'ScheduledTasks' 'ParseState' @($r.Out)) 'Tasks').Count -eq 1) 'invalid writes changed nothing'
	$r = RunBash $script @('write', '2', $source64, (B64 $good))
	Check ($r.Exit -ne 0) 'invalid enabled flag refused'

	# Cron inactif
	$env:FAKE_CRON_DOWN = '1'
	$r = Write-Tasks 1 $good
	Check ($r.Exit -ne 0 -and $r.Err -match 'cron service') 'inactive cron refused when enabling'
	Remove-Item Env:FAKE_CRON_DOWN

	# Entree cron modifiee a la main : refus ; autres lignes conservees
	$cronBackup = [IO.File]::ReadAllText($cronFile)
	[IO.File]::WriteAllText($cronFile, "0 3 * * * /usr/bin/foreign`n" + ($cronBackup -replace '\* \* \* \* \*', '*/5 * * * *'))
	$r = Write-Tasks 1 $good
	Check ($r.Exit -ne 0 -and $r.Err -match 'modified') 'modified cron entry refused'
	[IO.File]::WriteAllText($cronFile, "0 3 * * * /usr/bin/foreign`n" + $cronBackup)
	$r = Write-Tasks 0 $good
	Check ($r.Exit -eq 0) 'disable works'
	$cron = [IO.File]::ReadAllText($cronFile)
	Check ($cron -notmatch 'serverhome-tasks' -and $cron -match 'foreign') 'disable removes only our entry'
	$r = RunBash $script @('read')
	Check (-not (G (Invoke-Static 'ScheduledTasks' 'ParseState' @($r.Out)) 'CronEnabled')) 'read reports disabled'
	$r = Write-Tasks 1 $good
	Check ($r.Exit -eq 0 -and ([IO.File]::ReadAllText($cronFile) -match 'foreign')) 'enable again keeps foreign entries'

	# --- run -----------------------------------------------------------------------------------------------
	function Run-Case($tasksText, $at, [bool]$sessionUp, [bool]$resetStamp = $true) {
		$null = Write-Tasks 1 $tasksText
		$rt = Root
		if ($resetStamp -and (Test-Path (Join-Path $rt 'tasks.last'))) { Remove-Item (Join-Path $rt 'tasks.last') }
		if (Test-Path (Join-Path $rt 'tasks.log')) { Remove-Item (Join-Path $rt 'tasks.log') }
		if (Test-Path $tmuxLog) { Remove-Item $tmuxLog }
		if ($sessionUp) { [IO.File]::WriteAllText($sessionFile, 'x') } elseif (Test-Path $sessionFile) { Remove-Item $sessionFile }
		$r = RunBash (Join-Path $rt 'tasks.sh') @('run') $at
		[pscustomobject]@{ Run = $r; Tmux = (Lines $tmuxLog); Log = (Lines (Join-Path $rt 'tasks.log')); Session = (Test-Path $sessionFile) }
	}
	$cmdRow = "1|2213|2|command||$(B64 'say hello')`n"
	$c = Run-Case ($msgs + $cmdRow) $now $true
	Check ($c.Run.Exit -eq 0 -and ($c.Tmux -join "`n") -match 'send-keys -t =serverhome_[0-9a-f]+:0\.0 -l -- say hello') "command sent at the right minute: $($c.Tmux -join ' / ') $($c.Run.Err)"
	Check (($c.Log -join "`n") -match 'Command sent') 'command logged'

	$c = Run-Case ($msgs + $cmdRow) $now $false
	Check (-not ($c.Tmux -join "`n" -match 'send-keys') -and ($c.Log -join "`n") -match 'no managed session') 'command skipped when the server is not running'

	$c = Run-Case ($msgs + "1|2214|2|command||$(B64 'say hello')`n") $now $true
	Check (-not ($c.Tmux -join "`n" -match 'send-keys')) 'wrong minute: nothing sent'
	$c = Run-Case ($msgs + "1|2213|3|command||$(B64 'say hello')`n") $now $true
	Check (-not ($c.Tmux -join "`n" -match 'send-keys')) 'wrong day: nothing sent'
	$c = Run-Case ($msgs + "0|2213|2|command||$(B64 'say hello')`n") $now $true
	Check (-not ($c.Tmux -join "`n" -match 'send-keys')) 'disabled task: nothing sent'

	# Anti-doublon dans la meme minute
	$c = Run-Case ($msgs + $cmdRow) $now $true
	$rt = Root
	if (Test-Path $tmuxLog) { Remove-Item $tmuxLog }
	$r = RunBash (Join-Path $rt 'tasks.sh') @('run') $now
	Check (-not ((Lines $tmuxLog) -join "`n" -match 'send-keys')) 'same minute is not executed twice'
	$r = RunBash (Join-Path $rt 'tasks.sh') @('run') ([string]([int64]$now + 60))
	Check ($r.Exit -eq 0) 'next minute runs normally'

	# Avertissement 5 minutes avant le redemarrage (tache a 22:18)
	$warnRow = "1|2218|2|restart|10,5|`n"
	$c = Run-Case ($msgs + $warnRow) $now $true
	Check (($c.Tmux -join "`n") -match '(?m)send-keys -t \S+ -l -- say Restart 5 min$') "warning 5 minutes sent with the custom message: $($c.Tmux -join ' / ')"
	Check (-not ($c.Tmux -join "`n" -match '-l -- stop')) 'no restart before the time'
	$c = Run-Case ($msgs + "1|2218|2|stop|10,5|`n") $now $true
	Check (($c.Tmux -join "`n") -match 'say Stop 5 min') 'stop warning uses the stop message'
	$c = Run-Case ($msgs + $warnRow) $now $false
	Check (-not ($c.Tmux -join "`n" -match 'send-keys')) 'no warning when the server is not running'
	$c = Run-Case ($msgs + "1|2218|3|restart|10,5|`n") $now $true
	Check (-not ($c.Tmux -join "`n" -match 'send-keys')) 'no warning on another day'
	$c = Run-Case ("1|2218|2|restart|5|`n") $now $true
	Check (($c.Tmux -join "`n") -match 'say Server restart in 5 minute\(s\)\.') 'default message used when none is stored'

	# Arret et redemarrage reels (avec faux tmux)
	$c = Run-Case ($msgs + "1|2213|2|stop||`n") $now $true
	Check (($c.Tmux -join "`n") -match '-l -- stop' -and -not $c.Session) "stop sent and session ended: $($c.Log -join ' / ')"
	$c = Run-Case ($msgs + "1|2213|2|restart||`n") $now $true
	Check (($c.Tmux -join "`n") -match '-l -- stop' -and ($c.Tmux -join "`n") -match 'new-session -d -s serverhome_[0-9a-f]+' -and $c.Session) "restart stops then starts: $($c.Log -join ' / ')"
	$c = Run-Case ($msgs + "1|2213|2|start||`n") $now $false
	Check (($c.Tmux -join "`n") -match 'new-session' -and $c.Session) 'start launches a session'
	$c = Run-Case ($msgs + "1|2213|2|start||`n") $now $true
	Check (-not ($c.Tmux -join "`n" -match 'new-session') -and ($c.Log -join "`n") -match 'already running') 'start skipped when already running'
	Remove-Item (Join-Path $server 'start.sh')
	$c = Run-Case ($msgs + "1|2213|2|start||`n") $now $false
	Check (-not ($c.Tmux -join "`n" -match 'new-session') -and ($c.Log -join "`n") -match 'launch script missing') 'start refused without a launch script'
	WriteLf (Join-Path $server 'start.sh') "#!/bin/bash`nexit 0`n"

	# Liste alteree a la main : rien n'est execute
	$rt = Root
	[IO.File]::AppendAllText((Join-Path $rt 'tasks'), "1|2213|2|command||`$(touch pwned)`n")
	Remove-Item (Join-Path $rt 'tasks.last') -ErrorAction SilentlyContinue
	if (Test-Path $tmuxLog) { Remove-Item $tmuxLog }
	$r = RunBash (Join-Path $rt 'tasks.sh') @('run') $now
	Check ($r.Exit -ne 0 -and -not (Test-Path (Join-Path $server 'pwned')) -and -not (Test-Path $tmuxLog)) 'tampered task list is refused at run time'

	$r = RunBash $script @('explode')
	Check ($r.Exit -ne 0) 'unknown operation refused'
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Scheduler tests: $results/$results OK"
