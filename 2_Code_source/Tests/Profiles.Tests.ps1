param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function Invoke-Inst($object, $name, [object[]]$arguments = @()) { $object.GetType().GetMethod($name, $flags).Invoke($object, $arguments) }
function Prop($object, $name) { $object.GetType().GetProperty($name, $flags).GetValue($object, $null) }
function SetProp($object, $name, $value) { $object.GetType().GetProperty($name, $flags).SetValue($object, $value, $null) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
$role = T 'ProfileRole'
$admin = [Enum]::Parse($role, 'Admin'); $moderator = [Enum]::Parse($role, 'Moderator')
$permission = T 'ProfilePermission'
$permissions = [Enum]::GetValues($permission)
function Restrict($control, $name) { (T 'ProfileSession').GetMethod('Restrict', $flags).Invoke($null, [object[]]@([Windows.Forms.Control]$control, [Enum]::Parse($permission, $name))) | Out-Null }
function NewFile { [Activator]::CreateInstance((T 'ProfileFile'), $true) }
function Profiles($file) { , @((Prop $file 'Profiles')) }
function Auth($file, $name, $password) { Invoke-Inst $file 'Authenticate' @($name, $password) }
(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')

# --- Validation --------------------------------------------------------------------------------------
foreach ($good in 'Alice', 'bob 2', 'a.b-c_d', 'X') { Check ($null -eq (Invoke-Static 'ProfileFile' 'ValidateName' @($good))) "valid name: $good" }
foreach ($bad in '', ' ', '-x', 'a;b', 'a/b', ('a' * 33), "a`nb") { Check ($null -ne (Invoke-Static 'ProfileFile' 'ValidateName' @($bad))) "invalid name: [$bad]" }
Check ($null -ne (Invoke-Static 'ProfileFile' 'ValidatePassword' @('12345'))) 'short password refused'
Check ($null -ne (Invoke-Static 'ProfileFile' 'ValidatePassword' @($null))) 'null password refused'
Check ($null -ne (Invoke-Static 'ProfileFile' 'ValidatePassword' @(('x' * 129)))) 'huge password refused'
Check ($null -eq (Invoke-Static 'ProfileFile' 'ValidatePassword' @('123456'))) 'minimum password accepted'

# --- Profils et mots de passe ------------------------------------------------------------------------
$file = NewFile
$alice = Invoke-Inst $file 'Add' @('Alice', $admin, 'correct horse')
$bob = Invoke-Inst $file 'Add' @('Bob', $moderator, 'correct horse')
Check ((Prop $file 'AdminCount') -eq 1) 'one admin'
Check ((Prop $alice 'Hash') -ne (Prop $bob 'Hash')) 'same password gives different hashes (salt)'
Check ((Prop $alice 'Salt') -ne (Prop $bob 'Salt')) 'different salts'
Check (-not ((Prop $alice 'Hash') + (Prop $alice 'Salt')).Contains('correct')) 'no clear password stored'
Check ((Prop $alice 'Iterations') -ge 100000) 'PBKDF2 iterations'
Check ($null -ne (Auth $file 'Alice' 'correct horse')) 'good password accepted'
Check ($null -ne (Auth $file 'alice' 'correct horse')) 'name is case-insensitive'
Check ($null -ne (Auth $file ' Bob ' 'correct horse')) 'name is trimmed'
Check ($null -eq (Auth $file 'Alice' 'wrong password')) 'bad password refused'
Check ($null -eq (Auth $file 'Alice' $null)) 'null password refused'
Check ($null -eq (Auth $file 'Nobody' 'correct horse')) 'unknown profile refused'
Check ($null -eq (Auth $file $null 'correct horse')) 'null name refused'
Check ($null -ne (Throws { Invoke-Inst $file 'Add' @('ALICE', $moderator, 'another pass') })) 'duplicate name refused'
Check ($null -ne (Throws { Invoke-Inst $file 'Add' @('Carl', $moderator, '123') })) 'weak password refused on add'
Check ((Profiles $file).Count -eq 2) 'failed adds leave the list unchanged'

Invoke-Inst $file 'SetPassword' @('Bob', 'new secret!') | Out-Null
Check ($null -eq (Auth $file 'Bob' 'correct horse')) 'old password refused after change'
Check ($null -ne (Auth $file 'Bob' 'new secret!')) 'new password accepted'
Check ($null -ne (Throws { Invoke-Inst $file 'SetPassword' @('Ghost', 'abcdefg') })) 'password change for unknown profile refused'

# Dernier administrateur protégé
Check ($null -ne (Throws { Invoke-Inst $file 'Remove' @('Alice') })) 'last admin cannot be deleted'
Check ($null -ne (Throws { Invoke-Inst $file 'SetRole' @('Alice', $moderator) })) 'last admin cannot be demoted'
Invoke-Inst $file 'SetRole' @('Bob', $admin) | Out-Null
Check ((Prop $file 'AdminCount') -eq 2) 'promotion'
Invoke-Inst $file 'SetRole' @('Alice', $moderator) | Out-Null
Check ((Prop $file 'AdminCount') -eq 1) 'demotion allowed when another admin exists'
Invoke-Inst $file 'Remove' @('Alice') | Out-Null
Check ((Profiles $file).Count -eq 1) 'profile removed'

# Fichier trafiqué : itérations ou base64 invalides => refus (jamais d'exception ni d'accès)
$bob = Invoke-Inst $file 'Find' @('Bob')
$goodHash = Prop $bob 'Hash'
SetProp $bob 'Iterations' 1
Check ($null -eq (Auth $file 'Bob' 'new secret!')) 'too few iterations refused'
SetProp $bob 'Iterations' 2000000000
Check ($null -eq (Auth $file 'Bob' 'new secret!')) 'huge iterations refused'
SetProp $bob 'Iterations' 100000
SetProp $bob 'Hash' '***not base64***'
Check ($null -eq (Auth $file 'Bob' 'new secret!')) 'corrupt hash refused'
SetProp $bob 'Hash' $goodHash
Check ($null -ne (Auth $file 'Bob' 'new secret!')) 'restored profile works again'
SetProp $bob 'RoleText' 'superuser'
Check ((Prop $bob 'Role').ToString() -eq 'Moderator') 'unknown role is treated as Moderator'

# --- Droits ------------------------------------------------------------------------------------------
$session = T 'ProfileSession'
$local = (T 'HostMode').GetProperty('IsLocal', $flags)
$local.SetValue($null, $false)
try {
	Invoke-Static 'ProfileSession' 'Reset'
	foreach ($p in $permissions) { Check (Invoke-Static 'ProfileSession' 'Can' @($p)) "no profile = full access ($p)" }
	$adminProfile = Invoke-Inst $file 'Add' @('Root', $admin, 'abcdefg')
	$modProfile = Invoke-Inst $file 'Add' @('Mod', $moderator, 'abcdefg')
	Invoke-Static 'ProfileSession' 'SignIn' @($modProfile)
	foreach ($p in $permissions) { Check (-not (Invoke-Static 'ProfileSession' 'Can' @($p))) "moderator denied: $p" }
	$local.SetValue($null, $true)
	foreach ($p in $permissions) { Check (Invoke-Static 'ProfileSession' 'Can' @($p)) "local mode never restricted: $p" }
	$local.SetValue($null, $false)
	Invoke-Static 'ProfileSession' 'SignIn' @($adminProfile)
	foreach ($p in $permissions) { Check (Invoke-Static 'ProfileSession' 'Can' @($p)) "admin allowed: $p" }

	Invoke-Static 'ProfileSession' 'SignIn' @($modProfile)
	$button = New-Object Windows.Forms.Button
	Restrict $button 'Backups'
	Check (-not $button.Enabled) 'restricted control is disabled'
	$button.Enabled = $true
	Check (-not $button.Enabled) 'restricted control stays disabled when code re-enables it'
	$free = New-Object Windows.Forms.Button
	Restrict $free 'Backups'
	Invoke-Static 'ProfileSession' 'SignIn' @($adminProfile)
	$adminButton = New-Object Windows.Forms.Button
	Restrict $adminButton 'Backups'
	Check $adminButton.Enabled 'admin keeps the control enabled'
	Check ((Invoke-Static 'ProfileSession' 'Describe') -match 'Root') 'describe shows the profile'
	Invoke-Static 'ProfileSession' 'Reset'
	Check ($null -eq (Invoke-Static 'ProfileSession' 'Describe')) 'describe is empty without profile'
}
finally { $local.SetValue($null, $true); Invoke-Static 'ProfileSession' 'Reset' }

# --- Stockage sur le disque émulé --------------------------------------------------------------------
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Prof-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
	$paths = T 'AppDataPaths'
	foreach ($name in 'Root', 'Temporary', 'Settings', 'Logs', 'ApplicationLogs', 'SshKeys', 'WindowsServers', 'UbuntuDownloads', 'UbuntuLogExports', 'WindowsLogExports') { $paths.GetField($name, $flags).SetValue($null, (Join-Path $fixture $name)) }
	(T 'LocalPaths').GetField('JavaRoot', $flags).SetValue($null, (Join-Path $fixture 'Java'))
	Invoke-Static 'AppDataPaths' 'EnsureDirectories'
	(T 'Form_connection').GetField('IP', $flags).SetValue($null, 'localhost')
	(T 'Form_connection').GetField('Nom_serveur', $flags).SetValue($null, 'local')
	(T 'Form_connection').GetField('MotDePasseGlobal', $flags).SetValue($null, 'local')
	$sftp = (T 'SftpClient').GetConstructors([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object { $_.GetParameters().Count -eq 3 } | ForEach-Object { $_.Invoke(@('localhost', 'local', 'x')) }
	$sftp.Connect()
	[IO.Directory]::CreateDirectory((Invoke-Static 'HostMode' 'ToWindows' @('/home/local'))) | Out-Null
	$store = T 'ProfileStore'
	$load = $store.GetMethod('Load', $flags, $null, [Type[]]@((T 'SftpClient')), $null)
	$save = $store.GetMethod('Save', $flags)
	$path = Invoke-Static 'ProfileStore' 'get_FilePath'
	Check ($path -eq '/home/local/ServerHomeData/profiles.json') "profiles path: $path"

	$empty = $load.Invoke($null, @($sftp))
	Check ((Profiles $empty).Count -eq 0) 'no file = no profile (full access)'

	$store1 = NewFile
	Invoke-Inst $store1 'Add' @('Alice', $admin, 'correct horse') | Out-Null
	Invoke-Inst $store1 'Add' @('Mod', $moderator, 'battery staple') | Out-Null
	$save.Invoke($null, @($sftp, $store1)) | Out-Null
	$windowsPath = Invoke-Static 'HostMode' 'ToWindows' @($path)
	Check (Test-Path -LiteralPath $windowsPath) 'profiles file written'
	Check (-not (Test-Path -LiteralPath ($windowsPath + '.tmp'))) 'temporary file removed'
	$text = [IO.File]::ReadAllText($windowsPath)
	Check (-not $text.Contains('correct horse') -and -not $text.Contains('battery staple')) 'no clear password on disk'
	$loaded = $load.Invoke($null, @($sftp))
	Check ((Profiles $loaded).Count -eq 2) 'profiles reloaded'
	Check ($null -ne (Auth $loaded 'Alice' 'correct horse')) 'reloaded admin can sign in'
	Check ((Prop (Auth $loaded 'Mod' 'battery staple') 'Role').ToString() -eq 'Moderator') 'reloaded role kept'
	Check ($null -eq (Auth $loaded 'Mod' 'correct horse')) 'reloaded wrong password refused'

	[IO.File]::WriteAllText($windowsPath, '{"version":1,"profiles":null}')
	Check ((Profiles ($load.Invoke($null, @($sftp)))).Count -eq 0) 'null profile list tolerated'
	[IO.File]::WriteAllText($windowsPath, 'not json at all')
	$message = $null; try { $load.Invoke($null, @($sftp)) | Out-Null } catch { $message = $_.Exception.InnerException.GetType().Name + ': ' + $_.Exception.InnerException.Message }
	Check ($message -match 'InvalidDataException.*unreadable') "corrupt file fails closed: $message"
	[IO.File]::WriteAllText($windowsPath, '')
	Check ($null -ne (Throws { $load.Invoke($null, @($sftp)) })) 'empty file fails closed'
	[IO.File]::WriteAllText($windowsPath, ('x' * 300000))
	$message = Throws { $load.Invoke($null, @($sftp)) }
	Check ($message -match 'too large') "oversized file refused: $message"
}
finally { Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "Profiles tests: $results/$results OK"
