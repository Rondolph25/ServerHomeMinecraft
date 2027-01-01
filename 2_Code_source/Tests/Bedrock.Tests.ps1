param([Parameter(Mandatory = $true)][string]$AssemblyPath, [switch]$SkipNetwork)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')

$sha = 'a' * 64
function Build($project, $version, $build, $name, $hash) {
	'{"project_id":"' + $project + '","version":"' + $version + '","build":' + $build + ',"channel":"STABLE","downloads":{"spigot":{"name":"' + $name + '","sha256":"' + $hash + '"},"fabric":{"name":"x.jar","sha256":"' + $hash + '"}}}'
}

# --- Reponse de l'API GeyserMC -----------------------------------------------------------------------
$info = Invoke-Static 'BedrockCrossplay' 'ParseBuild' @((Build 'geyser' '2.9.0' 1000 'Geyser-Spigot.jar' $sha), 'geyser')
Check ($info.Version -eq '2.9.0' -and $info.Build -eq 1000) 'build parsed'
Check ($info.Downloads['spigot'].Name -eq 'Geyser-Spigot.jar' -and $info.Downloads['spigot'].Sha256 -eq $sha) 'spigot download parsed'
$flood = Invoke-Static 'BedrockCrossplay' 'ParseBuild' @((Build 'floodgate' '2.2.4' 120 'floodgate-spigot.jar' $sha), 'floodgate')
Check ($flood.Downloads['spigot'].Name -eq 'floodgate-spigot.jar') 'floodgate build parsed'
$bad = @(
	(Build 'floodgate' '2.9.0' 1000 'Geyser-Spigot.jar' $sha),
	(Build 'geyser' '2.9.0 x' 1000 'Geyser-Spigot.jar' $sha),
	(Build 'geyser' '2.9.0' 0 'Geyser-Spigot.jar' $sha),
	(Build 'geyser' '2.9.0' 1000 '../evil.jar' $sha),
	(Build 'geyser' '2.9.0' 1000 'Geyser-Spigot.exe' $sha),
	(Build 'geyser' '2.9.0' 1000 'Geyser-Spigot.jar' 'abc'),
	(Build 'geyser' '2.9.0' 1000 'Geyser-Spigot.jar' ('g' * 64)),
	'{"project_id":"geyser","version":"2.9.0","build":5,"downloads":{"fabric":{"name":"x.jar","sha256":"' + $sha + '"}}}',
	'{"project_id":"geyser","version":"2.9.0","build":5}',
	'not json', '', '[]'
)
foreach ($json in $bad) { Check ($null -ne (Throws { Invoke-Static 'BedrockCrossplay' 'ParseBuild' @($json, 'geyser') })) "bad API answer refused: [$json]" }
Check ($null -ne (Throws { Invoke-Static 'BedrockCrossplay' 'ParseBuild' @($null, 'geyser') })) 'null API answer refused'

