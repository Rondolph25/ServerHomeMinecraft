param(
	[Parameter(Mandatory = $true)][string]$AssemblyPath,
	[switch]$SkipForms,
	[switch]$SkipServer
)
# Test global du logiciel de bureau (mode local Windows), sans SSH ni serveur Minecraft réel.
# Tout est écrit dans un dossier temporaire ; le bureau de l'utilisateur n'est jamais modifié (vérifié en fin de test).
# Lancer avec : powershell -STA -NoProfile -ExecutionPolicy Bypass -File Tests\Global.Tests.ps1 -AssemblyPath <ServerHome.exe>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
[Runtime.CompilerServices.RuntimeHelpers]::RunModuleConstructor($assembly.ManifestModule.ModuleHandle) # Costura : charge les DLL embarquées
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Static($type, $method, [object[]]$arguments = @()) { (T $type).GetMethod($method, $flags).Invoke($null, $arguments) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
function Inner($exception) { while ($exception.InnerException) { $exception = $exception.InnerException }; $exception }
# PowerShell ne lie pas les membres internal : appel par réflexion.
function M($object, $method, [object[]]$arguments = @()) { try { $object.GetType().GetMethod($method, $flags).Invoke($object, $arguments) } catch [Reflection.TargetInvocationException] { throw $_.Exception.InnerException } }
function P($object, $name) { $object.GetType().GetProperty($name, $flags).GetValue($object, $null) }

$results = New-Object Collections.Generic.List[object]
$notes = New-Object Collections.Generic.List[string]
function Step($name, [scriptblock]$body) {
	$watch = [Diagnostics.Stopwatch]::StartNew()
	try { & $body | Out-Null; $ok = $true; $detail = '' } catch { $ok = $false; $detail = (Inner $_.Exception).Message }
	$results.Add([pscustomobject]@{ Name = $name; Ok = $ok; Detail = $detail })
	Write-Host (('{0} {1} ({2} ms){3}' -f $(if ($ok) { '[OK]  ' } else { '[FAIL]' }), $name, $watch.ElapsedMilliseconds, $(if ($ok) { '' } else { ' : ' + $detail })))
}

# ---------- Isolation ----------
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Global-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$paths = T 'AppDataPaths'
foreach ($name in 'Root', 'Temporary', 'Settings', 'Logs', 'ApplicationLogs', 'SshKeys', 'WindowsServers', 'UbuntuDownloads', 'UbuntuLogExports', 'WindowsLogExports') {
	$paths.GetField($name, $flags).SetValue($null, (Join-Path $fixture $name))
}
(T 'LocalPaths').GetField('JavaRoot', $flags).SetValue($null, (Join-Path $fixture 'Java'))
Static 'AppDataPaths' 'EnsureDirectories'
$desktopServers = (T 'LocalPaths').GetProperty('Servers', $flags).GetValue($null, $null)
function Snapshot($folder) {
	if (-not (Test-Path -LiteralPath $folder)) { return 'absent' }
	(Get-ChildItem -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName + '|' + $_.Length + '|' + $_.LastWriteTimeUtc.Ticks }) -join "`n"
}
$desktopBefore = Snapshot $desktopServers

$connection = T 'Form_connection'
$connection.GetField('IP', $flags).SetValue($null, 'localhost')
$connection.GetField('Nom_serveur', $flags).SetValue($null, 'local')
$connection.GetField('MotDePasseGlobal', $flags).SetValue($null, 'local')
# EnterLocal créerait une tâche planifiée Windows : on active seulement le mode local.
(T 'HostMode').GetProperty('IsLocal', $flags).SetValue($null, $true)
$setLanguage = { param($code) (T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, $code) }
& $setLanguage 'en'
$serverRemote = '/home/fixture/VosServeurs/fixture'
$serverWindows = Static 'HostMode' 'ToWindows' @($serverRemote)
[IO.Directory]::CreateDirectory($serverWindows) | Out-Null

