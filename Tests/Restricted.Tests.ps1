param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
$root = Split-Path -Parent $PSScriptRoot
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')

# --- Ressources embarquees ---------------------------------------------------------------------------
foreach ($name in 'RestrictedCtl', 'RestrictedShell', 'RestrictedSetup') {
	$stream = $assembly.GetManifestResourceStream("ServerHome.$name.sh")
	Check ($null -ne $stream) "embedded resource: $name"
	$text = Invoke-Static 'RestrictedAccess' 'Script' @($name)
	Check ($text.StartsWith('#!/bin/bash') -and -not $text.Contains("`r")) "script $name uses LF line endings"
}

# --- Hexadecimal et validations ----------------------------------------------------------------------
Check ((Invoke-Static 'RestrictedAccess' 'Hex' @('Hello')) -eq '48656c6c6f') 'hex of ASCII'
foreach ($sample in 'my server', "it's", 'a;b $(id) `x`', 'cafe-e', ([string][char]0xE9 + [char]0x4E2D), 'say "hi"') {
	$hex = Invoke-Static 'RestrictedAccess' 'Hex' @($sample)
	Check ($hex -match '^([0-9a-f]{2})*$') "hex output is only hexadecimal: [$sample]"
	Check ((Invoke-Static 'RestrictedAccess' 'FromHex' @($hex)) -eq $sample) "hex round trip: [$sample]"
}
foreach ($bad in 'abc', 'zz', '', '6a 6b', '6a;6b', $null) { Check ($null -ne (Throws { Invoke-Static 'RestrictedAccess' 'FromHex' @($bad) })) "bad hex refused: [$bad]" }
foreach ($good in 'moderator', 'mod_1', 'abc', 'a-b') { Check ($null -eq (Invoke-Static 'RestrictedAccess' 'ValidateAccountName' @($good, 'owner'))) "valid account: $good" }
foreach ($bad in '', 'ab', 'Moderator', '1abc', 'a b', 'a;b', 'a/b', ('a' * 32), 'owner', $null) { Check ($null -ne (Invoke-Static 'RestrictedAccess' 'ValidateAccountName' @($bad, 'owner'))) "invalid account: [$bad]" }
Check ($null -ne (Invoke-Static 'RestrictedAccess' 'ValidatePassword' @('short'))) 'short password refused'
Check ($null -ne (Invoke-Static 'RestrictedAccess' 'ValidatePassword' @("abcdefgh`n"))) 'password with a newline refused'
Check ($null -ne (Invoke-Static 'RestrictedAccess' 'ValidatePassword' @(('x' * 129)))) 'huge password refused'
Check ($null -eq (Invoke-Static 'RestrictedAccess' 'ValidatePassword' @('pass:word 12'))) 'password with colon and space accepted'
Check ((Invoke-Static 'RestrictedAccess' 'Quote' @("a'b")) -eq "'a'\''b'") 'shell quoting'

# --- Mode local et arguments refuses avant toute connexion -------------------------------------------
$local = (T 'HostMode').GetProperty('IsLocal', $flags)
$connection = T 'Form_connection'
$old = @{}
foreach ($n in 'IP', 'Nom_serveur', 'MotDePasseGlobal') { $old[$n] = $connection.GetField($n, $flags).GetValue($null) }
$local.SetValue($null, $true)
try {
	Check ((Throws { Invoke-Static 'RestrictedAccess' 'RunSetup' @('list', $null, $null) }) -match 'only available') 'local mode refused'
	$local.SetValue($null, $false)
	$connection.GetField('IP', $flags).SetValue($null, '203.0.113.1')
	$connection.GetField('Nom_serveur', $flags).SetValue($null, 'owner')
	$connection.GetField('MotDePasseGlobal', $flags).SetValue($null, 'secret')
	Check ($null -ne (Throws { Invoke-Static 'RestrictedAccess' 'RunSetup' @('explode', 'abc', 'password123') })) 'unknown action refused'
	Check ($null -ne (Throws { Invoke-Static 'RestrictedAccess' 'RunSetup' @('create', 'Bad Name', 'password123') })) 'bad account refused before any connection'
	Check ($null -ne (Throws { Invoke-Static 'RestrictedAccess' 'RunSetup' @('create', 'moderator', 'short') })) 'bad password refused before any connection'
	$connection.GetField('MotDePasseGlobal', $flags).SetValue($null, "se`ncret")
	Check ((Throws { Invoke-Static 'RestrictedAccess' 'RunSetup' @('list', $null, $null) }) -match 'cannot be used for sudo') 'SSH password with newline refused'
	$connection.GetField('MotDePasseGlobal', $flags).SetValue($null, 'secret')
	$connection.GetField('Nom_serveur', $flags).SetValue($null, 'Bad Owner')
	Check ((Throws { Invoke-Static 'RestrictedAccess' 'RunSetup' @('list', $null, $null) }) -match 'not supported') 'unsupported owner refused'
}
finally {
	foreach ($n in 'IP', 'Nom_serveur', 'MotDePasseGlobal') { $connection.GetField($n, $flags).SetValue($null, $old[$n]) }
	$local.SetValue($null, $true)
}

