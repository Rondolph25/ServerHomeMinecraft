param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function Invoke-Inst($object, $name, [object[]]$arguments = @()) { $object.GetType().GetMethod($name, $flags).Invoke($object, $arguments) }
function Get-Field($object, $name) { $object.GetType().GetField($name, $flags).GetValue($object) }
function Set-Field($object, $name, $value) { $object.GetType().GetField($name, $flags).SetValue($object, $value) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
function SameBytes($a, $b) { [Linq.Enumerable]::SequenceEqual([byte[]]$a, [byte[]]$b) }

# --- Validation et commandes -------------------------------------------------------------------------
Check (Invoke-Static 'InventoryEditor' 'IsValidPlayerName' @('Steve_42')) 'valid name'
foreach ($bad in 'a b', 'x;rm', '', 'abcdefghijklmnopq', 'a$(id)', "a`nb") { Check (-not (Invoke-Static 'InventoryEditor' 'IsValidPlayerName' @($bad))) "invalid name: $bad" }
Check ((Invoke-Static 'InventoryEditor' 'NormalizeItemId' @('diamond')) -eq 'minecraft:diamond') 'default namespace'
Check ((Invoke-Static 'InventoryEditor' 'NormalizeItemId' @(' create:cogwheel ')) -eq 'create:cogwheel') 'mod item trimmed'
Check ((Invoke-Static 'InventoryEditor' 'NormalizeItemId' @('IC2:blockMachine')) -eq 'IC2:blockMachine') '1.7.10 mixed case kept'
Check ((Invoke-Static 'InventoryEditor' 'NormalizeItemId' @('264')) -eq '264') 'numeric legacy id'
foreach ($bad in 'a b', 'minecraft:dia mond', 'x:y:z', 'minecraft:stone; stop', '', 'm:`$(id)', "minecraft:stone`nstop", '../x') { Check ($null -eq (Invoke-Static 'InventoryEditor' 'NormalizeItemId' @($bad))) "invalid item: $bad" }
Check ((Invoke-Static 'InventoryEditor' 'ClearAllCommand' @('Steve')) -eq 'clear Steve') 'clear all command'
Check ((Invoke-Static 'InventoryEditor' 'ClearItemCommand' @('Steve', 'minecraft:dirt')) -eq 'clear Steve minecraft:dirt') 'clear item command'
Check ((Invoke-Static 'InventoryEditor' 'GiveCommand' @('Steve', 'minecraft:dirt', 16)) -eq 'give Steve minecraft:dirt 16') 'give command'
Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'GiveCommand' @('Steve', 'minecraft:dirt', 0) })) 'give count 0 refused'
Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'GiveCommand' @('Steve', 'minecraft:dirt', 6401) })) 'give count too large refused'
Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'GiveCommand' @('St eve', 'minecraft:dirt', 1) })) 'give bad player refused'
Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'ClearItemCommand' @('Steve', 'dirt; op x') })) 'clear bad item refused'