# ---------- 1. Analyse statique ----------
$root = Split-Path $PSScriptRoot
Step 'Sources : aucun texte mal encodé (mojibake)' {
	$bad = @()
	foreach ($file in Get-ChildItem (Join-Path $root 'Source') -Filter *.cs -File -Recurse) {
		$text = [IO.File]::ReadAllText($file.FullName)
		if ($text -match ([string][char]0x00C3 + '[\u00A0-\u00BF]') -or $text.Contains([string][char]0xFFFD)) { $bad += $file.Name }
	}
	Assert ($bad.Count -eq 0) ('Encodage suspect : ' + ($bad -join ', '))
}
Step 'Scripts Ubuntu : syntaxe bash valide' {
	$bash = 'C:\Program Files\Git\bin\bash.exe'
	if (-not (Test-Path $bash)) { $notes.Add('bash introuvable : syntaxe des scripts .sh non vérifiée'); return }
	$errors = @()
	foreach ($file in @(Get-ChildItem (Join-Path $root 'Scripts'), (Join-Path $root 'Scriptsh') -Filter *.sh -File)) {
		$text = [IO.File]::ReadAllText($file.FullName) -replace "`r`n", "`n"
		$copy = Join-Path $fixture ($file.Name + '.lf'); [IO.File]::WriteAllText($copy, $text, (New-Object Text.UTF8Encoding($false)))
		$out = & $bash -n ($copy -replace '\\', '/') 2>&1
		if ($LASTEXITCODE -ne 0) { $errors += ($file.Name + ': ' + ($out -join ' ')) }
	}
	Assert ($errors.Count -eq 0) ($errors -join ' | ')
}
Step 'Ressources embarquées présentes' {
	$names = $assembly.GetManifestResourceNames()
	foreach ($expected in 'ServerHome.ServerBackup.sh', 'ServerHome.CpuAffinity.sh') { Assert ($names -contains $expected) ('Ressource manquante : ' + $expected) }
}
Step 'Collecteurs anti-triche fournis' {
	Assert ((Get-ChildItem (Join-Path (Split-Path $assembly.Location) 'AntiCheatCollectors') -Filter 'serverhome-anticheat-*.jar' -File -ErrorAction SilentlyContinue).Count -ge 21) 'Collecteurs .jar manquants dans le dossier de sortie (attendus : 21).'
}

# ---------- 2. Traduction des chemins Linux <-> Windows ----------
Step 'Chemins : aller-retour /home/local/VosServeurs <-> bureau' {
	$win = Static 'HostMode' 'ToWindows' @('/home/local/VosServeurs/monserveur')
	Assert ($win.StartsWith($desktopServers, 'OrdinalIgnoreCase') -and $win.EndsWith('monserveur')) ('Mauvais dossier : ' + $win)
	Assert ((Static 'HostMode' 'ToRemote' @($win)) -eq '/home/local/VosServeurs/monserveur') 'ToRemote ne retrouve pas le chemin Linux.'
}
Step 'Chemins : ".." ne sort jamais de la racine émulée' {
	$escape = Static 'HostMode' 'ToWindows' @('/home/fixture/../../../../../Windows/System32')
	Assert ($escape.StartsWith($fixture, 'OrdinalIgnoreCase')) ('Évasion possible : ' + $escape)
}