# --- Formulaires -------------------------------------------------------------------------------------
$console = [Activator]::CreateInstance((T 'RestrictedConsoleForm'), $true)
try {
	Check ($console.Text.Length -gt 0) 'console form created'
	Check (-not $console.GetType().GetField('start', $flags).GetValue($console).Enabled) 'start disabled without a selected server'
	Check (-not $console.GetType().GetField('send', $flags).GetValue($console).Enabled) 'send disabled without a selected server'
}
finally { $console.Dispose() }
$dialog = [Activator]::CreateInstance((T 'RestrictedAccountsDialog'), $true)
try {
	Check (-not $dialog.GetType().GetField('create', $flags).GetValue($dialog).Enabled) 'create disabled in local mode'
}
finally { $dialog.Dispose() }

# --- Scripts bash : execution reelle des validations (Git Bash), avec faux sudo/tmux/getent ----------
$bash = 'C:\Program Files\Git\bin\bash.exe'
if (-not (Test-Path $bash)) {
	Write-Host "Restricted tests: $results/$results OK (bash scripts not executed: Git Bash missing)"
	return
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Restr-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
function Unix($p) { $full = [IO.Path]::GetFullPath($p); '/' + $full.Substring(0, 1).ToLowerInvariant() + $full.Substring(2).Replace('\', '/') }
function WriteLf($path, $text) { [IO.File]::WriteAllText($path, ($text -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding($false))) }
# Git Bash supprime les CR litteraux des scripts : on les passe via $'\r'.
function SQ($s) { "'" + ([string]$s).Replace("'", "'\''").Replace("`r", "'`$'\r''") + "'" }
function RunBash($script, [string[]]$arguments, $extra = '') {
	$wrapper = Join-Path $work ('run-' + [Guid]::NewGuid().ToString('N') + '.sh')
	$body = "export PATH=$(SQ (Unix $fake)):`$PATH`n" + "export FAKE_LOG=$(SQ (Unix (Join-Path $work 'log.txt')))`nexport FAKE_HOME=$(SQ (Unix (Join-Path $work 'home')))`nexport FAKE_SESSION=$(SQ (Unix (Join-Path $work 'session')))`n" + $extra + "`nexec bash $(SQ (Unix $script))" + (($arguments | ForEach-Object { ' ' + (SQ $_) }) -join '')
	WriteLf $wrapper $body
	$info = New-Object Diagnostics.ProcessStartInfo $bash, (Unix $wrapper)
	$info.UseShellExecute = $false; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true; $info.CreateNoWindow = $true
	$process = [Diagnostics.Process]::Start($info)
	$out = $process.StandardOutput.ReadToEnd(); $err = $process.StandardError.ReadToEnd()
	$process.WaitForExit()
	[pscustomobject]@{ Out = $out.Replace("`r", ''); Err = $err.Replace("`r", ''); Exit = $process.ExitCode }
}
try {
	$fake = Join-Path $work 'fake'
	[IO.Directory]::CreateDirectory($fake) | Out-Null
	WriteLf (Join-Path $fake 'sudo') "#!/bin/bash`necho `"SUDO: `$*`"`n"
	WriteLf (Join-Path $fake 'tmux') "#!/bin/bash`necho `"tmux `$*`" >> `"`$FAKE_LOG`"`ncase `"`$1`" in has-session) [ -f `"`$FAKE_SESSION`" ];; capture-pane) echo line1; echo line2;; esac`n"
	WriteLf (Join-Path $fake 'getent') "#!/bin/bash`necho `"`$2:x:1000:1000::`$FAKE_HOME:/bin/bash`"`n"
	WriteLf (Join-Path $fake 'pgrep') "#!/bin/bash`nexit 1`n"
	WriteLf (Join-Path $fake 'flock') "#!/bin/bash`nexit 0`n"
	WriteLf (Join-Path $fake 'id') "#!/bin/bash`ncase `"`$1`" in -u) echo 0;; -un) echo tester;; *) exit 0;; esac`n"
	$home1 = Join-Path $work 'home'
	[IO.Directory]::CreateDirectory((Join-Path $home1 'VosServeurs\srv one')) | Out-Null
	[IO.Directory]::CreateDirectory((Join-Path $home1 'VosServeurs\.hidden')) | Out-Null
	WriteLf (Join-Path $home1 'VosServeurs\srv one\start.sh') "#!/bin/bash`necho hi`n"
	$shellText = (Invoke-Static 'RestrictedAccess' 'Script' @('RestrictedShell')).Replace('@OWNER@', 'tester')
	$shell = Join-Path $work 'shell.sh'; WriteLf $shell $shellText
	$ctl = Join-Path $work 'ctl.sh'; WriteLf $ctl (Invoke-Static 'RestrictedAccess' 'Script' @('RestrictedCtl'))
	$setup = Join-Path $work 'setup.sh'; WriteLf $setup (Invoke-Static 'RestrictedAccess' 'Script' @('RestrictedSetup'))
	$hex = { param($s) Invoke-Static 'RestrictedAccess' 'Hex' @($s) }

	# Shell de connexion restreint
	$r = RunBash $shell @('-c', 'serverhome-ctl ping')
	Check ($r.Exit -eq 0 -and $r.Out -match 'SUDO: -n -u tester /usr/local/lib/serverhome/ctl-tester ping') "shell forwards ping to sudo: $($r.Out) $($r.Err)"
	$r = RunBash $shell @('-c', ('serverhome-ctl send ' + (& $hex 'srv one') + ' ' + (& $hex 'say hi')))
	Check ($r.Out -match 'ctl-tester send [0-9a-f]+ [0-9a-f]+') 'shell forwards hex arguments'
	$r = RunBash $shell @()
	Check ($r.Exit -ne 0 -and $r.Out -match 'SERVERHOME_RESTRICTED tester') 'interactive login refused'
	$r = RunBash $shell @('-c', 'sftp-server')
	Check ($r.Exit -ne 0 -and $r.Out -notmatch 'SUDO') 'SFTP subsystem refused'
	$refused = @('serverhome-ctl ping; id', 'serverhome-ctl ping && id', 'id', 'bash', 'serverhome-ctl', 'serverhome-ctl PING', 'serverhome-ctl ping $(id)',
		'serverhome-ctl send 6162 zz', 'serverhome-ctl send 61 62 63 64', 'serverhome-ctl *', 'serverhome-ctl ping | id', 'serverhome-ctl ping > /tmp/x',
		"serverhome-ctl ping`nid", "serverhome-ctl ping`rid", 'serverhome-ctl -u root', 'serverhome-ctl ../ping', '/bin/sh -c id', 'scp -t /tmp')
	foreach ($attempt in $refused) {
		$r = RunBash $shell @('-c', $attempt)
		Check ($r.Exit -ne 0 -and $r.Out -notmatch 'SUDO') ("shell refuses: [" + ($attempt -replace "`n", '\n' -replace "`r", '\r') + "] -> $($r.Out)$($r.Err)")
	}
	$r = RunBash $shell @('-c', 'serverhome-ctl ping', '--extra')
	Check ($r.Exit -ne 0 -and $r.Out -notmatch 'SUDO') 'extra arguments refused'

	# Script de pilotage (ctl)
	$r = RunBash $ctl @('ping')
	Check ($r.Exit -eq 0 -and $r.Out.StartsWith('SERVERHOME_CTL 1 tester')) "ctl ping: $($r.Out)$($r.Err)"
	$r = RunBash $ctl @('list')
	$names = @($r.Out -split "`n" | Where-Object { $_ })
	Check ($names.Count -eq 1 -and $names[0] -eq (& $hex 'srv one')) "ctl lists visible servers only (hidden ignored): $($r.Out)"
	foreach ($badName in '.hidden', '..', '.', 'a/b', '../x', "a`tb", '') {
		$r = RunBash $ctl @('status', (& $hex $badName))
		Check ($r.Exit -ne 0 -and $r.Err -match 'Invalid server name') "ctl refuses server name [$badName]: $($r.Err)"
	}
	foreach ($badHex in 'zz', '6', '') {
		$r = RunBash $ctl @('status', $badHex)
		Check ($r.Exit -ne 0) "ctl refuses bad hex [$badHex]"
	}
	$r = RunBash $ctl @('status', (& $hex 'missing'))
	Check ($r.Exit -ne 0 -and $r.Err -match 'Server not found') 'ctl refuses unknown server'
	$r = RunBash $ctl @('explode')
	Check ($r.Exit -ne 0 -and $r.Err -match 'Unknown command') 'ctl refuses unknown sub-command'

	$name = & $hex 'srv one'
	$sha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes('/home/tester/VosServeurs/srv one'))).Replace('-', '').ToLowerInvariant()
	$r = RunBash $ctl @('status', $name)
	Check ($r.Out.Trim() -eq 'STOPPED') "status without session: $($r.Out)$($r.Err)"
	$r = RunBash $ctl @('start', $name)
	Check ($r.Out.Trim() -eq 'STARTED') "start launches the server: $($r.Out)$($r.Err)"
	$log = [IO.File]::ReadAllText((Join-Path $work 'log.txt'))
	Check ($log -match "new-session -d -s serverhome_$sha -c .*srv one bash \./start\.sh") "tmux session name matches the application: $log"
	[IO.File]::WriteAllText((Join-Path $work 'session'), 'x')
	$r = RunBash $ctl @('status', $name)
	Check ($r.Out.Trim() -eq 'MANAGED') 'status with session'
	$r = RunBash $ctl @('start', $name)
	Check ($r.Out.Trim() -eq 'MANAGED') 'start does not launch twice'
	[IO.File]::WriteAllText((Join-Path $work 'log.txt'), '')
	$r = RunBash $ctl @('send', $name, (& $hex 'say hello world'))
	Check ($r.Out.Trim() -eq 'SENT') "send works: $($r.Out)$($r.Err)"
	$log = [IO.File]::ReadAllText((Join-Path $work 'log.txt'))
	Check ($log -match "send-keys -t =serverhome_${sha}:0\.0 -l -- say hello world" -and $log -match 'Enter') "send typed the command then Enter: $log"
	$r = RunBash $ctl @('stop', $name)
	Check ($r.Out.Trim() -eq 'SENT' -and ([IO.File]::ReadAllText((Join-Path $work 'log.txt'))) -match '-l -- stop') 'stop sends the stop command'
	foreach ($badCommand in '/op bob', '', "say hi`nop bob", "a`tb") {
		[IO.File]::WriteAllText((Join-Path $work 'log.txt'), '')
		$r = RunBash $ctl @('send', $name, (& $hex $badCommand))
		Check ($r.Exit -ne 0 -and ([IO.File]::ReadAllText((Join-Path $work 'log.txt'))) -notmatch 'send-keys') "ctl refuses command [$($badCommand -replace "`n", '\n')]"
	}
	$r = RunBash $ctl @('send', $name, ('61' * 2100))
	Check ($r.Exit -ne 0) 'overlong command refused'
	$r = RunBash $ctl @('capture', $name)
	Check ($r.Out.StartsWith("CAPTURED`nline1`nline2")) "capture output: $($r.Out)"
	Remove-Item (Join-Path $work 'session')
	$r = RunBash $ctl @('capture', $name)
	Check ($r.Out.Trim() -eq 'SESSION_GONE') 'capture without session'
	$r = RunBash $ctl @('send', $name, (& $hex 'list'))
	Check ($r.Out.Trim() -eq 'NO_SESSION') 'send without session reports NO_SESSION'

	# Script d'installation : uniquement les refus (rien de destructif n'est atteignable)
	$staging = Join-Path $work 'staging'; [IO.Directory]::CreateDirectory($staging) | Out-Null
	WriteLf (Join-Path $staging 'password') "other:password123`n"
	$stagingUnix = Unix $staging
	$r = RunBash $setup @('explode', 'tester', 'abc', $stagingUnix)
	Check ($r.Exit -ne 0 -and $r.Err -match 'Unknown action') 'setup refuses unknown action'
	$r = RunBash $setup @('create', 'Bad Owner', 'abc', $stagingUnix)
	Check ($r.Exit -ne 0 -and $r.Err -match 'owner') 'setup refuses a bad owner name'
	foreach ($badUser in 'Root', 'ab', 'a;b', 'a b', 'tester', '-x', '$(id)') {
		$r = RunBash $setup @('create', 'tester', $badUser, $stagingUnix)
		Check ($r.Exit -ne 0 -and $r.Err -match 'account') "setup refuses account [$badUser]: $($r.Err)"
	}
	WriteLf (Join-Path $staging 'password') "other:password123`n"
	$r = RunBash $setup @('create', 'tester', 'moderator', $stagingUnix)
	Check ($r.Exit -ne 0 -and $r.Err -match 'does not match') "setup refuses a password file for another account: $($r.Err)"
	$r = RunBash $setup @('delete', 'tester', 'moderator', $stagingUnix)
	Check ($r.Exit -ne 0 -and $r.Err -match 'Not a ServerHome') "setup refuses to delete a foreign account: $($r.Err)"
	WriteLf (Join-Path $staging 'password') "moderator:password123`n"
	$r = RunBash $setup @('password', 'tester', 'moderator', $stagingUnix)
	Check ($r.Exit -ne 0 -and $r.Err -match 'Not a ServerHome') 'setup refuses to change a foreign account password'
	WriteLf (Join-Path $staging 'password') "tester:password123`n"
	$r = RunBash $setup @('list', 'tester', '-', $stagingUnix)
	Check ($r.Exit -eq 0) "setup list runs: $($r.Err)"
	Check (-not (Test-Path (Join-Path $staging 'password'))) 'setup wipes the password file on exit'
}
finally { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "Restricted tests: $results/$results OK"
