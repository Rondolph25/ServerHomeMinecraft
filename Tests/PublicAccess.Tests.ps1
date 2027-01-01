param([Parameter(Mandatory = $true)][string]$AssemblyPath)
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
function SetField($o, $n, $v) { $o.GetType().GetField($n, $flags).SetValue($o, $v) }
(T 'AppLanguage').GetProperty('CurrentCode', $flags).SetValue($null, 'en')
function PA($name, [object[]]$a) { Invoke-Static 'PublicAccess' $name $a }

# --- Port du serveur ---------------------------------------------------------------------------------
Check ((PA 'ParseServerPort' @("#x`nserver-port=25566`nmotd=hi`n")) -eq 25566) 'port read'
Check ((PA 'ParseServerPort' @("motd=hi`n")) -eq 25565) 'default port when absent'
Check ((PA 'ParseServerPort' @("server-port=`n")) -eq 25565) 'default port when empty'
Check ((PA 'ParseServerPort' @("server-port=1`r`nserver-port = 30000`r`n")) -eq 30000) 'last occurrence wins, CRLF and spaces'
Check ((PA 'ParseServerPort' @("# server-port=1234`n")) -eq 25565) 'commented line ignored'
Check ((PA 'ParseServerPort' @("query.port=1234`n")) -eq 25565) 'other keys ignored'
foreach ($bad in 'abc', '0', '70000', '-5', '25565x') { Check ($null -ne (Throws { PA 'ParseServerPort' @("server-port=$bad`n") })) "invalid port refused: $bad" }

# --- Sortie de ss ------------------------------------------------------------------------------------
$ss = "LISTEN 0 100 *:25565 *:* users:((`"java`",pid=1,fd=1))`nLISTEN 0 4096 127.0.0.1:25575 0.0.0.0:*`nLISTEN 0 128 [::]:22 [::]:*`nLISTEN 0 5 [::1]:9000 [::]:*`nLISTEN 0 5 127.0.0.53%lo:53 0.0.0.0:*`n"
Check ((PA 'ParseListening' @($ss, 25565)).ToString() -eq 'Open') 'wildcard listener is open'
Check ((PA 'ParseListening' @($ss, 25575)).ToString() -eq 'LoopbackOnly') 'loopback listener detected'
Check ((PA 'ParseListening' @($ss, 9000)).ToString() -eq 'LoopbackOnly') 'ipv6 loopback detected'
Check ((PA 'ParseListening' @($ss, 53)).ToString() -eq 'LoopbackOnly') 'loopback with interface suffix'
Check ((PA 'ParseListening' @($ss, 22)).ToString() -eq 'Open') 'ipv6 wildcard is open'
Check ((PA 'ParseListening' @($ss, 2556)).ToString() -eq 'None') 'a port prefix does not match'
Check ((PA 'ParseListening' @($null, 25565)).ToString() -eq 'None') 'empty output: none'
Check ((PA 'ParseListening' @("UNCONN 0 0 0.0.0.0:19132 0.0.0.0:*`n", 19132)).ToString() -eq 'Open') 'udp listener'
Check ((PA 'ParseListening' @("127.0.0.1:25565`nLISTEN 0 1 0.0.0.0:25565 x`n", 25565)).ToString() -eq 'Open') 'malformed line ignored, real listener found'

# --- IP ----------------------------------------------------------------------------------------------
Check ((PA 'ParsePublicIp' @("203.0.113.7`n")) -eq '203.0.113.7') 'ipv4 parsed'
Check ((PA 'ParsePublicIp' @("2001:db8::1")) -eq '2001:db8::1') 'ipv6 parsed'
foreach ($bad in '', 'hello', '<html>1.2.3.4</html>', '1.2.3', '999.1.1.1', '1.2.3.4 extra', $null) { Check ($null -eq (PA 'ParsePublicIp' @($bad))) "bad ip refused: [$bad]" }
Check ((PA 'ParseRouteSource' @("1.1.1.1 via 192.168.1.1 dev eth0 src 192.168.1.20 uid 1000`n    cache")) -eq '192.168.1.20') 'route source parsed'
Check ($null -eq (PA 'ParseRouteSource' @('nothing here'))) 'route source absent'

# --- Nom de domaine et DNS ---------------------------------------------------------------------------
foreach ($good in 'mc.example.com', 'MC.Example.COM.', 'play-1.my.server.fr', ' a.bc ') { Check ($null -eq (PA 'ValidateDomain' @($good))) "valid domain: [$good]" }
foreach ($bad in '', 'localhost', '1.2.3.4', 'a b.com', 'mc.exam_ple.com', '-a.com', 'a-.com', 'mc..example.com', "mc.example.com`nevil", "mc.exemple.f$([char]0xE9)", ('a' * 64 + '.com'), $null) { Check ($null -ne (PA 'ValidateDomain' @($bad))) "invalid domain: [$bad]" }
Check ((PA 'ShareAddress' @('mc.example.com', 25565)) -eq 'mc.example.com') 'default port omitted'
Check ((PA 'ShareAddress' @('203.0.113.7', 25566)) -eq '203.0.113.7:25566') 'custom port appended'
Check ((PA 'ShareAddress' @('2001:db8::1', 25566)) -eq '[2001:db8::1]:25566') 'ipv6 bracketed'
$dns = PA 'DnsRecords' @('MC.Example.com.', '203.0.113.7', 25565)
Check ($dns -match '^A\s+mc\.example\.com\s+203\.0\.113\.7$') 'A record only on the default port'
$dns = PA 'DnsRecords' @('mc.example.com', '203.0.113.7', 25570)
Check ($dns -match 'A\s+mc\.example\.com\s+203\.0\.113\.7' -and $dns -match '_minecraft\._tcp\.mc\.example\.com\s+0 5 25570 mc\.example\.com\.') 'SRV record on a custom port'
Check ((PA 'DnsRecords' @('mc.example.com', '2001:db8::1', 25565)) -match '^AAAA\s') 'AAAA for ipv6'
Check ($null -ne (Throws { PA 'DnsRecords' @('bad domain', '203.0.113.7', 25565) })) 'DNS refused for a bad domain'
Check ($null -ne (Throws { PA 'DnsRecords' @('mc.example.com', 'nope', 25565) })) 'DNS refused for a bad ip'
Check ((PA 'FirewallCommands' @(25565, $null)) -eq 'sudo ufw allow 25565/tcp') 'ufw TCP command'
Check ((PA 'FirewallCommands' @(25566, 19132)) -eq "sudo ufw allow 25566/tcp`nsudo ufw allow 19132/udp") 'ufw TCP + Bedrock UDP'