# ---------- 3. Façade SFTP locale ----------
$sftp = $null
Step 'SFTP local : dossier, fichier, lecture, renommage, liste, suppression' {
	$script:sftp = (T 'SftpClient').GetConstructors([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object { $_.GetParameters().Count -eq 3 } | ForEach-Object { $_.Invoke(@('localhost', 'local', 'x')) }
	$sftp.Connect()
	$d = '/home/fixture/sftp-test'
	$sftp.CreateDirectory($d)
	Assert ($sftp.Exists($d)) 'Dossier non créé.'
	$sftp.WriteAllText("$d/a.txt", "héllo`nworld")
	Assert ($sftp.ReadAllText("$d/a.txt") -eq "héllo`nworld") 'Relecture différente (UTF-8).'
	$sftp.RenameFile("$d/a.txt", "$d/b.txt")
	Assert ((-not $sftp.Exists("$d/a.txt")) -and $sftp.Exists("$d/b.txt")) 'Renommage KO.'
	$names = @($sftp.ListDirectory($d) | ForEach-Object { $_.Name })
	Assert ($names -contains 'b.txt') ('Liste incomplète : ' + ($names -join ','))
	$ms = New-Object IO.MemoryStream(, [Text.Encoding]::UTF8.GetBytes('upload'))
	$sftp.UploadFile($ms, "$d/up.txt")
	$out = New-Object IO.MemoryStream; $sftp.DownloadFile("$d/up.txt", $out)
	Assert ([Text.Encoding]::UTF8.GetString($out.ToArray()) -eq 'upload') 'Téléversement/téléchargement KO.'
	$sftp.DeleteFile("$d/b.txt"); $sftp.DeleteFile("$d/up.txt"); $sftp.DeleteDirectory($d)
	Assert (-not $sftp.Exists($d)) 'Suppression KO.'
}
Step 'SFTP local : fichier absent => exception SFTP claire' {
	$threw = $false
	try { $sftp.ReadAllText('/home/fixture/absent.txt') | Out-Null } catch { $threw = (Inner $_.Exception).GetType().Name -match 'Sftp|FileNotFound' }
	Assert $threw 'Aucune exception claire pour un fichier absent.'
}

# ---------- 4. Commandes shell émulées ----------
$ssh = (T 'SshClient').GetConstructors([Reflection.BindingFlags]'NonPublic,Instance') | Where-Object { $_.GetParameters().Count -eq 3 } | ForEach-Object { $_.Invoke(@('localhost', 'local', 'x')) }
$ssh.Connect()
function Shell($command) { $c = $ssh.RunCommand($command); [pscustomobject]@{ Out = $c.Result; Code = $c.ExitStatus } }
Step 'Shell local : mkdir -p / du / mv -f / ln / sha256 / rm -rf' {
	$d = '/home/fixture/shell-test'
	Assert ((Shell "mkdir -p -- '$d/sub'").Code -eq 0) 'mkdir -p KO.'
	$sftp.WriteAllText("$d/f.txt", 'contenu')
	Assert ((Shell "du -sk --apparent-size -- '$d'").Out -match "^\d+\s+$([regex]::Escape($d))") 'du KO.'
	Assert ((Shell "mv -f -- '$d/f.txt' '$d/g.txt'").Code -eq 0 -and $sftp.Exists("$d/g.txt")) 'mv KO.'
	Assert ((Shell "ln -- '$d/g.txt' '$d/h.txt'").Code -eq 0) 'ln KO.'
	Assert ((Shell "ln -- '$d/g.txt' '$d/h.txt'").Code -ne 0) 'ln a écrasé un fichier existant.'
	$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Static 'HostMode' 'ToWindows' @("$d/g.txt"))).Hash.ToLower()
	Assert ((Shell "test -f '$d/g.txt' && sha256sum -- '$d/g.txt'").Out -match $hash) 'sha256sum KO.'
	Assert ((Shell "rm -rf -- '$d'").Code -eq 0 -and -not $sftp.Exists($d)) 'rm -rf KO.'
}
Step 'Shell local : commande inconnue => code 127 explicite' {
	$r = Shell 'apt-get install -y quelquechose'
	Assert ($r.Code -eq 127) ('Code inattendu : ' + $r.Code)
}
Step 'Shell local : mémoire totale lue (/proc/meminfo émulé)' {
	$r = Shell "grep MemTotal /proc/meminfo | awk '{print `$2}'"
	Assert ($r.Code -eq 0 -and ([long]($r.Out.Trim()) -gt 1000000)) ('Valeur : ' + $r.Out)
}

