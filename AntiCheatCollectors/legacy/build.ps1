# Builds the Forge 1.7.10 / 1.12.2 collectors with JDK 8 (javac --release 8 on a newer JDK also works).
# Minecraft classes are never referenced at compile time, so only the Forge jar and its libraries are required.
param(
	[Parameter(Mandatory)][string]$Jdk8,
	[Parameter(Mandatory)][string]$Forge1122Server,
	[Parameter(Mandatory)][string]$Forge1710Server,
	[string]$Output = (Join-Path $PSScriptRoot '..\artifacts')
)
$ErrorActionPreference = 'Stop'
$javac = Join-Path $Jdk8 'bin\javac.exe'
$jar = Join-Path $Jdk8 'bin\jar.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('sh-legacy-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work, $Output | Out-Null

function Build([string]$Name, [string]$Server, [string]$ForgeJar) {
	$classes = Join-Path $work $Name
	New-Item -ItemType Directory -Force $classes | Out-Null
	$libs = @(Get-ChildItem (Join-Path $Server 'libraries') -Recurse -Filter *.jar | ForEach-Object FullName)
	$classpath = (@((Join-Path $Server $ForgeJar)) + $libs) -join ';'
	$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'src\common'), (Join-Path $PSScriptRoot "src\$Name") -Recurse -Filter *.java | ForEach-Object FullName)
	& $javac -encoding UTF-8 -source 8 -target 8 -Xlint:-options -cp $classpath -d $classes $sources
	if ($LASTEXITCODE) { throw "javac failed for $Name" }
	Copy-Item (Join-Path $PSScriptRoot "src\$Name\resources\*") $classes -Recurse -Force
	if ($Name -eq 'forge1710') {
		# The ASM 4 scanner of Forge 1.7.10 silently skips classes newer than version 51; the code only needs invokedynamic, which version 51 allows.
		foreach ($file in Get-ChildItem $classes -Recurse -Filter *.class) {
			$bytes = [IO.File]::ReadAllBytes($file.FullName)
			if ($bytes[6] -eq 0 -and $bytes[7] -gt 51) { $bytes[7] = 51; [IO.File]::WriteAllBytes($file.FullName, $bytes) }
		}
	}
	return $classes
}

$versions = @(
	@{ Name = 'forge1122'; Minecraft = '1.12.2'; Server = $Forge1122Server; Jar = (Get-ChildItem $Forge1122Server -Filter 'forge-1.12.2-*.jar' | Select-Object -First 1).Name },
	@{ Name = 'forge1710'; Minecraft = '1.7.10'; Server = $Forge1710Server; Jar = (Get-ChildItem $Forge1710Server -Filter 'forge-1.7.10-*universal.jar' | Select-Object -First 1).Name }
)
foreach ($v in $versions) {
	$classes = Build $v.Name $v.Server $v.Jar
	$artifact = Join-Path $Output "serverhome-anticheat-forge-$($v.Minecraft).jar"
	if (Test-Path $artifact) { Remove-Item $artifact }
	& $jar cf $artifact -C $classes .
	if ($LASTEXITCODE) { throw "jar failed for $($v.Name)" }
	Write-Host "Built $artifact"
}
Remove-Item $work -Recurse -Force
