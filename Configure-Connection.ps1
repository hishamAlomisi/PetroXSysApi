param([string]$Server,[string]$Database,[switch]$WindowsAuthentication,[string]$SqlUser,[SecureString]$SqlPassword,[switch]$Encrypt)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Data
Add-Type -AssemblyName System.Security
if([string]::IsNullOrWhiteSpace($Server) -or [string]::IsNullOrWhiteSpace($Database)){throw 'Server and Database are required.'}
$taskBuilder=[Data.SqlClient.SqlConnectionStringBuilder]::new()
$taskBuilder['Data Source']=$Server;$taskBuilder['Initial Catalog']=$Database;$taskBuilder['Encrypt']=[bool]$Encrypt
if($WindowsAuthentication){$taskBuilder['Integrated Security']=$true}
else {
 if([string]::IsNullOrWhiteSpace($SqlUser) -or -not $SqlPassword){throw 'SqlUser and SqlPassword SecureString are required.'}
 $taskCredential=[Management.Automation.PSCredential]::new($SqlUser,$SqlPassword)
 $taskBuilder['User ID']=$SqlUser;$taskBuilder['Password']=$taskCredential.GetNetworkCredential().Password
}
$taskFolder=Join-Path $PSScriptRoot '.local';New-Item -ItemType Directory -Path $taskFolder -Force | Out-Null
$taskEncrypted=[Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($taskBuilder.ConnectionString),[Text.Encoding]::UTF8.GetBytes('PetroX.TankDailySales.v1'),[Security.Cryptography.DataProtectionScope]::CurrentUser)
[IO.File]::WriteAllBytes((Join-Path $taskFolder 'current.connection'),$taskEncrypted)
Write-Output 'Protected database connection configured for this Windows user. No password was printed.'
