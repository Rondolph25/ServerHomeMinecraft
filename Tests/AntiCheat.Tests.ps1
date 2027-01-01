param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function Get-ModelType($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function New-Model($name) { [Activator]::CreateInstance((Get-ModelType $name), $true) }
function Get-MemberValue($object, $name) {
	$field = $object.GetType().GetField($name, $flags)
	if ($field) { return $field.GetValue($object) }
	$object.GetType().GetProperty($name, $flags).GetValue($object, $null)
}
function Invoke-Model($object, $name, [object[]]$arguments = @()) {
	$object.GetType().GetMethod($name, $flags).Invoke($object, $arguments)
}
function Assert($condition, $message) { if (-not $condition) { throw $message } }
function Reject([scriptblock]$action, $message) {
	$rejected = $false
	try { & $action | Out-Null } catch {
		$failure = $_.Exception
		while ($failure.InnerException) { $failure = $failure.InnerException }
		if ($failure -isnot [IO.InvalidDataException] -and $failure -isnot [Runtime.Serialization.SerializationException] -and
			$failure -isnot [IO.IOException] -and $failure -isnot [InvalidOperationException]) { throw }
		$rejected = $true
	}
	Assert $rejected $message
}
$origin = [DateTime]::UtcNow
$session = [Guid]::NewGuid().ToString('D')
function Snapshot([long]$sequence, [double]$value = 11, [double]$seconds = 2, [long]$ticks = 40) {
	$sample = New-Model 'AntiCheatSample'
	$sample.Uuid = '11111111-1111-1111-1111-111111111111'
	$sample.Name = 'TestPlayer'
	$sample.CapturedUtc = $origin.AddSeconds($sequence * 2).ToString('o')
	$sample.Sequence = $sequence
	$sample.Seconds = $seconds
	$sample.Ticks = $ticks
	$sample.HorizontalSpeed = $value
	$sample.ElytraSpeed = $value
	$sample.HitsPerSecond = $value
	$sample.MovementAvailable = $true
	$sample.CombatAvailable = $true
	$sample.ElytraAvailable = $true
	$sample.Exempt = $false
	$sample.Context = 'fixture'
	$snapshot = New-Model 'AntiCheatSnapshot'
	$snapshot.Schema = 1
	$snapshot.Source = 'fixture'
	$snapshot.Session = $session
	$snapshot.GeneratedUtc = $sample.CapturedUtc
	$listType = ([Collections.Generic.List``1]).MakeGenericType((Get-ModelType 'AntiCheatSample'))
	$snapshot.Players = [Activator]::CreateInstance($listType)
	$snapshot.Players.Add($sample)
	$snapshot
}
function Engine([double]$limit = 10) {
	$state = New-Model 'AntiCheatState'
	$state.Rules.Movement = $limit
	$state.Rules.Combat = $limit
	$state.Rules.Elytra = $limit
	(Get-ModelType 'AntiCheatEngine').GetConstructors($flags)[0].Invoke(@($state))
}
function Accept($engine, $snapshot) {
	Invoke-Model $engine 'Accept' @($snapshot, [DateTime]::Parse($snapshot.GeneratedUtc).ToUniversalTime())
}
function Alerts($engine) { ,(Get-MemberValue (Get-MemberValue $engine 'State') 'Alerts') }
$engine = Engine
Assert (-not (Accept $engine (Snapshot 1))) 'First interval triggered an alert.'
Assert (-not (Accept $engine (Snapshot 2))) 'Second interval triggered an alert.'
Assert (Accept $engine (Snapshot 3)) 'Third consecutive violation failed to trigger.'
Assert ((Alerts $engine).Count -eq 3) 'Three configured metrics should produce three distinct alerts.'
Assert ((Alerts $engine)[0].Decision -eq 'pending') 'Detection made a human verdict.'
Assert ((Alerts $engine)[0].Limit -eq 10 -and (Alerts $engine)[0].Sample.HorizontalSpeed -eq 11) 'Evidence threshold/value was not preserved.'
Accept $engine (Snapshot 4) | Out-Null
Assert ((Alerts $engine).Count -eq 3) 'Pending alerts were duplicated.'
$engine = Engine 0
1..5 | ForEach-Object { Accept $engine (Snapshot $_) | Out-Null }
Assert ((Alerts $engine).Count -eq 0) 'Disabled rules produced alerts.'
$engine = Engine
1..5 | ForEach-Object { Accept $engine (Snapshot $_ 10) | Out-Null }
Assert ((Alerts $engine).Count -eq 0) 'Equality triggered a strict threshold.'
$engine = Engine
1..5 | ForEach-Object { Accept $engine (Snapshot 1) | Out-Null }
Assert ((Alerts $engine).Count -eq 0) 'Repeated snapshot accumulated evidence.'
$engine = Engine
foreach ($seq in @(1, 3, 5, 7)) { Accept $engine (Snapshot $seq) | Out-Null }
Assert ((Alerts $engine).Count -eq 0) 'Missing intervals did not break the streak.'
$engine = Engine
foreach ($seq in 1..5) { Accept $engine (Snapshot $seq 11 2 30) | Out-Null }
Assert ((Alerts $engine).Count -eq 0) 'Lagged intervals produced an alert.'
$engine = Engine
foreach ($seq in 1..5) { $s = Snapshot $seq; $s.Players[0].Exempt = $true; Accept $engine $s | Out-Null }
Assert ((Alerts $engine).Count -eq 0) 'Exempt contexts produced an alert.'
$engine = Engine
foreach ($seq in 1..5) {
	$s = Snapshot $seq
	$s.Players[0].MovementAvailable = $false
	$s.Players[0].CombatAvailable = $false
	$s.Players[0].ElytraAvailable = $false
	Accept $engine $s | Out-Null
}
Assert ((Alerts $engine).Count -eq 0) 'Unavailable telemetry produced an alert.'
$engine = Engine
Accept $engine (Snapshot 1) | Out-Null
Accept $engine (Snapshot 2) | Out-Null
$s = Snapshot 3; $s.Session = [Guid]::NewGuid().ToString('D'); Accept $engine $s | Out-Null
Assert ((Alerts $engine).Count -eq 0) 'Server restart retained an evidence streak.'
$s = Snapshot 1
Reject { Invoke-Model $s 'Validate' @($origin.AddSeconds(30)) } 'Stale snapshot was accepted.'
$s = Snapshot 1; $s.Players[0].HorizontalSpeed = [double]::NaN
Reject { Invoke-Model $s 'Validate' @($origin) } 'NaN was accepted.'
$s = Snapshot 1; $s.Players.Add($s.Players[0])
Reject { Invoke-Model $s 'Validate' @($origin) } 'Duplicate UUID was accepted.'
$s = Snapshot 1; $s.Players[0].Uuid = '../not-a-uuid'
Reject { Invoke-Model $s 'Validate' @($origin) } 'Invalid UUID was accepted.'
$s = Snapshot 1; $s.Schema = 2
Reject { Invoke-Model $s 'Validate' @($origin) } 'Unsupported schema was accepted.'
$s = Snapshot 1; $s.Players[0].CapturedUtc = $origin.AddSeconds(-20).ToString('o')
Reject { Invoke-Model $s 'Validate' @($origin) } 'Inconsistent sample timestamp was accepted.'
$json = '{"schema":1,"source":"fixture","session":"11111111-1111-1111-1111-111111111111","generatedUtc":"2026-01-01T00:00:00Z","players":[{"uuid":"11111111-1111-1111-1111-111111111111","name":"TestPlayer"}]}'
$decode = (Get-ModelType 'AntiCheatEndpoint').GetMethod('Decode', $flags).MakeGenericMethod((Get-ModelType 'AntiCheatSnapshot'))
Reject { $decode.Invoke($null, @(,[Text.Encoding]::UTF8.GetBytes($json))) } 'Missing required measurements became zero defaults.'
$kickParser = (Get-ModelType 'PlayerHistory').GetMethod('TryReadKick', $flags)
$kickArgs = [object[]]@('Kicked TestPlayer: Repeated spam', $null, $null)
Assert ($kickParser.Invoke($null, $kickArgs)) 'Confirmed vanilla kick not recognized.'
Assert ($kickArgs[1] -eq 'TestPlayer' -and $kickArgs[2] -eq 'Repeated spam') 'Kick player/reason lost.'
foreach ($line in @('TestPlayer lost connection: Disconnected', 'Admin issued server command: /kick TestPlayer spam', 'Kicked Bad Name: spam')) {
	Assert (-not $kickParser.Invoke($null, [object[]]@([string]$line, $null, $null))) 'Unconfirmed command or disconnect classified as kick.'
}
$help = Get-ModelType 'ExtensionHelp'
foreach ($extension in @('Chunky', 'WorldEdit', 'EssentialsX', 'Axiom', 'spark', 'CoreProtect', 'GrimAC')) {
	$description = $help.GetMethod('Description', $flags).Invoke($null, @([string]$extension))
	Assert ($description.Length -gt 60) ('Missing useful extension description: ' + $extension)
}
$plugins = Get-ModelType 'Form_Plugins'
$projectId = $plugins.GetMethod('RecommendedProjectId', $flags)
Assert ($projectId.Invoke($null, @('CoreProtect')) -ceq 'Lu3KuzdV') 'CoreProtect official project ID mismatch.'
Assert ($projectId.Invoke($null, @('GrimAC')) -ceq 'LJNGWSvH') 'GrimAC official project ID mismatch.'
$versionType = Get-ModelType 'ModrinthVersion'
$listType = [Collections.Generic.List``1].MakeGenericType($versionType)
$serializer = New-Object Runtime.Serialization.Json.DataContractJsonSerializer($listType)
$versionJson = '[{"project_id":"LJNGWSvH","version_type":"release","date_published":"2026-01-01T00:00:00Z","game_versions":["1.21.1"],"loaders":["paper"],"dependencies":[],"files":[{"primary":true,"filename":"grimac.jar"}]}]'
$stream = New-Object IO.MemoryStream(,[Text.Encoding]::UTF8.GetBytes($versionJson))
try { $versions = $serializer.ReadObject($stream) } finally { $stream.Dispose() }
$select = $plugins.GetMethod('SelectRecommendedVersion', $flags)
Assert ($null -ne $select.Invoke($null, @($versions.psobject.BaseObject, 'LJNGWSvH', 'paper', '1.21.1', $false))) 'Compatible stable GrimAC release rejected.'
foreach ($args in @(@('Lu3KuzdV', 'paper', '1.21.1'), @('LJNGWSvH', 'forge', '1.21.1'), @('LJNGWSvH', 'paper', '1.20.1'))) {
	Assert ($null -eq $select.Invoke($null, @($versions.psobject.BaseObject, $args[0], $args[1], $args[2], $false))) 'Wrong project, loader or Minecraft version accepted.'
}
$versions[0].VersionType = 'alpha'
Assert ($null -eq $select.Invoke($null, @($versions.psobject.BaseObject, 'LJNGWSvH', 'paper', '1.21.1', $false))) 'Alpha GrimAC selected automatically.'
$versions[0].VersionType = 'release'
$dependency = New-Model 'ModrinthDependency'; $dependency.Type = 'required'; $versions[0].Dependencies.Add($dependency)
Assert ($null -eq $select.Invoke($null, @($versions.psobject.BaseObject, 'LJNGWSvH', 'paper', '1.21.1', $false))) 'Unverified required dependency accepted.'
$installer = Get-ModelType 'AntiCheatInstallation'
$bundled = $installer.GetMethod('BundledCollector', $flags)
$inspectCollector = $installer.GetMethod('Inspect', $flags)
[string]$collectorDirectory = Join-Path (Split-Path $assembly.Location) 'AntiCheatCollectors'
foreach ($artifact in Get-ChildItem -LiteralPath $collectorDirectory -Filter 'serverhome-anticheat-*.jar' -File) {
	$collector = $inspectCollector.Invoke($null, @(,[IO.File]::ReadAllBytes($artifact.FullName)))
	$collectorType = $collector.GetType()
	$targetVersion = $collectorType.GetField('Minecraft', $flags).GetValue($collector)
	$supportedVersions = $collectorType.GetField('Versions', $flags).GetValue($collector)
	Assert (@($supportedVersions).Count -ge 1 -and $supportedVersions -contains $targetVersion) ('Invalid declared compatibility list: ' + $artifact.Name)
	Assert (@($supportedVersions | Where-Object { $_ -eq '1.19.4' }).Count -eq 0) ('Unsupported legacy version declared: ' + $artifact.Name)
}
foreach ($loader in @('paper', 'spigot', 'purpur', 'fabric', 'forge', 'neoforge')) {
	$expected = if ($loader -eq 'spigot' -or $loader -eq 'purpur') { 'paper' } else { $loader }
	$selected = $bundled.Invoke($null, @([string]$collectorDirectory, [string]$loader, '1.21.1'))
	Assert ([IO.Path]::GetFileName($selected) -eq ('serverhome-anticheat-' + $expected + '-1.21.1.jar')) 'Automatic collector selection chose the wrong jar.'
}
$findCollector = $installer.GetMethod('FindBundledCollector', $flags)
foreach ($loader in @('paper', 'fabric', 'forge')) {
	Assert ($null -ne $findCollector.Invoke($null, @([string]$collectorDirectory, [string]$loader, '1.20.1'))) ('1.20.1 collector missing: ' + $loader)
}
$compatibility = $installer.GetMethod('BundledCompatibilityError', $flags)
$refusal = $compatibility.Invoke($null, @('forge', '1.19.4'))
Assert ($refusal.Contains('forge') -and $refusal.Contains('1.19.4')) 'Expected compatibility refusal did not explain the detected version.'
Assert ($null -ne $installer.GetMethod('FindBundledCollector', $flags).Invoke($null, @([string]$collectorDirectory, 'forge', '1.21.1'))) 'Compatible Forge rejected by preflight.'
Assert ($null -ne $compatibility.Invoke($null, @('vanilla', '1.21.1'))) 'Unsupported loader passed preflight.'
Reject { $bundled.Invoke($null, @($collectorDirectory, 'vanilla', '1.21.1')) } 'Automatic installation accepted vanilla.'
Reject { $bundled.Invoke($null, @($collectorDirectory, 'paper', '1.19.4')) } 'Automatic installation accepted a version outside the requested range.'
Reject { $bundled.Invoke($null, @([string](Join-Path $collectorDirectory 'absent-fixture'), 'paper', '1.21.1')) } 'Missing bundled jar was silently accepted.'
Add-Type -AssemblyName System.IO.Compression
$jarStream = New-Object IO.MemoryStream
$archive = New-Object IO.Compression.ZipArchive($jarStream, [IO.Compression.ZipArchiveMode]::Create, $true)
try {
	foreach ($pair in @(@('serverhome-collector.properties', "schema=1`nloader=forge`nminecraft=1.21.1`n"), @('META-INF/mods.toml', 'modId="serverhome-anticheat"'))) {
		$entry = $archive.CreateEntry($pair[0])
		$entryStream = $entry.Open()
		try { $bytes = [Text.Encoding]::UTF8.GetBytes($pair[1]); $entryStream.Write($bytes, 0, $bytes.Length) } finally { $entryStream.Dispose() }
	}
} finally { $archive.Dispose() }
try {
	$unqualifiedJar = $jarStream.ToArray()
	Reject { $installer.GetMethod('Loader', $flags).Invoke($null, @(,$unqualifiedJar)) } 'Unqualified Forge mixins were accepted for installation.'
} finally { $jarStream.Dispose() }
$runtimeValidator = $installer.GetMethod('ValidateRuntimeForVersions', $flags)
foreach ($mc in @('1.20.1', '1.21.11', '26.4.1', '27.0.1')) {
	$log = 'Loading Minecraft ' + $mc + " with Fabric Loader 0.16.10`nStarting minecraft server version " + $mc + "`n"
	$actual = $runtimeValidator.Invoke($null, @([string]$log, 'fabric', [string[]]@([string]$mc)))
	Assert ($actual -ceq $mc) 'Exact multi-version runtime check failed.'
	Reject { $runtimeValidator.Invoke($null, @([string]$log, 'fabric', [string[]]@('1.21.1'))) } 'A neighboring Minecraft release was accepted.'
	Reject { $runtimeValidator.Invoke($null, @([string]$log, 'forge', [string[]]@([string]$mc))) } 'A wrong loader was accepted.'
}
$multiJarDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-CollectorMatrix-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($multiJarDirectory) | Out-Null
function Write-MatrixJar([string]$name, [string]$marker) {
	$stream = [IO.File]::Create((Join-Path $multiJarDirectory $name))
	$zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
	try {
		foreach ($pair in @(@('serverhome-collector.properties', $marker), @('plugin.yml', 'name: serverhome'))) {
			$entry = $zip.CreateEntry($pair[0]); $output = $entry.Open()
			try { $bytes = [Text.Encoding]::UTF8.GetBytes($pair[1]); $output.Write($bytes, 0, $bytes.Length) } finally { $output.Dispose() }
		}
	} finally { $zip.Dispose(); $stream.Dispose() }
}
try {
	Write-MatrixJar 'serverhome-anticheat-paper-multi.jar' "schema=1`nloader=paper`nminecraft=1.20.1`nminecraftVersions=1.20.1,1.21.1,26.4.1,27.0.1"
	$find = $installer.GetMethod('FindBundledCollector', $flags)
	Assert ($null -ne $find.Invoke($null, @([string]$multiJarDirectory, 'spigot', '26.4.1'))) 'Explicit supported version was not selected.'
		Assert ($null -ne $find.Invoke($null, @([string]$multiJarDirectory, 'paper', '27.0.1'))) 'A future explicitly declared version was rejected.'
	Assert ($null -eq $find.Invoke($null, @([string]$multiJarDirectory, 'paper', '1.21.2'))) 'Undeclared intermediate version was guessed compatible.'
	Assert ($null -eq $find.Invoke($null, @([string]$multiJarDirectory, 'forge', '1.20.1'))) 'Cross-loader jar was selected.'
	Write-MatrixJar 'serverhome-anticheat-paper-1.21.1.jar' "schema=1`nloader=paper`nminecraft=1.21.1"
	$chosen = $find.Invoke($null, @([string]$multiJarDirectory, 'paper', '1.21.1'))
	Assert ([IO.Path]::GetFileName($chosen) -ceq 'serverhome-anticheat-paper-1.21.1.jar') 'Exact build did not take precedence.'
	Write-MatrixJar 'serverhome-anticheat-invalid.jar' "schema=1`nloader=paper`nminecraft=1.20.1`nminecraftVersions=1.20.1,*"
	Reject { $find.Invoke($null, @([string]$multiJarDirectory, 'paper', '1.20.1')) } 'Wildcard compatibility was accepted.'
} finally {
	foreach ($file in [IO.Directory]::EnumerateFiles($multiJarDirectory)) { [IO.File]::Delete($file) }
	[IO.Directory]::Delete($multiJarDirectory)
}
foreach ($loader in @('paper', 'fabric', 'forge', 'neoforge')) {
	$start = "[Server thread/INFO]: Starting minecraft server version 1.21.1`n"
	$line = switch ($loader) {
		paper { 'This server is running Paper version 1.21.1' }
		fabric { 'Loading Minecraft 1.21.1 with Fabric Loader 0.16.9' }
		forge { 'net.minecraftforge.fml.ModLoader' }
		neoforge { 'net.neoforged.fml.ModLoader' }
	}
	$installer.GetMethod('ValidateRuntime', $flags).Invoke($null, @(($line + "`n" + $start + $line), $loader))
	Reject { $installer.GetMethod('ValidateRuntime', $flags).Invoke($null, @(($start.Replace('1.21.1', '1.20.1') + $line), $loader)) } "Wrong Minecraft version accepted: $loader"
}
$installer.GetMethod('ValidateRuntime', $flags).Invoke($null, @("Starting minecraft server version 1.20.1`nStopping server`nLoading Minecraft 1.21.1 with Fabric Loader 0.16.9`nStarting minecraft server version 1.21.1`n", 'fabric'))
Reject { $installer.GetMethod('ValidateRuntime', $flags).Invoke($null, @("This server is running Paper version 1.21.1`nStarting minecraft server version 1.21.1`nStopping server`nStarting minecraft server version 1.21.1`n", 'paper')) } 'Old session falsely proved a plugin loader.'
'Anti-cheat engine, required schema, thresholds, freshness and four runtime selectors passed.'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-AntiCheat-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$paths = Get-ModelType 'AppDataPaths'
$paths.GetField('Settings', $flags).SetValue($null, $fixture)
$paths.GetField('ApplicationLogs', $flags).SetValue($null, $fixture)
$paths.GetField('Root', $flags).SetValue($null, $fixture) # HostMode.HostRoot en dépend : rien ne doit être écrit à côté de powershell.exe
$connection = Get-ModelType 'Form_connection'
$connection.GetField('IP', $flags).SetValue($null, '127.0.0.1')
$connection.GetField('Nom_serveur', $flags).SetValue($null, 'fixture')
$connection.GetField('MotDePasseGlobal', $flags).SetValue($null, 'fixture-only')
# Le mode local émule SFTP sur disque : le test n'a donc besoin d'aucun serveur SSH (sans appeler EnterLocal, qui crée une tâche planifiée).
(Get-ModelType 'HostMode').GetProperty('IsLocal', $flags).SetValue($null, $true)
[IO.Directory]::CreateDirectory((Get-ModelType 'HostMode').GetMethod('ToWindows', $flags).Invoke($null, @('/home/fixture'))) | Out-Null
$endpoint = (Get-ModelType 'AntiCheatEndpoint').GetConstructors($flags)[0].Invoke(@('/home/fixture/VosServeurs/fixture'))
$monitor = $null; $second = $null; $dialog = $null
try {
	$monitor = (Get-ModelType 'AntiCheatMonitor').GetConstructors($flags)[0].Invoke(@($endpoint))
	$rules = New-Model 'AntiCheatRules'; $rules.Movement = 10
	Invoke-Model $monitor 'Configure' @($rules)
	$engine = Get-MemberValue $monitor 'Engine'
	foreach ($seq in 1..3) { Accept $engine (Snapshot $seq) | Out-Null }
	$alert = (Alerts $engine)[0]
	Assert ($alert.Evidence.Count -eq 3 -and ($alert.Evidence.Sequence -join ',') -eq '1,2,3') 'Measured evidence intervals were not preserved.'
	$names = New-Object 'Collections.Generic.Dictionary[string,string]'
	$names.Add('RenamedPlayer', $alert.Sample.Uuid)
	$names.Add('TestPlayer', '22222222-2222-2222-2222-222222222222')
	Invoke-Model $monitor 'SetKnownPlayers' @($names.psobject.BaseObject)
	Assert (Invoke-Model $monitor 'Flagged' @('RenamedPlayer')) 'UUID-based suspicion was lost after rename.'
	Assert (-not (Invoke-Model $monitor 'Flagged' @('TestPlayer'))) 'A reused name inherited another UUID suspicion.'
	Invoke-Model $monitor 'Review' @($alert, 'normal', 'fixture review')
	Assert (-not (Invoke-Model $monitor 'Flagged' @('RenamedPlayer'))) 'Manual normal review did not clear the red flag.'
	Assert ($alert.Decision -eq 'normal' -and $alert.Note -eq 'fixture review' -and $alert.ReviewedUtc.EndsWith('Z')) 'Manual review not recorded.'
	$second = (Get-ModelType 'AntiCheatMonitor').GetConstructors($flags)[0].Invoke(@($endpoint))
	$loaded = Alerts (Get-MemberValue $second 'Engine')
	Assert ($loaded.Count -eq 1 -and $loaded[0].Decision -eq 'normal' -and $loaded[0].Sample.Sequence -eq 3) 'Review/evidence did not survive reopening.'
	$changed = New-Model 'AntiCheatRules'; $changed.Movement = 20
	Invoke-Model $monitor 'Configure' @($changed)
	Reject { Invoke-Model $second 'Configure' @($rules) } 'Concurrent settings overwrote a newer revision.'
	Assert ((Get-MemberValue (Get-MemberValue $second 'Engine') 'State').Rules.Movement -eq 10) 'Failed concurrent save did not roll back.'
	$dialog = (Get-ModelType 'AntiCheatDialog').GetConstructors($flags)[0].Invoke(@($monitor, $alert.Sample.Uuid))
	Invoke-Model $dialog 'RefreshRows'
	$grid = Get-MemberValue $dialog 'grid'
	$evidence = Get-MemberValue $dialog 'evidence'
	Assert ($grid.Rows.Count -eq 1) 'Filtered review grid missed the selected player.'
	$grid.CurrentCell = $grid.Rows[0].Cells[0]
	Invoke-Model $dialog 'ShowEvidence'
	Assert ($evidence.Text.Contains('TestPlayer') -and $evidence.Text.Contains('11 > 10')) 'Player drilldown lost highlighted measurement or threshold.'
	$evidence.Select($evidence.Text.IndexOf('11 > 10'), 7)
	Assert ($evidence.SelectionColor.ToArgb() -eq [Drawing.Color]::Firebrick.ToArgb()) 'Triggering metric was not red.'
	Assert ($evidence.SelectionBackColor.ToArgb() -eq [Drawing.Color]::MistyRose.ToArgb()) 'Triggering metric was not highlighted.'
	$note = Get-MemberValue $dialog 'note'; $note.Text = 'unsaved fixture draft'
	Invoke-Model $dialog 'RefreshRows'
	Assert ($note.Text -eq 'unsaved fixture draft') 'Automatic refresh lost the review draft.'
	Invoke-Model $monitor 'Review' @($alert, 'suspect', 'manual fixture verdict')
	Assert (Invoke-Model $monitor 'Flagged' @('RenamedPlayer')) 'Manual suspicious review did not mark the player.'
	Assert ($grid.Rows[0].DefaultCellStyle.ForeColor.ToArgb() -eq [Drawing.Color]::Firebrick.ToArgb()) 'Suspicious player row was not red.'
	Assert ($grid.Rows[0].Cells[0].LinkColor.ToArgb() -eq [Drawing.Color]::Firebrick.ToArgb()) 'Suspicious player link was not red.'
	Assert (-not $endpoint.GetType().GetFields($flags).Name.Contains('Remote')) 'Local Windows branch was not removed.'
	$dashboard = (Get-ModelType 'CommandDashboard').GetConstructors($flags)[0].Invoke(@('fixture-protection', '/home/fixture/VosServeurs/fixture', 'GrimAC'))
	try {
		$tabs = @($dashboard.Controls | Where-Object { $_ -is [Windows.Forms.TabControl] })[0]
		Assert ($tabs.SelectedTab.Text -eq 'GrimAC') 'Anti-cheat shortcut did not select GrimAC.'
		Assert (@($tabs.TabPages | Where-Object { $_.Text -eq 'CoreProtect' }).Count -eq 1) 'CoreProtect tab missing.'
		Assert ($tabs.TabPages.Count -eq 9 -and @($tabs.TabPages | Where-Object { $_.Text -eq 'DimThread' }).Count -eq 1) 'Existing command tabs were lost.'
	} finally { $dashboard.Dispose() }
	$dashboard = (Get-ModelType 'CommandDashboard').GetConstructors($flags)[0].Invoke(@('fixture-protection', '/home/fixture/VosServeurs/fixture', $null))
	try {
		$tabs = @($dashboard.Controls | Where-Object { $_ -is [Windows.Forms.TabControl] })[0]
		Assert ($tabs.SelectedIndex -eq 0) 'Default dashboard help initialization failed.'
		$tabs.SelectedIndex = -1
		$tabs.SelectedIndex = 7
		Assert ($tabs.SelectedTab.Text -eq 'CoreProtect') 'Changing help tab failed.'
	} finally { $dashboard.Dispose() }
	$message = $endpoint.GetType().GetProperty('MissingCollectorMessage', $flags).GetValue($null, $null)
	Invoke-Model $monitor 'SetUnavailable' @($message)
	Assert ($null -eq (Get-MemberValue $monitor 'Snapshot')) 'Missing collector retained live measurements.'
	Assert ((Get-MemberValue $monitor 'Status').Contains($message)) 'Missing collector was not explicitly reported.'
	Assert ((Alerts $engine).Count -eq 1 -and $alert.Decision -eq 'suspect') 'Collector unavailability erased manual review.'
	Invoke-Model $monitor 'SetUnavailable' @($message)
	Assert ((Get-MemberValue $monitor 'lastError') -eq $message) 'Repeated missing collector status was not deduplicated.'
	'Manual review persistence, optimistic concurrency, rollback, player drilldown and missing collector status passed. No SSH connection or real settings used.'
} finally {
	if ($dialog) { $dialog.Dispose() }
	if ($second) { $second.Dispose() }
	if ($monitor) { $monitor.Dispose() }
	[IO.Directory]::Delete($fixture, $true)
}