# --- config.yml de Geyser ----------------------------------------------------------------------------
$yaml = "bedrock:`n  address: 0.0.0.0`n  port: 19133`n  clone-remote-port: false`nremote:`n  address: auto`n  port: 25565`n  auth-type: online # comment`n  use-proxy-protocol: false`n"
Check ((Invoke-Static 'BedrockCrossplay' 'ReadAuthType' @($yaml)) -eq 'online') 'auth-type read'
Check ((Invoke-Static 'BedrockCrossplay' 'ReadBedrockPort' @($yaml)) -eq 19133) 'bedrock port read (not the remote port)'
$updated = Invoke-Static 'BedrockCrossplay' 'WithFloodgateAuth' @($yaml)
Check ($updated -eq $yaml.Replace('auth-type: online', 'auth-type: floodgate')) 'only the auth-type value changes, comment kept'
Check ((Invoke-Static 'BedrockCrossplay' 'WithFloodgateAuth' @($updated)) -eq $updated) 'already floodgate: unchanged'
foreach ($quoted in 'auth-type: "online"', "auth-type: 'offline'", "  auth-type:   online") {
	$r = Invoke-Static 'BedrockCrossplay' 'WithFloodgateAuth' @("remote:`r`n$quoted`r`nother: 1`r`n")
	Check ($r -match 'auth-type:\s+floodgate\r\nother: 1') "quoted or spaced value replaced: [$quoted]"
}
Check ($null -eq (Invoke-Static 'BedrockCrossplay' 'WithFloodgateAuth' @("remote:`n  port: 1`n"))) 'missing auth-type returns null'
Check ($null -eq (Invoke-Static 'BedrockCrossplay' 'WithFloodgateAuth' @($null))) 'null config returns null'
Check ((Invoke-Static 'BedrockCrossplay' 'ReadBedrockPort' @("remote:`n  port: 1`n")) -eq 19132) 'default port without bedrock section'
Check ((Invoke-Static 'BedrockCrossplay' 'ReadBedrockPort' @("bedrock:`n  port: 99999`n")) -eq 19132) 'out-of-range port falls back to default'
Check ((Invoke-Static 'BedrockCrossplay' 'ReadBedrockPort' @($null)) -eq 19132) 'null config: default port'
Check ((Invoke-Static 'BedrockCrossplay' 'ReadAuthType' @($null)) -eq $null) 'null config: no auth type'

# --- Installation : refus avant toute connexion -----------------------------------------------------
$plugins = T 'Form_Plugins'
foreach ($name in '../x.jar', 'x.txt', 'a b.jar', '') {
	$message = Throws { $plugins.GetMethod('InstallVerifiedPluginAsync', $flags).Invoke($null, @('/home/u/VosServeurs/s', 'C:\nope.jar', $name, 'Geyser-Spigot', '1', $null)).GetAwaiter().GetResult() }
	Check ($message -match 'Invalid plugin filename') "bad filename refused: [$name]"
}

# --- Formulaire --------------------------------------------------------------------------------------
$dialog = [Activator]::CreateInstance((T 'BedrockDialog'), $flags, $null, @('', ''), $null)
try {
	Check ($dialog.Text.Length -gt 0) 'dialog created'
	Check (-not $dialog.GetType().GetField('install', $flags).GetValue($dialog).Enabled) 'install disabled without a server'
	Check (-not $dialog.GetType().GetField('authenticate', $flags).GetValue($dialog).Enabled) 'sign-in button disabled before inspection'
}
finally { $dialog.Dispose() }
$state = [Activator]::CreateInstance((T 'BedrockState'), $true)
function SetField($o, $n, $v) { $o.GetType().GetField($n, $flags).SetValue($o, $v) }
SetField $state 'Geyser' $true
$text = Invoke-Static 'BedrockDialog' 'Describe' @($state)
Check ($text -match 'Geyser: installed' -and $text -match 'Floodgate: not installed' -and $text -match 'not created yet') 'state description without config'
SetField $state 'GeyserConfigFound' $true; SetField $state 'AuthType' 'floodgate'; SetField $state 'Port' 19133
$text = Invoke-Static 'BedrockDialog' 'Describe' @($state)
Check ($text -match 'Sign-in mode: floodgate' -and $text -match '19133') 'state description with config'

# --- Vrai service GeyserMC (lecture seule) -----------------------------------------------------------
if (-not $SkipNetwork) {
	foreach ($project in 'geyser', 'floodgate') {
		try {
			$json = (Invoke-WebRequest -UseBasicParsing "https://download.geysermc.org/v2/projects/$project/versions/latest/builds/latest").Content
		}
		catch { Write-Host "network check skipped for ${project}: $($_.Exception.Message)"; continue }
		$live = Invoke-Static 'BedrockCrossplay' 'ParseBuild' @($json, $project)
		Check ($live.Downloads['spigot'].Name -match '\.jar$') "live GeyserMC answer accepted: $project $($live.Version) build $($live.Build)"
	}
}

Write-Host "Bedrock tests: $results/$results OK"