# ---------- 5. Cœurs CPU (3 cœurs réservés à Windows) ----------
Step 'Cœurs : réservation de 3 cœurs et masques d''affinité' {
	$reserved = T 'CpuAffinity'
	$rc = $reserved.GetMethod('ReservedCores', $flags)
	Assert (($rc.Invoke($null, @(1)) -eq 0) -and ($rc.Invoke($null, @(2)) -eq 1) -and ($rc.Invoke($null, @(4)) -eq 3) -and ($rc.Invoke($null, @(16)) -eq 3)) 'Réservation incorrecte.'
	$list = T 'CpuList'
	$count = [Math]::Min(63, [Environment]::ProcessorCount)
	$res = $list.GetProperty('Reserved', $flags).GetValue($null, $null)
	if ($count -ge 5) {
		Assert ($list.GetMethod('Mask', $flags).Invoke($null, @('0')) -eq 0) 'Un cœur réservé à Windows a été accepté.'
		Assert ($list.GetMethod('Mask', $flags).Invoke($null, @("$res-$($count - 1)")) -ne 0) 'Les cœurs libres sont refusés.'
		Assert ($list.GetMethod('Mask', $flags).Invoke($null, @("$res,$($count + 5)")) -eq 0) 'Un cœur inexistant a été accepté.'
		Assert ($list.GetMethod('Format', $flags).Invoke($null, @([long]($list.GetMethod('Mask', $flags).Invoke($null, @("$res-$($count - 1)"))))) -eq "$res-$($count - 1)") 'Format ≠ liste d''origine.'
	}
	Assert ($list.GetMethod('Mask', $flags).Invoke($null, @('abc')) -eq 0) 'Liste invalide acceptée.'
}

# ---------- 6. Langues ----------
Step 'Langues : 28 langues sans exception, EN/FR corrects, mode local reformule Ubuntu' {
	$languages = (T 'AppLanguage').GetField('Languages', $flags).GetValue($null)
	Assert ($languages.Count -ge 28) ('Langues : ' + $languages.Count)
	foreach ($language in $languages) {
		& $setLanguage (P $language 'Code')
		$text = Static 'AppLanguage' 'Text' @('Connect', 'Connecter')
		Assert (-not [string]::IsNullOrWhiteSpace($text)) ('Texte vide en ' + (P $language 'Code'))
	}
	& $setLanguage 'fr'; Assert ((Static 'AppLanguage' 'Text' @('Connect', 'Connecter')) -eq 'Connecter') 'FR KO.'
	& $setLanguage 'en'; Assert ((Static 'AppLanguage' 'Text' @('Connect', 'Connecter')) -eq 'Connect') 'EN KO.'
	Assert ((Static 'AppLanguage' 'Text' @('Runs on Ubuntu even when ServerHome is closed', 'x')) -match 'this PC') 'Le mode local parle encore d''Ubuntu.'
}

# ---------- 7. Sauvegarde locale (archive vérifiée) ----------
Step 'Sauvegarde locale : archive créée et vérifiée' {
	if ((T 'LocalProcesses').GetMethod('AnyServerJavaRunning', $flags).Invoke($null, $null)) { $notes.Add('Un Java tourne déjà sur ce PC : test de sauvegarde ignoré (refus légitime).'); return }
	[IO.File]::WriteAllText((Join-Path $serverWindows 'server.properties'), "motd=Test`n")
	[IO.Directory]::CreateDirectory((Join-Path $serverWindows 'world')) | Out-Null
	[IO.File]::WriteAllBytes((Join-Path $serverWindows 'world\level.dat'), [byte[]](1..200))
	$result = (T 'PluginServerBackup').GetMethod('DownloadBackup', $flags).Invoke($null, @($null, $serverRemote))
	$archive = $result.GetType().GetField('Path', $flags)
	if ($archive) { $archive = $archive.GetValue($result) } else { $archive = $result.GetType().GetProperty('Path', $flags).GetValue($result, $null) }
	Assert (Test-Path -LiteralPath $archive) ('Archive absente : ' + $archive)
	Assert ((Get-Item -LiteralPath $archive).Length -gt 100) 'Archive vide.'
	$listing = & tar.exe -tf $archive 2>&1
	Assert (($listing -join ' ') -match 'level\.dat') 'level.dat absent de l''archive.'
}