# --- Rapport -----------------------------------------------------------------------------------------
$r = [Activator]::CreateInstance((T 'PublicAccessReport'), $true)
SetField $r 'Port' 25566; SetField $r 'PublicIp' '203.0.113.7'; SetField $r 'Listening' ([Enum]::Parse((T 'ListenState'), 'Open')); SetField $r 'Reachable' $true
$text = PA 'BuildReport' @($r, '')
Check ($text -match 'Java port \(TCP\): 25566' -and $text -match 'Server listening: yes' -and $text -match 'Address to share: 203\.0\.113\.7:25566') 'report with IP'
Check ((PA 'BuildReport' @($r, 'mc.example.com')) -match 'Address to share: mc\.example\.com:25566') 'report with a domain'
Check ((PA 'BuildReport' @($r, 'bad domain')) -match 'Address to share: 203\.0\.113\.7:25566') 'invalid domain ignored in the report'
Check (-not ($text -match '(?m)^! ')) 'no warning on a healthy server'
SetField $r 'Listening' ([Enum]::Parse((T 'ListenState'), 'LoopbackOnly')); SetField $r 'LocalIp' '192.168.1.20'; SetField $r 'Reachable' $false; SetField $r 'UfwActive' $true
$warnings = PA 'Warnings' @($r)
Check ($warnings.Count -eq 3 -or $warnings.Count -eq 4) 'warnings raised'
$joined = $warnings -join "`n"
Check ($joined -match '127\.0\.0\.1' -and $joined -match 'behind a router' -and $joined -match 'ufw is active') 'loopback, NAT and ufw warnings'
SetField $r 'PublicIp' $null
Check ((PA 'BuildReport' @($r, '')) -notmatch 'Address to share') 'no address without IP or domain'
Check ((PA 'BuildReport' @($r, '')) -match 'not detected') 'undetected IP reported'

# --- Mode local et test de connexion ------------------------------------------------------------------
$local = (T 'HostMode').GetProperty('IsLocal', $flags)
$local.SetValue($null, $true)
try { Check ((Throws { PA 'Inspect' @('/home/u/VosServeurs/s') }) -match 'only available') 'local mode refused' }
finally { $local.SetValue($null, $true) }
$listener = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0); $listener.Start()
try {
	$open = $listener.LocalEndpoint.Port
	Check ((PA 'CheckReachableAsync' @('127.0.0.1', $open, 3000)).GetAwaiter().GetResult() -eq $true) 'open port reachable'
}
finally { $listener.Stop() }
Check ((PA 'CheckReachableAsync' @('127.0.0.1', $open, 3000)).GetAwaiter().GetResult() -eq $false) 'closed port not reachable'
Check ($null -eq (PA 'CheckReachableAsync' @($null, 25565, 1000)).GetAwaiter().GetResult()) 'no IP: reachability unknown'

# --- Formulaire --------------------------------------------------------------------------------------
$dialog = [Activator]::CreateInstance((T 'PublicAccessDialog'), $flags, $null, @('', ''), $null)
try {
	Check ($dialog.Text.Length -gt 0) 'dialog created'
	foreach ($n in 'analyze', 'copyAddress', 'copyDns', 'copyFirewall') { Check (-not $dialog.GetType().GetField($n, $flags).GetValue($dialog).Enabled) "$n disabled before any analysis" }
	SetField $dialog 'last' $r
	$dialog.GetType().GetField('domain', $flags).GetValue($dialog).Text = 'mc.example.com'
	Check ($dialog.GetType().GetField('report', $flags).GetValue($dialog).Text -match 'Server listening') 'report re-rendered when the domain changes'
	Check ($dialog.GetType().GetField('copyFirewall', $flags).GetValue($dialog).Enabled) 'firewall copy enabled after analysis'
	Check (-not $dialog.GetType().GetField('copyDns', $flags).GetValue($dialog).Enabled) 'DNS copy disabled without public IP'
	SetField $r 'PublicIp' '203.0.113.7'
	$dialog.GetType().GetField('domain', $flags).GetValue($dialog).Text = 'mc.example.org'
	Check ($dialog.GetType().GetField('copyDns', $flags).GetValue($dialog).Enabled) 'DNS copy enabled with IP and valid domain'
	$dialog.GetType().GetField('domain', $flags).GetValue($dialog).Text = 'bad domain'
	Check (-not $dialog.GetType().GetField('copyDns', $flags).GetValue($dialog).Enabled) 'DNS copy disabled for an invalid domain'
}
finally { $dialog.Dispose() }

Write-Host "PublicAccess tests: $results/$results OK"