# --- Arbre NBT ---------------------------------------------------------------------------------------
$uni = [string][char]0xE9 + [char]0x2603
$tNode = T 'PdNode'; $tCompound = T 'PdCompound'; $tList = T 'PdList'
$inst = [Reflection.BindingFlags]'Public,NonPublic,Instance'
function N($type, $value) { [Activator]::CreateInstance($tNode, $inst, $null, @([byte]$type, $value), $null) }
function NewCompound { [Activator]::CreateInstance($tCompound, $true) }
function NewList($elementType) { $l = [Activator]::CreateInstance($tList, $true); Set-Field $l 'ElementType' ([byte]$elementType); $l }
function Item($slot, $id, $count, $mode) {
	$c = NewCompound
	Invoke-Inst $c 'Set' @('Slot', (N 1 ([sbyte]$slot))) | Out-Null
	Invoke-Inst $c 'Set' @('id', (N 8 $id)) | Out-Null
	if ($mode -eq 'modern') { Invoke-Inst $c 'Set' @('count', (N 3 ([int]$count))) | Out-Null }
	else { Invoke-Inst $c 'Set' @('Count', (N 1 ([sbyte]$count))) | Out-Null }
	N 10 $c
}
function Player($dataVersion, $mode, $items) {
	$root = NewCompound
	if ($null -ne $dataVersion) { Invoke-Inst $root 'Set' @('DataVersion', (N 3 ([int]$dataVersion))) | Out-Null }
	$dim = N 8 'minecraft:overworld'; Invoke-Inst $root 'Set' @('Dimension', $dim) | Out-Null
	$pos = NewList 6
	foreach ($v in 1.5, 64.0, -3.25) { $b = [BitConverter]::GetBytes([double]$v); [Array]::Reverse($b); (ListOf $pos).Add((N 6 $b)) }
	Invoke-Inst $root 'Set' @('Pos', (N 9 $pos)) | Out-Null
	$inv = NewList $(if ($items.Count -eq 0) { 0 } else { 10 })
	foreach ($i in $items) { (ListOf $inv).Add((Item $i[0] $i[1] $i[2] $mode)) }
	Invoke-Inst $root 'Set' @('Inventory', (N 9 $inv)) | Out-Null
	Invoke-Inst $root 'Set' @('EnderItems', (N 9 (NewList 0))) | Out-Null
	Invoke-Inst $root 'Set' @('Note', (N 8 ($uni + [char]0 + 'x'))) | Out-Null
	Invoke-Inst $root 'Set' @('Big', (N 4 ([long]-1234567890123))) | Out-Null
	Invoke-Inst $root 'Set' @('Ints', (N 11 ([byte[]](0, 0, 0, 1, 255, 255, 255, 254)))) | Out-Null
	$root
}
function ListOf($o) { , $o.GetType().GetField('Items', $flags).GetValue($o) }
function V($node) { Get-Field $node 'Value' }
function Ty($node) { Get-Field $node 'Type' }
function Sub($node, $name) { Invoke-Inst (V $node) 'Get' @($name) }
function Serialize($tree) { , [byte[]](Invoke-Static 'PdCodec' 'Serialize' @($tree)) }
function Parse($bytes) { Invoke-Static 'PdCodec' 'Parse' @(, $bytes) }
function InventoryItems($tree) { @((Get-Field (V (Invoke-Inst $tree 'Get' @('Inventory'))) 'Items')) }
function Field($compoundNode, $name) { $n = Sub $compoundNode $name; if ($n) { V $n } else { $null } }

$tree = Player 3953 'modern' @(@(0, 'minecraft:diamond', 5), @(1, 'create:cogwheel', 3), @(2, 'minecraft:diamond', 1), @(100, 'minecraft:iron_helmet', 1))
$bytes = Serialize $tree
$again = Serialize (Parse $bytes)
Check (SameBytes $bytes $again) 'NBT round trip is byte-exact'
$parsed = Parse $bytes
Check ((V (Invoke-Inst $parsed 'Get' @('Note'))) -eq ($uni + [char]0 + 'x')) 'modified UTF-8 string round trip'
Check ((V (Invoke-Inst $parsed 'Get' @('Big'))) -eq -1234567890123) 'long round trip'
Check ($null -eq (Invoke-Inst $parsed 'Get' @('Missing'))) 'missing tag is null'

# Le lecteur existant comprend toujours le fichier réécrit
$read = Invoke-Static 'PlayerDataReader' 'Read' @(, $bytes)
$items = @(Get-Field $read 'Items')
Check ($items.Count -eq 4) "reader sees 4 items: $($items.Count)"
Check (((Get-Field $items[0] 'Id') -eq 'minecraft:diamond') -and ((Get-Field $items[0] 'Quantity') -eq '5') -and ((Get-Field $items[0] 'SlotNumber') -eq 0) -and ((Get-Field $items[0] 'Container') -eq 'Inventory')) 'reader exposes container, slot and quantity'