# ---------- 8. Cycle de vie d'un serveur (Java réel, console factice) ----------
if (-not $SkipServer) {
	$java = Get-Command java -ErrorAction SilentlyContinue
	if (-not $java) { $notes.Add('java introuvable dans le PATH : cycle de vie du serveur ignoré'); }
	else {
		$fakeDir = Static 'HostMode' 'ToWindows' @('/home/fixture/VosServeurs/fake')
		[IO.Directory]::CreateDirectory($fakeDir) | Out-Null
		[IO.File]::WriteAllText((Join-Path $fakeDir 'FakeServer.java'), @'
import java.io.*;
public class FakeServer { public static void main(String[] a) throws Exception {
  System.out.println("Starting minecraft server version 1.21.1");
  System.out.println("Done (0.1s)! For help, type \"help\"");
  BufferedReader r = new BufferedReader(new InputStreamReader(System.in)); String l;
  while ((l = r.readLine()) != null) { if (l.equals("stop")) { System.out.println("Stopping server"); break; } System.out.println("echo:" + l); }
}}
'@)
		[IO.File]::WriteAllText((Join-Path $fakeDir 'start.bat'), "@echo off`r`njava -Xmx512M FakeServer.java`r`n")
		$script:rawSession = (T 'LocalServerSession').GetMethod('For', $flags).Invoke($null, @('/home/fixture/VosServeurs/fake'))
		$session = New-Object psobject
		foreach ($method in 'Status', 'Start', 'Send', 'Capture', 'ForceStop', 'ApplyAffinityList', 'LiveAffinity') {
			$session | Add-Member -MemberType ScriptMethod -Name $method -Value ([scriptblock]::Create("M `$script:rawSession '$method' `$args"))
		}
		$wait = { param([scriptblock]$condition, $seconds = 30) $end = [DateTime]::UtcNow.AddSeconds($seconds); while ([DateTime]::UtcNow -lt $end) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 300 }; $false }
		Step 'Serveur : arrêté au départ' { Assert ($session.Status() -eq 'STOPPED') ('Statut : ' + $session.Status()) }
		Step 'Serveur : démarrage, journal et statut MANAGED' {
			Assert ($session.Start() -eq 'STARTED') 'Start() ≠ STARTED.'
			Assert (& $wait { ($session.Capture()) -match 'Done' }) ('Le journal n''a jamais affiché « Done » : ' + $session.Capture())
			Assert ($session.Status() -eq 'MANAGED') 'Statut ≠ MANAGED.'
			Assert ($session.Start() -eq 'MANAGED') 'Un second Start() aurait lancé un doublon.'
		}
		Step 'Serveur : commande console envoyée et réponse lue' {
			Assert ($session.Send('list') -eq 'SENT') 'Send ≠ SENT.'
			Assert (& $wait { ($session.Capture()) -match 'echo:list' }) 'Réponse de la console absente.'
		}
		Step 'Serveur : commande avec caractère de contrôle refusée' {
			$threw = $false; try { $session.Send("list`nstop") | Out-Null } catch { $threw = $true }
			Assert $threw 'Injection de commande possible.'
			Assert ($session.Status() -eq 'MANAGED') 'Le serveur s''est arrêté.'
		}
		Step 'Serveur : affinité CPU appliquée au Java (cœurs hors réservés)' {
			$count = [Math]::Min(63, [Environment]::ProcessorCount)
			if ($count -lt 5) { $notes.Add('Moins de 5 cœurs : test d''affinité ignoré.'); return }
			$res = (T 'CpuList').GetProperty('Reserved', $flags).GetValue($null, $null)
			$applied = $session.ApplyAffinityList("$res")
			Assert ($applied -ge 1) ('Aucun Java modifié (' + $applied + ').')
			Assert ($session.LiveAffinity() -eq "$res") ('Affinité réelle : ' + $session.LiveAffinity())
		}
		Step 'Serveur : arrêt propre (stop)' {
			$session.Send('stop') | Out-Null
			Assert (& $wait { $session.Status() -eq 'STOPPED' }) 'Le serveur ne s''est pas arrêté.'
			Assert ($session.Send('list') -eq 'NO_SESSION') 'Send sur un serveur arrêté ≠ NO_SESSION.'
		}
		Step 'Serveur : redémarrage puis arrêt forcé' {
			Assert ($session.Start() -eq 'STARTED') 'Redémarrage KO.'
			Assert (& $wait { ($session.Capture()) -match 'Done' }) 'Pas démarré.'
			Assert ($session.ForceStop() -eq 'SENT') 'ForceStop KO.'
			Assert (& $wait { $session.Status() -eq 'STOPPED' }) 'Le processus a survécu à ForceStop.'
			Assert (-not (Get-CimInstance Win32_Process -Filter "Name='java.exe'" | Where-Object { $_.CommandLine -match 'FakeServer' })) 'Java orphelin après ForceStop.'
		}
		Step 'Serveur : RAM demandée au-dessus de la limite (RAM - 8 Gio) refusée' {
			$totalGb = [Math]::Ceiling((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
			[IO.File]::WriteAllText((Join-Path $fakeDir 'start.bat'), "@echo off`r`njava -Xmx$($totalGb + 16)G FakeServer.java`r`n")
			$threw = $null; try { $session.Start() | Out-Null } catch { $threw = (Inner $_.Exception).Message }
			Assert ($threw -match 'GiB|Gio') ('Aucun refus de démarrage : ' + $threw)
			Assert ($session.Status() -eq 'STOPPED') 'Le serveur a démarré malgré la limite de RAM.'
		}
	}
}

# ---------- 9. Ouverture de tous les formulaires ----------
if (-not $SkipForms) {
	Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class DialogKiller {
	delegate bool EnumProc(IntPtr h, IntPtr l);
	[DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
	[DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
	[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
	[DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
	public static readonly List<string> Seen = new List<string>();
	static volatile bool run;
	public static void Start() {
		run = true;
		var t = new Thread(() => { while (run) { Sweep(); Thread.Sleep(250); } }) { IsBackground = true };
		t.Start();
	}
	public static void Stop() { run = false; }
	static void Sweep() {
		uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
		EnumWindows((h, l) => {
			uint pid; GetWindowThreadProcessId(h, out pid);
			if (pid != me) return true;
			var cls = new StringBuilder(64); GetClassName(h, cls, 64);
			if (cls.ToString() != "#32770") return true;
			var title = new StringBuilder(256); GetWindowText(h, title, 256);
			var body = new StringBuilder();
			EnumChildWindows(h, (c, x) => { var cc = new StringBuilder(32); GetClassName(c, cc, 32); if (cc.ToString() == "Static") { var tx = new StringBuilder(512); GetWindowText(c, tx, 512); if (tx.Length > 0) body.Append(tx).Append(' '); } return true; }, IntPtr.Zero);
			lock (Seen) Seen.Add(title + " :: " + body.ToString().Trim());
			PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
			return true;
		}, IntPtr.Zero);
	}
}
'@
	[DialogKiller]::Start()
	[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
	$threadErrors = New-Object Collections.Generic.List[string]
	[Windows.Forms.Application]::add_ThreadException({ param($s, $e) $threadErrors.Add($e.Exception.GetBaseException().GetType().Name + ': ' + $e.Exception.GetBaseException().Message) })
	[IO.File]::WriteAllText((Join-Path $serverWindows 'start.bat'), "@echo off`r`njava -Xmx1G -jar server.jar nogui`r`n")
	$pump = { param($ms) $end = [DateTime]::UtcNow.AddMilliseconds($ms); while ([DateTime]::UtcNow -lt $end) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 25 } }
	$skip = 'AntiCheatDialog', 'RemoteServerConsole', 'ServerRepairDialog' # nécessitent une session active (ServerRepairDialog lance la réparation SSH dès son affichage)
	$formTypes = $assembly.GetTypes() | Where-Object { [Windows.Forms.Form].IsAssignableFrom($_) -and -not $_.IsAbstract } | Sort-Object Name
	$layoutWarnings = New-Object Collections.Generic.List[string]
	foreach ($language in 'en', 'fr') {
		& $setLanguage $language
		foreach ($type in $formTypes) {
			foreach ($once in 1) {
				$label = "Formulaire [$language] $($type.Name)"
				if ($skip -contains $type.Name) { continue }
				Step $label {
					# Les formulaires Forme* (mode local) prennent un chemin Windows ; les autres un chemin Linux émulé.
					$localForm = $type.Name -like 'Forme*'
					$stringValue = [string]$(if ($type.Name -eq 'FormeParametresServeur') { Join-Path $serverWindows 'server.properties' } elseif ($localForm) { $serverWindows } else { $serverRemote })
					$before = $threadErrors.Count; $dialogsBefore = [DialogKiller]::Seen.Count
					$form = $null; $lastError = $null
					# Un constructeur sans paramètre peut légitimement refuser (aucun serveur sélectionné) : on essaie les autres.
					foreach ($constructor in ($type.GetConstructors([Reflection.BindingFlags]'Public,NonPublic,Instance') | Sort-Object { $_.GetParameters().Count })) {
						$arguments = @()
						foreach ($p in $constructor.GetParameters()) {
							if ($p.ParameterType -eq [string]) { $arguments += $stringValue }
							elseif ($p.ParameterType -eq [bool]) { $arguments += $false }
							elseif ($p.ParameterType.IsEnum) { $arguments += [Enum]::GetValues($p.ParameterType).GetValue(0) }
							elseif ($p.ParameterType.IsSubclassOf([Delegate])) { $arguments += [Management.Automation.LanguagePrimitives]::ConvertTo($(if ($p.ParameterType -eq [Func[byte[]]]) { { , [Text.Encoding]::UTF8.GetBytes("motd=test`n") } } else { { } }), $p.ParameterType) }
							else { throw 'Paramètre non géré : ' + $p.ParameterType.Name }
						}
						try { $form = $constructor.Invoke($arguments); break } catch { $lastError = $_.Exception.InnerException }
					}
					if (-not $form) { throw $lastError }
					try {
						$form.StartPosition = 'Manual'; $form.ShowInTaskbar = $false; $form.Location = New-Object Drawing.Point(-30000, -30000)
						$form.Show(); & $pump 700
						Assert ($form.Width -ge 300 -and $form.Height -ge 200) ('Fenêtre trop petite : ' + $form.Size)
						$screen = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
						if ($form.Width -gt $screen.Width -or $form.Height -gt $screen.Height) { $layoutWarnings.Add("$label : fenêtre plus grande que l'écran ($($form.Size))") }
						foreach ($control in $form.Controls) {
							if ($control.Visible -and $control.Dock -eq 'None' -and $control.Anchor -eq 'Top, Left' -and -not $form.AutoScroll -and ($control.Right -gt $form.ClientSize.Width + 2 -or $control.Bottom -gt $form.ClientSize.Height + 2)) {
								$layoutWarnings.Add("$label : « $($control.Name) » dépasse de la fenêtre")
							}
						}
					} finally { try { $form.Close() } catch { }; $form.Dispose() }
					& $pump 150
					Assert ($threadErrors.Count -eq $before) ('Exception dans un gestionnaire : ' + ($threadErrors[$before..($threadErrors.Count - 1)] -join ' | '))
					for ($i = $dialogsBefore; $i -lt [DialogKiller]::Seen.Count; $i++) { $notes.Add("$label a affiché une boîte de dialogue : " + [DialogKiller]::Seen[$i]) }
				}
			}
		}
	}
	[DialogKiller]::Stop()
	foreach ($warning in $layoutWarnings | Select-Object -Unique) { $notes.Add('Mise en page : ' + $warning) }
}

# ---------- 10. Le bureau de l'utilisateur est intact ----------
Step 'Bureau : aucun fichier de "ServerHome Serveurs" modifié par les tests' {
	Assert ((Snapshot $desktopServers) -eq $desktopBefore) 'Le dossier des serveurs du bureau a changé pendant les tests.'
}
Step 'Aucun fichier écrit à côté de powershell.exe' {
	Assert (-not (Test-Path (Join-Path (Split-Path ([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName)) 'ServerHomeData'))) 'Dossier ServerHomeData créé hors du fixture.'
}

# ---------- Nettoyage et bilan ----------
try { $ssh.Dispose(); $sftp.Dispose() } catch { }
Get-CimInstance Win32_Process -Filter "Name='java.exe'" | Where-Object { $_.CommandLine -match 'FakeServer' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 500
try { Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction Stop } catch { $notes.Add('Dossier temporaire non supprimé : ' + $fixture) }

$failed = @($results | Where-Object { -not $_.Ok })
Write-Host ''
foreach ($note in $notes | Select-Object -Unique) { Write-Host ('[NOTE] ' + $note) }
Write-Host ('Bilan : {0} réussis, {1} en échec sur {2} vérifications.' -f ($results.Count - $failed.Count), $failed.Count, $results.Count)
foreach ($f in $failed) { Write-Host ('  - ' + $f.Name + ' : ' + $f.Detail) }
if ($failed.Count -gt 0) { exit 1 }
