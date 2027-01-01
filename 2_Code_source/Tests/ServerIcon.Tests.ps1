param([Parameter(Mandatory = $true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
function T($name) { $assembly.GetType('ProjetInfo.' + $name, $true) }
function Inner($e) { while ($e.InnerException) { $e = $e.InnerException }; $e }
function Invoke-Static($type, $name, [object[]]$arguments = @()) { (T $type).GetMethod($name, $flags).Invoke($null, $arguments) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$results = 0
function Check($condition, $message) { Assert $condition $message; $script:results++ }
function Throws($body) { try { & $body | Out-Null; return $null } catch { return (Inner $_.Exception).Message } }
function SameBytes($a, $b) { [Linq.Enumerable]::SequenceEqual([byte[]]$a, [byte[]]$b) }

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ServerHome-Icon-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
function Convert-Image($path) {
	$args2 = [object[]]@([string]$path, [int]0, [int]0)
	$png = (T 'ServerIcon').GetMethod('ConvertFile', $flags).Invoke($null, $args2)
	[pscustomobject]@{ Png = [byte[]]$png; Width = $args2[1]; Height = $args2[2] }
}
function Make-Image($name, $width, $height, $format, $color) {
	$path = Join-Path $fixture $name
	$bitmap = New-Object Drawing.Bitmap $width, $height
	$g = [Drawing.Graphics]::FromImage($bitmap)
	$g.Clear($color)
	$g.Dispose()
	if ($format -eq 'Icon') {
		$icon = [Drawing.Icon]::FromHandle($bitmap.GetHicon())
		$stream = [IO.File]::Create($path); $icon.Save($stream); $stream.Dispose()
	} else { $bitmap.Save($path, [Drawing.Imaging.ImageFormat]::$format) }
	$bitmap.Dispose()
	$path
}
function Decode($png) {
	$stream = New-Object IO.MemoryStream (, $png)
	$bitmap = New-Object Drawing.Bitmap $stream
	$copy = New-Object Drawing.Bitmap $bitmap
	$bitmap.Dispose(); $stream.Dispose()
	$copy
}
$red = [Drawing.Color]::FromArgb(255, 220, 30, 30)

try {
	# --- Conversion -------------------------------------------------------------------------------------
	$wide = Convert-Image (Make-Image 'wide.png' 400 100 'Png' $red)
	Check (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $wide.Png)) 'wide image gives a valid 64x64 PNG'
	Check (($wide.Width -eq 400) -and ($wide.Height -eq 100)) 'source size reported'
	$bmp = Decode $wide.Png
	Check (($bmp.Width -eq 64) -and ($bmp.Height -eq 64)) 'output is 64x64'
	Check ($bmp.GetPixel(32, 2).A -eq 0) 'wide image is letterboxed (transparent margin above)'
	Check ($bmp.GetPixel(32, 61).A -eq 0) 'wide image is letterboxed (transparent margin below)'
	$mid = $bmp.GetPixel(32, 32)
	Check (($mid.A -eq 255) -and ($mid.R -gt 200) -and ($mid.G -lt 60)) 'image content kept, not distorted'
	Check (($bmp.GetPixel(1, 32).A -gt 200)) 'wide image reaches the left edge'
	$bmp.Dispose()

	$tall = Convert-Image (Make-Image 'tall.png' 100 1000 'Png' $red)
	$bmp = Decode $tall.Png
	Check (($bmp.GetPixel(2, 32).A -eq 0) -and ($bmp.GetPixel(32, 2).A -gt 200)) 'tall image is pillarboxed'
	$bmp.Dispose()

	$square = Convert-Image (Make-Image 'square.jpg' 1000 1000 'Jpeg' $red)
	$bmp = Decode $square.Png
	Check ((Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $square.Png)) -and ($bmp.GetPixel(0, 0).A -eq 255) -and ($bmp.GetPixel(63, 63).A -eq 255)) 'square JPG fills the whole icon (no edge halo)'
	$bmp.Dispose()

	foreach ($case in @(@('a.gif', 'Gif'), @('a.bmp', 'Bmp'), @('a.tif', 'Tiff'), @('a.ico', 'Icon'))) {
		$r = Convert-Image (Make-Image $case[0] 48 48 $case[1] $red)
		Check (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $r.Png)) "$($case[1]) converted"
	}
	$tiny = Convert-Image (Make-Image 'tiny.png' 1 1 'Png' $red)
	Check (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $tiny.Png)) '1x1 image upscaled'
	$already = Convert-Image (Make-Image 'exact.png' 64 64 'Png' $red)
	Check (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $already.Png)) '64x64 image accepted'

	# --- Refus --------------------------------------------------------------------------------------------
	$junk = Join-Path $fixture 'junk.png'; [IO.File]::WriteAllText($junk, 'not an image at all')
	Check ((Throws { Convert-Image $junk }) -match 'not a supported image') 'text renamed .png refused'
	$empty = Join-Path $fixture 'empty.png'; [IO.File]::WriteAllBytes($empty, [byte[]]@())
	Check ($null -ne (Throws { Convert-Image $empty })) 'empty file refused'
	Check ($null -ne (Throws { Convert-Image (Join-Path $fixture 'missing.png') })) 'missing file refused'
	Check ($null -ne (Throws { Convert-Image (Make-Image 'huge.png' 16001 1 'Png' $red) })) 'absurd dimensions refused'
	$small = Decode $wide.Png
	$ms = New-Object IO.MemoryStream; $thumb = New-Object Drawing.Bitmap $small, 32, 32; $thumb.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
	Check (-not (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $ms.ToArray()))) '32x32 PNG is not a valid icon'
	Check (-not (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, [byte[]]@(1, 2, 3)))) 'garbage is not a valid icon'
	Check (-not (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, $null))) 'null is not a valid icon'
	$small.Dispose(); $thumb.Dispose(); $ms.Dispose()

	# --- Envoi / lecture / suppression (disque Ã©mulÃ©) -------------------------------------------------
	$paths = T 'AppDataPaths'
	foreach ($name in 'Root', 'Temporary', 'Settings', 'Logs', 'ApplicationLogs', 'SshKeys', 'WindowsServers', 'UbuntuDownloads', 'UbuntuLogExports', 'WindowsLogExports') { $paths.GetField($name, $flags).SetValue($null, (Join-Path $fixture $name)) }
	(T 'LocalPaths').GetField('JavaRoot', $flags).SetValue($null, (Join-Path $fixture 'Java'))
	Invoke-Static 'AppDataPaths' 'EnsureDirectories'
	(T 'Form_connection').GetField('IP', $flags).SetValue($null, 'localhost')
	(T 'Form_connection').GetField('Nom_serveur', $flags).SetValue($null, 'fixture')
	(T 'Form_connection').GetField('MotDePasseGlobal', $flags).SetValue($null, 'x')
	(T 'HostMode').GetProperty('IsLocal', $flags).SetValue($null, $true)
	(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')
	$serverWin = Invoke-Static 'HostMode' 'ToWindows' @('/home/fixture/VosServeurs/survie')
	[IO.Directory]::CreateDirectory($serverWin) | Out-Null
	$iconFile = Join-Path $serverWin 'server-icon.png'

	Check ($null -eq (Invoke-Static 'ServerIcon' 'Read' @('survie'))) 'no icon yet -> null'
	Invoke-Static 'ServerIcon' 'Save' @('survie', $wide.Png)
	Check (SameBytes ([IO.File]::ReadAllBytes($iconFile)) $wide.Png) 'icon written as server-icon.png'
	Check (@(Get-ChildItem $serverWin -Filter '*.serverhome-tmp').Count -eq 0) 'no temporary file left'
	Check (SameBytes (Invoke-Static 'ServerIcon' 'Read' @('survie')) $wide.Png) 'icon read back'
	Invoke-Static 'ServerIcon' 'Save' @('survie', $square.Png)
	Check (SameBytes ([IO.File]::ReadAllBytes($iconFile)) $square.Png) 'icon replaced'
	$bad = Throws { Invoke-Static 'ServerIcon' 'Save' @('survie', [byte[]]@(1, 2, 3)) }
	Check (($null -ne $bad) -and (SameBytes ([IO.File]::ReadAllBytes($iconFile)) $square.Png)) 'invalid icon refused, existing icon untouched'
	Check ($null -ne (Throws { Invoke-Static 'ServerIcon' 'Save' @('absent', $wide.Png) })) 'missing server folder refused'
	foreach ($name in '../x', 'a/b', 'a\b', '..', '', ' ') { Check ($null -ne (Throws { Invoke-Static 'ServerIcon' 'Save' @($name, $wide.Png) })) "unsafe server name refused: '$name'" }

	# --- FenÃªtre : dÃ©pÃ´t d'une image puis enregistrement --------------------------------------------------
	[IO.File]::Delete($iconFile)
	$drop = Make-Image 'drop.jpg' 300 200 'Jpeg' $red
	$dialog = [Activator]::CreateInstance((T 'ServerIconDialog'), [Reflection.BindingFlags]'Public,NonPublic,Instance', $null, @('survie', [string]$drop), $null)
	function Field($o, $n) { $o.GetType().GetField($n, $flags).GetValue($o) }
	function Pump($condition, $ms) { $until = [DateTime]::UtcNow.AddMilliseconds($ms); while (-not (& $condition) -and [DateTime]::UtcNow -lt $until) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20 } }
	try {
		$dialog.StartPosition = 'Manual'; $dialog.Location = New-Object Drawing.Point -30000, -30000
		$dialog.Show()
		$save = Field $dialog 'save'
		Pump { $save.Enabled } 8000
		Check $save.Enabled 'dropped image prepared, save enabled'
		Check ($dialog.Text -match 'survie') 'dialog names the selected server'
		Check ((Field $dialog 'dropZone').AllowDrop -and (Field $dialog 'preview').AllowDrop -and (Field $dialog 'hint').AllowDrop) 'drop zone accepts files'
		$save.PerformClick()
		Pump { Test-Path $iconFile } 8000
		Pump { -not (Field $dialog 'busy') } 8000
		Check (Test-Path $iconFile) 'icon saved from the dialog'
		Check (Invoke-Static 'ServerIcon' 'IsValidIcon' @(, ([byte[]][IO.File]::ReadAllBytes($iconFile)))) 'saved file is a valid 64x64 PNG'
		Check ((Field $dialog 'status').Text -match 'Restart the server') 'dialog asks to restart the server'
		Check (-not $save.Enabled) 'save disabled once saved'
		Check ((Field $dialog 'remove').Enabled) 'remove enabled when the server has an icon'
		$load = $dialog.GetType().GetMethod('LoadFile', $flags)
		$load.Invoke($dialog, @([string]$junk, $false)) | Out-Null
		Check ((Field $dialog 'status').Text -match 'not a supported image') 'bad file reported in the dialog'
		Check (-not $save.Enabled) 'bad file does not enable save'
	} finally { $dialog.Close(); $dialog.Dispose() }

	# --- Bouton de l'Ã©cran de choix de version ---------------------------------------------------------
	$form = [Activator]::CreateInstance((T 'Form_choix_versions'), [Reflection.BindingFlags]'Public,NonPublic,Instance', $null, @([Activator]::CreateInstance((T 'ServerSetupMode')), 'survie'), $null)
	try {
		$button = Field $form 'btn_serverIcon'
		$retour = $form.Controls.Find('btn_retour', $true)[0]
		Check ($null -ne $button -and $button.AllowDrop -and $button.Text -match 'Server icon') 'version screen has the server icon button that accepts drops'
		Check (($button.Right -le $form.ClientSize.Width) -and ($button.Left -gt $retour.Right) -and ($button.Top -ge 0)) 'button inside the window, clear of Back'
	} finally { $form.Dispose() }
	"ServerIcon tests: $results checks passed."
} finally {
	Remove-Item $fixture -Recurse -Force -ErrorAction SilentlyContinue
}