# --- Suppression / vidage / ajout --------------------------------------------------------------------
Check ((Invoke-Static 'InventoryEditor' 'RemoveItem' @($tree, 'minecraft:diamond')) -eq 2) 'remove all stacks of one item'
Check ((InventoryItems $tree).Count -eq 2) 'two stacks left after removal'
Check ((Invoke-Static 'InventoryEditor' 'RemoveItem' @($tree, 'minecraft:absent')) -eq 0) 'remove absent item'
Check ((Invoke-Static 'InventoryEditor' 'ClearInventory' @($tree)) -eq 2) 'clear returns removed count'
Check ((InventoryItems $tree).Count -eq 0) 'inventory empty'
Check ($null -ne (Invoke-Inst $tree 'Get' @('EnderItems'))) 'ender chest untouched'
Check ($null -ne (Invoke-Inst $tree 'Get' @('Pos'))) 'other tags untouched'
$cleared = Parse (Serialize $tree)
Check ((InventoryItems $cleared).Count -eq 0) 'cleared inventory survives a round trip'

# Ajout : format selon la version du monde
$modern = Player 3953 'modern' @(,@(0, 'minecraft:dirt', 1))
Check ((Invoke-Static 'InventoryEditor' 'AddItem' @($modern, 'minecraft:emerald', 7)) -eq 1) 'first free slot used'
$added = @(InventoryItems $modern | Where-Object { (Field $_ 'id') -eq 'minecraft:emerald' })[0]
Check (((Ty (Sub $added 'count')) -eq 3) -and ((Field $added 'count') -eq 7) -and ($null -eq (Sub $added 'Count'))) '1.20.5+ uses int count'
$reader = Invoke-Static 'PlayerDataReader' 'Read' @(, (Serialize $modern))
Check ((@(Get-Field $reader 'Items') | Where-Object { (Get-Field $_ 'Id') -eq 'minecraft:emerald' -and (Get-Field $_ 'Quantity') -eq '7' }).Count -eq 1) 'reader sees added modern item'

$mid = Player 3465 'legacy' @()
Invoke-Static 'InventoryEditor' 'AddItem' @($mid, 'minecraft:stone', 64) | Out-Null
$e = (InventoryItems $mid)[0]
Check (((Ty (Sub $e 'Count')) -eq 1) -and ((Field $e 'Count') -eq 64) -and ($null -eq (Sub $e 'Damage'))) '1.13-1.20.4 uses byte Count'
Check ((Get-Field (V (Invoke-Inst $mid 'Get' @('Inventory'))) 'ElementType') -eq 10) 'empty list retyped to compound'

$old = Player 1343 'legacy' @()
Invoke-Static 'InventoryEditor' 'AddItem' @($old, 'minecraft:stone', 2) | Out-Null
$e = (InventoryItems $old)[0]
Check (((Ty (Sub $e 'Damage')) -eq 2) -and ((Field $e 'Count') -eq 2)) '1.12 adds Damage'

Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'AddItem' @((Player $null 'legacy' @()), 'minecraft:stone', 1) })) 'no DataVersion => offline add refused'
Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'AddItem' @((Player 3953 'modern' @()), 'minecraft:stone', 65) })) 'offline count above 64 refused'
$full = Player 3953 'modern' @(0..35 | ForEach-Object { , @($_, 'minecraft:dirt', 1) })
Check ($null -ne (Throws { Invoke-Static 'InventoryEditor' 'AddItem' @($full, 'minecraft:stone', 1) })) 'full inventory refused'

# Fichiers corrompus
Check ($null -ne (Throws { Parse ([byte[]](1, 2, 3)) })) 'non-gzip refused'

