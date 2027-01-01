param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function Get-ModelType($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function New-Model($name) { [Activator]::CreateInstance((Get-ModelType $name), $true) }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (Get-ModelType $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function Get-Prop($object, $name) { $object.GetType().GetProperty($name, $flags).GetValue($object) }
function Get-Field($object, $name) { $object.GetType().GetField($name, $flags).GetValue($object) }
function Set-Field($object, $name, $value) { $object.GetType().GetField($name, $flags).SetValue($object, $value) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }

# --- Analyse des plantages ---------------------------------------------------------------------------
function Diagnose($report, $log = '') { Invoke-Static 'CrashAnalyzer' 'Analyze' @($report, $log) }

$tick = @"
---- Minecraft Crash Report ----
Description: Exception ticking world

java.lang.NullPointerException: Ticking entity
	at com.simibubi.create.Foo.tick(Foo.java:10)

-- Entity being ticked --
Details:
	Entity Type: create:contraption (com.simibubi.create.Foo)
-- System Details --
	Suspected Mods:
		Create (create)
"@
$d = Diagnose $tick
Check ((Get-Field $d 'Cause') -eq 'ticking') "ticking cause: $((Get-Field $d 'Cause'))"
Check ((Get-Field $d 'SuspectMods') -contains 'create') 'ticking suspect create'
Check (@((Get-Field $d 'SuspectMods') | Where-Object { $_ -ieq 'create' }).Count -eq 1) 'suspects deduplicated'

$dep = @"
Missing or unsupported mandatory dependencies:
	Mod ID: 'geckolib', Requested by: 'alexsmobs', Expected range: '[4.0,)', Actual version: '[MISSING]'
"@
$d = Diagnose $dep
Check ((Get-Field $d 'Cause') -eq 'dependency') 'forge dependency cause'
Check ((Get-Field $d 'MissingMods') -contains 'geckolib' -and (Get-Field $d 'SuspectMods') -contains 'alexsmobs') 'forge dependency mods'

$fabric = "- Mod 'Sodium Extra' (sodium-extra) 0.5.0 requires version 0.5.0 or later of mod 'Sodium' (sodium), which is missing!"
$d = Diagnose $fabric
Check ((Get-Field $d 'Cause') -eq 'dependency' -and (Get-Field $d 'MissingMods') -contains 'sodium' -and (Get-Field $d 'SuspectMods') -contains 'sodium-extra') "fabric dependency: $((Get-Field $d 'MissingMods') -join ',') / $((Get-Field $d 'SuspectMods') -join ',')"

$d = Diagnose 'java.lang.OutOfMemoryError: Java heap space'
Check ((Get-Field $d 'Cause') -eq 'memory') 'out of memory'

$d = Diagnose '' 'java.lang.UnsupportedClassVersionError: net/minecraft/Foo has been compiled by a more recent version of the Java Runtime (class file version 65.0), this version of the Java Runtime only recognizes class file versions up to 61.0'
Check ((Get-Field $d 'Cause') -eq 'java' -and (Get-Field $d 'Summary') -match '21' -and (Get-Field $d 'Summary') -match '17') "java version: $((Get-Field $d 'Summary'))"

$d = Diagnose '' '**** FAILED TO BIND TO PORT! The exception was: java.net.BindException: Address already in use'
Check ((Get-Field $d 'Cause') -eq 'port') 'port in use'

$d = Diagnose '' 'You need to agree to the EULA in order to run the server. Go to eula.txt for more info.'
Check ((Get-Field $d 'Cause') -eq 'eula') 'eula'

$d = Diagnose "Description: Mixin apply failed`nMixinTransformerError: Mixin transformation of net.minecraft.Foo failed`n[sodium.mixins.json:core.Bar]" ''
Check ((Get-Field $d 'Cause') -eq 'mixin' -and (Get-Field $d 'SuspectMods') -contains 'sodium') "mixin: $((Get-Field $d 'Cause')) $((Get-Field $d 'SuspectMods') -join ',')"

$d = Diagnose '' 'java.lang.NoSuchMethodError: com.mymod.util.Helper.run()V'
Check ((Get-Field $d 'Cause') -eq 'incompatible' -and (Get-Field $d 'SuspectMods') -contains 'mymod') "incompatible: $((Get-Field $d 'SuspectMods') -join ',')"

$d = Diagnose '' '[Watchdog/FATAL]: A single server tick took 60.00 seconds (should be max 0.05)'
Check ((Get-Field $d 'Cause') -eq 'watchdog') 'watchdog'

$d = Diagnose '' 'Unexpected end of ZLIB input stream while reading region r.0.0.mca'
Check ((Get-Field $d 'Cause') -eq 'world') 'corrupt world'

$d = Diagnose 'Description: Something weird' ''
Check ((Get-Field $d 'Cause') -eq 'error' -and (Get-Field $d 'Summary') -match 'Something weird') 'generic description'

# Forge 1.12.2 : la description est générique, les mods fautifs sont dans la table (état E) et « Caught exception from ».
$fml = @"
---- Minecraft Crash Report ----
Description: Mod loading error has occurred

net.minecraftforge.fml.common.LoaderExceptionModCrash: Caught exception from Fancy Mod (fancymod)
Caused by: java.lang.RuntimeException: boom
-- System Details --
Details:
	FML: MCP 9.42 Powered by Forge 14.23.5.2860 5 mods loaded, 5 mods active
	States: 'U' = Unloaded 'L' = Loaded 'C' = Constructed 'H' = Pre-initialized 'I' = Initialized 'J' = Post-initialized 'A' = Available 'D' = Disabled 'E' = Errored

	| State     | ID          | Version   | Source             | Signature |
	|:--------- |:----------- |:--------- |:------------------ |:--------- |
	| LCHIJA    | minecraft   | 1.12.2    | minecraft.jar      | None      |
	| LCHIJA    | forge       | 14.23.5   | forge.jar          | None      |
	| UCE       | fancymod    | 1.0       | fancymod.jar       | None      |
	| UCE       | Other_Mod   | 2.0       | other.jar          | None      |
"@
$d = Diagnose $fml
Check ((Get-Field $d 'SuspectMods') -contains 'fancymod' -and (Get-Field $d 'SuspectMods') -contains 'Other_Mod') "fml errored mods: $((Get-Field $d 'SuspectMods') -join ',')"
Check (-not ((Get-Field $d 'SuspectMods') -contains 'minecraft' -or (Get-Field $d 'SuspectMods') -contains 'forge')) 'loaded mods are not suspects'
Check ((Get-Field $d 'Summary') -match 'mods' -and (Get-Field $d 'Cause') -eq 'mod') "fml cause: $((Get-Field $d 'Cause')) / $((Get-Field $d 'Summary'))"

$fmlClient = "Description: Mod loading error has occurred`nnet.minecraftforge.fml.common.LoaderExceptionModCrash: Caught exception from Shader Mod (shadermod)`nCaused by: java.lang.NoClassDefFoundError: net/minecraft/client/renderer/Tessellator"
$d = Diagnose $fmlClient
Check ((Get-Field $d 'Cause') -eq 'clientonly' -and (Get-Field $d 'SuspectMods') -contains 'shadermod') "client-only mod: $((Get-Field $d 'Cause')) $((Get-Field $d 'SuspectMods') -join ',')"
Check (-not ((Get-Field $d 'SuspectMods') -contains 'client')) 'client package is not a mod'

$fmlDep = "Description: Mod loading error has occurred`nnet.minecraftforge.fml.common.MissingModsException: Mod Fancy Mod (fancymod) requires [jei@[4.16,)]"
$d = Diagnose $fmlDep
Check ((Get-Field $d 'Cause') -eq 'dependency' -and (Get-Field $d 'MissingMods') -contains 'jei' -and (Get-Field $d 'SuspectMods') -contains 'fancymod') "1.12.2 dependency: $((Get-Field $d 'MissingMods') -join ',') / $((Get-Field $d 'SuspectMods') -join ',')"

$d = Diagnose "Description: Mod loading error has occurred`nnet.minecraftforge.fml.common.LoaderException: java.lang.IllegalStateException: weird state"
Check ((Get-Field $d 'Detail') -match 'weird state') "exception line as detail: $((Get-Field $d 'Detail'))"

$d = Diagnose 'all is fine' 'Done (3.2s)! For help, type "help"'
Check (-not (Get-Prop $d 'Found')) 'healthy log is not a crash'
$d = Diagnose $null $null
Check (-not (Get-Prop $d 'Found')) 'null input is safe'

$jars = [string[]]@('create-1.20.1-0.5.1.jar', 'AlexsMobs-1.22.jar', 'geckolib-forge-1.20.1.jar', 'ab-1.0.jar', 'foo.jar.disabled')
$ids = [string[]]@('create', 'alexsmobs', 'ab', 'foo')
$match = (Get-ModelType 'CrashAnalyzer').GetMethod('MatchJars', $flags).Invoke($null, [object[]]@($jars, $ids))
Check ($match['create'] -contains 'create-1.20.1-0.5.1.jar') 'jar match by prefix'
Check ($match['alexsmobs'] -contains 'AlexsMobs-1.22.jar') 'jar match ignores case'
Check (-not $match.ContainsKey('ab') -and -not $match.ContainsKey('foo')) 'short ids and disabled files are not matched'

# --- Format des alertes --------------------------------------------------------------------------------
$event = New-Model 'AlertEvent'
Set-Field $event 'Server' 'Mon "Serveur"'
Set-Field $event 'Type' 'crash'
Set-Field $event 'Level' 'critical'
Set-Field $event 'Message' "ligne 1`nligne \2`t'quote'"
$discord = Invoke-Static 'AlertPayload' 'Build' @('https://discord.com/api/webhooks/123/abc', $event)
$json = $discord | ConvertFrom-Json
Check ($json.embeds[0].description -eq "ligne 1`nligne \2`t'quote'") 'discord message round-trips escaping'
Check ($json.embeds[0].color -eq 15158332) 'discord color for critical'
$generic = Invoke-Static 'AlertPayload' 'Build' @('http://127.0.0.1:9/hook', $event)
$json = $generic | ConvertFrom-Json
Check ($json.server -eq 'Mon "Serveur"' -and $json.type -eq 'crash' -and $json.level -eq 'critical' -and $json.time -match 'Z$') 'generic payload'
Check (Invoke-Static 'AlertPayload' 'IsDiscord' @('https://discord.com/api/webhooks/1/x')) 'discord detected'
Check (-not (Invoke-Static 'AlertPayload' 'IsDiscord' @('https://evil.example/api/webhooks/1/x'))) 'non-discord host not treated as discord'
Check (-not (Invoke-Static 'AlertPayload' 'IsDiscord' @('http://discord.com/api/webhooks/1/x'))) 'discord needs https'
Check (-not (Invoke-Static 'AlertPayload' 'IsValidUrl' @('ftp://x/y'))) 'ftp refused'
Check (-not (Invoke-Static 'AlertPayload' 'IsValidUrl' @('https://user:pw@host/x'))) 'credentials in URL refused'
Check (Invoke-Static 'AlertPayload' 'IsValidUrl' @('http://localhost:8080/bot')) 'http accepted'
Set-Field $event 'Message' ('x' * 5000)
$long = (Invoke-Static 'AlertPayload' 'Build' @('http://h/x', $event)) | ConvertFrom-Json
Check ($long.message.Length -le 1801) 'message truncated'

# --- Slack, Telegram et alertes de sauvegarde -----------------------------------------------------------
Set-Field $event 'Message' "ligne 1`nligne `"2`""
$slackUrl = 'https://hooks.slack.com/services/T000/B000/XXXX'
Check (Invoke-Static 'AlertPayload' 'IsSlack' @($slackUrl)) 'slack detected'
Check (-not (Invoke-Static 'AlertPayload' 'IsSlack' @('https://evil.example/services/T/B/X'))) 'non-slack host not treated as slack'
Check (-not (Invoke-Static 'AlertPayload' 'IsSlack' @('http://hooks.slack.com/services/T/B/X'))) 'slack needs https'
Check (-not (Invoke-Static 'AlertPayload' 'IsSlack' @('https://hooks.slack.com/other'))) 'slack needs the services path'
$slack = (Invoke-Static 'AlertPayload' 'Build' @($slackUrl, $event)) | ConvertFrom-Json
Check ($slack.text -match 'Mon "Serveur"' -and $slack.text -match 'ligne 1' -and $slack.text -match 'ligne "2"' -and $null -eq $slack.embeds) 'slack payload uses text'
$tgUrl = 'https://api.telegram.org/bot123456:ABC-def/sendMessage?chat_id=-100123'
Check (Invoke-Static 'AlertPayload' 'IsTelegram' @($tgUrl)) 'telegram detected'
$args1 = [object[]]@($tgUrl, $null)
$tgOk = (Get-ModelType 'AlertPayload').GetMethod('TelegramChatId', $flags).Invoke($null, $args1)
Check ($tgOk -and $args1[1] -eq '-100123') 'telegram chat id extracted'
foreach ($bad in 'https://api.telegram.org/bot1:A/sendMessage', 'https://api.telegram.org/bot1:A/sendMessage?chat_id=', 'http://api.telegram.org/bot1:A/sendMessage?chat_id=1', 'https://evil.example/bot1:A/sendMessage?chat_id=1', 'https://api.telegram.org/file/x?chat_id=1', 'https://api.telegram.org/bot1:A/getMe?chat_id=1', ('https://api.telegram.org/bot1:A/sendMessage?chat_id=' + ('9' * 65))) {
	Check (-not (Invoke-Static 'AlertPayload' 'IsTelegram' @($bad))) "telegram refused: $bad"
}
$tg = (Invoke-Static 'AlertPayload' 'Build' @($tgUrl, $event)) | ConvertFrom-Json
Check ($tg.chat_id -eq '-100123' -and $tg.text -match 'Mon "Serveur"' -and $tg.text -match 'ligne "2"') 'telegram payload has chat_id and text'
$other = (Invoke-Static 'AlertPayload' 'Build' @('https://example.com/hook', $event)) | ConvertFrom-Json
Check ($other.server -eq 'Mon "Serveur"' -and $null -eq $other.chat_id) 'other URLs keep the generic payload'
$settings = New-Model 'AlertSettings'
Check ((Get-Field $settings 'OnBackup') -eq $true) 'backup alerts are on by default'
Check ((Invoke-Static 'AlertCenter' 'Wants' @($settings, 'backup')) -and (Invoke-Static 'AlertCenter' 'Wants' @($settings, 'restore'))) 'backup and restore follow the backup option'
Set-Field $settings 'OnBackup' $false
Check ((-not (Invoke-Static 'AlertCenter' 'Wants' @($settings, 'backup'))) -and (-not (Invoke-Static 'AlertCenter' 'Wants' @($settings, 'restore')))) 'backup alerts can be disabled'
Check ((Invoke-Static 'AlertCenter' 'CooldownFor' @($settings, 'restore')) -eq [TimeSpan]::FromMinutes(1)) 'restore cooldown'

# --- Délai de répit -------------------------------------------------------------------------------------
Invoke-Static 'AlertCenter' 'ResetCooldowns'
$now = [DateTime]::UtcNow
$ten = [TimeSpan]::FromMinutes(10)
Check (Invoke-Static 'AlertCenter' 'CooldownPassed' @('k', $ten, $now)) 'first alert passes'
Check (-not (Invoke-Static 'AlertCenter' 'CooldownPassed' @('k', $ten, $now.AddMinutes(5)))) 'repeat within cooldown blocked'
Check (Invoke-Static 'AlertCenter' 'CooldownPassed' @('other', $ten, $now.AddMinutes(5))) 'other key unaffected'
Check (Invoke-Static 'AlertCenter' 'CooldownPassed' @('k', $ten, $now.AddMinutes(11))) 'passes after cooldown'

# --- Suivi d'état ---------------------------------------------------------------------------------------
$watcher = [Activator]::CreateInstance((Get-ModelType 'AlertWatcher'), $flags, $null, @('srv'), $null)
function Step($state) { ($watcher.GetType().GetMethod('OnState', $flags).Invoke($watcher, @($state))).ToString() }
Check ((Step 'MANAGED') -eq 'None') 'first observation is silent'
Check ((Step 'UNKNOWN') -eq 'None') 'unknown ignored'
Check ((Step 'STOPPED') -eq 'Stopped') 'running -> stopped detected'
Check ((Step 'STOPPED') -eq 'None') 'stopped stays silent'
Check ((Step 'MANAGED') -eq 'Started') 'stopped -> running detected'
Check ((Step 'EXTERNAL') -eq 'None') 'managed -> external silent'

# --- Réglages chiffrés et envoi HTTP réel --------------------------------------------------------------
$secret = 'http://127.0.0.1:0/secret-token-12345'
$port = Get-Random -Minimum 20000 -Maximum 40000
$hook = "http://127.0.0.1:$port/hook/"
$settings = New-Model 'AlertSettings'
Set-Field $settings 'Enabled' $true
$settings.GetType().GetProperty('Url', $flags).SetValue($settings, "http://127.0.0.1:$port/hook/secret-token-12345")
$store = Get-ModelType 'AlertCenter'
$store.GetField('SettingsPathOverride', $flags).SetValue($null, (Join-Path ([IO.Path]::GetTempPath()) ('alerts-test-' + [Guid]::NewGuid().ToString('N') + '\alerts.json')))
$store.GetMethod('Save', $flags).Invoke($null, @($settings)) | Out-Null
$file = $store.GetProperty('SettingsPath', $flags).GetValue($null)
Check ((Get-Content $file -Raw) -notmatch 'secret-token') 'webhook address not stored in clear text'
$reloaded = $store.GetMethod('Load', $flags).Invoke($null, @())
Check ($reloaded.GetType().GetProperty('Url', $flags).GetValue($reloaded) -match 'secret-token-12345') 'webhook address survives reload'
Check ((Get-Field $reloaded 'MemoryPercent') -eq 90 -and (Get-Field $reloaded 'OnCrash') -eq $true -and (Get-Field $reloaded 'OnStop') -eq $false) 'defaults applied after load'

$listener = New-Object Net.HttpListener
$listener.Prefixes.Add($hook)
$listener.Start()
try {
	Invoke-Static 'AlertCenter' 'ResetCooldowns'
	$pending = $listener.GetContextAsync()
	Invoke-Static 'AlertCenter' 'Notify' @('srv', 'crash', 'critical', 'Le serveur a planté', $null)
	Check ($pending.Wait(8000)) 'webhook received the crash alert'
	$context = $pending.Result
	$contentType = [string]$context.Request.ContentType
	$body = (New-Object IO.StreamReader($context.Request.InputStream, [Text.Encoding]::UTF8)).ReadToEnd()
	$context.Response.StatusCode = 204
	$context.Response.Close()
	$received = $body | ConvertFrom-Json
	Check ($received.server -eq 'srv' -and $received.type -eq 'crash' -and $received.message -eq 'Le serveur a planté') 'webhook payload content'
	Check ($contentType -match 'application/json') "content type: $contentType"

	# Le même événement dans le délai de répit n'est pas renvoyé.
	$pending = $listener.GetContextAsync()
	Invoke-Static 'AlertCenter' 'Notify' @('srv', 'crash', 'critical', 'again', $null)
	Check (-not $pending.Wait(1500)) 'repeat crash alert suppressed by cooldown'

	# Un type désactivé n'est pas envoyé.
	Invoke-Static 'AlertCenter' 'Notify' @('srv', 'stop', 'info', 'stopped', $null)
	Check (-not $pending.Wait(1500)) 'disabled alert type not sent'

	# Un récepteur en erreur ne bloque ni ne plante l'appelant, et le message d'erreur ne fuit pas l'adresse.
	$pending.Wait(100) | Out-Null
	$failEvent = New-Model 'AlertEvent'
	$outcome = Invoke-Static 'AlertCenter' 'Send' @('http://127.0.0.1:1/unreachable-secret', $failEvent)
	Check ((-not $outcome.Item1) -and $outcome.Item2 -notmatch 'unreachable-secret') 'unreachable receiver handled without leaking the address'
} finally { $listener.Stop(); $listener.Close() }

if (Test-Path $file) { Remove-Item (Split-Path $file) -Recurse -Force }

# --- Lecture/désactivation sur le disque émulé (aucune donnée réelle) ---------------------------------
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Alerts-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
	$paths = Get-ModelType 'AppDataPaths'
	foreach ($name in 'Root', 'Temporary', 'Settings', 'Logs', 'ApplicationLogs', 'SshKeys', 'WindowsServers', 'UbuntuDownloads', 'UbuntuLogExports', 'WindowsLogExports') {
		$paths.GetField($name, $flags).SetValue($null, (Join-Path $fixture $name))
	}
	(Get-ModelType 'HostMode').GetProperty('IsLocal', $flags).SetValue($null, $true)
	$sftp = (Get-ModelType 'SftpClient').GetConstructors([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object { $_.GetParameters().Count -eq 3 } | ForEach-Object { $_.Invoke(@('localhost', 'local', 'x')) }
	$sftp.Connect()
	$remote = '/home/fixture/srv'
	$disk = Invoke-Static 'HostMode' 'ToWindows' @($remote)
	Check ($disk.StartsWith($fixture, 'OrdinalIgnoreCase')) 'fixture isolated from real server folders'
	foreach ($sub in 'crash-reports', 'logs', 'mods') { [IO.Directory]::CreateDirectory((Join-Path $disk $sub)) | Out-Null }
	[IO.File]::WriteAllText((Join-Path $disk 'mods\create-1.0.jar'), 'x')
	$analyzer = Get-ModelType 'CrashAnalyzer'
	$stopKind = { param($result) $result.Item1.ToString() }

	# Arrêt normal : « Stopping server » dans le journal.
	[IO.File]::WriteAllText((Join-Path $disk 'logs\latest.log'), "[Server thread/INFO]: Done (3s)!`n[Server thread/INFO]: Stopping server`n")
	$result = $analyzer.GetMethod('ClassifyStop', $flags).Invoke($null, @($sftp, $remote, [DateTime]::UtcNow))
	Check ((& $stopKind $result) -eq 'Clean') 'clean stop recognised'

	# Arrêt brutal : pas de « Stopping server ».
	[IO.File]::WriteAllText((Join-Path $disk 'logs\latest.log'), "[Server thread/INFO]: Done (3s)!`n[Server thread/INFO]: player joined`n")
	$result = $analyzer.GetMethod('ClassifyStop', $flags).Invoke($null, @($sftp, $remote, [DateTime]::UtcNow))
	Check ((& $stopKind $result) -eq 'Crash') 'abrupt stop treated as a crash'

	# Rapport récent : diagnostic du rapport.
	[IO.File]::WriteAllText((Join-Path $disk 'crash-reports\crash-2024-01-01_00.00.00-server.txt'), "Description: Exception ticking world`n-- Entity being ticked --`n`tEntity Type: create:contraption (x)`n")
	$result = $analyzer.GetMethod('ClassifyStop', $flags).Invoke($null, @($sftp, $remote, [DateTime]::UtcNow))
	Check ((& $stopKind $result) -eq 'Crash' -and (Get-Field $result.Item2 'Cause') -eq 'ticking') 'recent crash report analysed'
	Check ((Get-Field $result.Item2 'SuspectMods') -contains 'create') 'suspect mod found from the report'
	$reports = $analyzer.GetMethod('ListReports', $flags).Invoke($null, @($sftp, $remote))
	Check ($reports.Count -eq 1) 'crash report listed'

	# Désactivation / réactivation réversibles, noms piégés refusés.
	$folder = $analyzer.GetMethod('ModsFolder', $flags).Invoke($null, @($sftp, $remote))
	Check ($folder -eq "$remote/mods") 'mods folder located'
	$analyzer.GetMethod('DisableJar', $flags).Invoke($null, @($sftp, $folder, 'create-1.0.jar')) | Out-Null
	Check ((Test-Path (Join-Path $disk 'mods\create-1.0.jar.disabled')) -and -not (Test-Path (Join-Path $disk 'mods\create-1.0.jar'))) 'jar renamed to .disabled'
	$analyzer.GetMethod('EnableJar', $flags).Invoke($null, @($sftp, $folder, 'create-1.0.jar.disabled')) | Out-Null
	Check ((Test-Path (Join-Path $disk 'mods\create-1.0.jar')) -and -not (Test-Path (Join-Path $disk 'mods\create-1.0.jar.disabled'))) 'jar re-enabled'
	foreach ($bad in '../evil.jar', 'sub\evil.jar', 'notajar.txt') {
		$rejected = $false
		try { $analyzer.GetMethod('DisableJar', $flags).Invoke($null, @($sftp, $folder, $bad)) | Out-Null } catch { $rejected = $true }
		Check $rejected "unsafe file name refused: $bad"
	}
} finally {
	(Get-ModelType 'HostMode').GetProperty('IsLocal', $flags).SetValue($null, $false)
	Remove-Item $fixture -Recurse -Force -ErrorAction SilentlyContinue
}
"Alerts tests: $results checks passed."