# --- Édition d'un fichier joueur (disque émulé) ------------------------------------------------------
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Inv-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
try {
	$paths = T 'AppDataPaths'
	foreach ($name in 'Root', 'Temporary', 'Settings', 'Logs', 'ApplicationLogs', 'SshKeys', 'WindowsServers', 'UbuntuDownloads', 'UbuntuLogExports', 'WindowsLogExports') { $paths.GetField($name, $flags).SetValue($null, (Join-Path $fixture $name)) }
	(T 'LocalPaths').GetField('JavaRoot', $flags).SetValue($null, (Join-Path $fixture 'Java'))
	Invoke-Static 'AppDataPaths' 'EnsureDirectories'
	(T 'Form_connection').GetField('IP', $flags).SetValue($null, 'localhost')
	(T 'Form_connection').GetField('Nom_serveur', $flags).SetValue($null, 'local')
	(T 'HostMode').GetProperty('IsLocal', $flags).SetValue($null, $true)
	(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')
	$remote = '/home/fixture/VosServeurs/fixture'
	$windows = Invoke-Static 'HostMode' 'ToWindows' @($remote)
	$data = Join-Path $windows 'world\playerdata'
	[IO.Directory]::CreateDirectory($data) | Out-Null
	[IO.File]::WriteAllText((Join-Path $windows 'server.properties'), "level-name=world`n")
	$uuid = '11111111-2222-3333-4444-555555555555'
	$file = Join-Path $data ($uuid + '.dat')
	$original = Serialize (Player 3953 'modern' @(@(0, 'minecraft:diamond', 5), @(1, 'create:cogwheel', 3)))
	[IO.File]::WriteAllBytes($file, $original)
	1..7 | ForEach-Object { [IO.File]::WriteAllBytes((Join-Path $data ($uuid + '.dat.bak-2020010100000' + $_)), [byte[]](1)) }
	$sftp = (T 'SftpClient').GetConstructors([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object { $_.GetParameters().Count -eq 3 } | ForEach-Object { $_.Invoke(@('localhost', 'local', 'x')) }
	$sftp.Connect()
	$tCompoundFunc = [Func``2].MakeGenericType($tCompound, [string])
	function Edit($scriptBlock) {
		$edit = [Management.Automation.LanguagePrimitives]::ConvertTo($scriptBlock, $tCompoundFunc)
		Invoke-Static 'InventoryEditor' 'EditOffline' @($sftp, $remote, $uuid, $edit)
	}
	$message = Edit { param($t) 'done ' + (Invoke-Static 'InventoryEditor' 'RemoveItem' @($t, 'create:cogwheel')) }
	Check ($message -eq 'done 1') "offline edit returns the edit message: $message"
	$after = Parse ([IO.File]::ReadAllBytes($file))
	Check ((InventoryItems $after).Count -eq 1) 'player file updated'
	$backups = @(Get-ChildItem $data -Filter ($uuid + '.dat.bak-*') | Sort-Object Name)
	Check ($backups.Count -eq 5) "only 5 backups kept: $($backups.Count)"
	$newest = $backups[-1]
	Check (SameBytes ([IO.File]::ReadAllBytes($newest.FullName)) $original) 'newest backup holds the original file'

	$before = [IO.File]::ReadAllBytes($file)
	$msg = Throws { Edit { param($t) throw 'boom' } }
	Check ($msg -eq 'boom') 'edit failure propagates'
	Check (SameBytes ([IO.File]::ReadAllBytes($file)) $before) 'file untouched when the edit fails'

	$msg = Throws { Invoke-Static 'InventoryEditor' 'EditOffline' @($sftp, $remote, '99999999-2222-3333-4444-555555555555', ([Management.Automation.LanguagePrimitives]::ConvertTo({ param($t) 'x' }, $tCompoundFunc))) }
	Check ($msg -match 'no saved data') "missing player file: $msg"
	$msg = Throws { Invoke-Static 'InventoryEditor' 'EditOffline' @($sftp, $remote, 'not-a-guid', ([Management.Automation.LanguagePrimitives]::ConvertTo({ param($t) 'x' }, $tCompoundFunc))) }
	Check ($null -ne $msg) 'invalid uuid refused'
	[IO.File]::WriteAllText((Join-Path $windows 'server.properties'), "level-name=../evil`n")
	$msg = Throws { Edit { param($t) 'x' } }
	Check ($msg -match 'level-name|world name') "world traversal refused: $msg"
	[IO.File]::WriteAllBytes($file, [byte[]](1, 2, 3))
	[IO.File]::WriteAllText((Join-Path $windows 'server.properties'), "level-name=world`n")
	$msg = Throws { Edit { param($t) 'x' } }
	Check ($null -ne $msg) 'corrupt player file refused'
	Check (SameBytes ([IO.File]::ReadAllBytes($file)) ([byte[]](1, 2, 3))) 'corrupt file left as is'
}
finally { Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "Inventory tests: $results/$results OK"
