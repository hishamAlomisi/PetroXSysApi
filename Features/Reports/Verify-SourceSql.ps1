param([string]$ProtectedConnectionFile=(Join-Path $PSScriptRoot '../../.local/current.connection'),[string]$ResultFile)
$ErrorActionPreference='Stop'
$taskConnectionFile=[IO.Path]::GetFullPath($ProtectedConnectionFile)
$taskBytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($taskConnectionFile),[Text.Encoding]::UTF8.GetBytes('PetroX.TankDailySales.v1'),[Security.Cryptography.DataProtectionScope]::CurrentUser)
$taskBuilder=[Data.SqlClient.SqlConnectionStringBuilder]::new([Text.Encoding]::UTF8.GetString($taskBytes))
$taskBuilder['Application Name']='PetroXApi_Reporting_ReadOnly_Verifier'
$taskConnection=[Data.SqlClient.SqlConnection]::new($taskBuilder.ConnectionString)
$taskResults=[Collections.Generic.List[object]]::new()
try {
 $taskConnection.Open()
 $taskChoose=[Data.SqlClient.SqlCommand]::new("SELECT TOP 3 d.AccountID,COUNT_BIG(*) AS Rows FROM dbo.tblEntriesDetails d INNER JOIN dbo.tblEntries e ON e.ID=d.ParentID INNER JOIN dbo.tblAccounts a ON a.ID=d.AccountID WHERE e.Debited=1 AND a.AccountType=N'فرعي' GROUP BY d.AccountID HAVING COUNT_BIG(*) BETWEEN 2 AND 50 ORDER BY COUNT_BIG(*) DESC,d.AccountID",$taskConnection)
 $taskReader=$taskChoose.ExecuteReader();$taskAccounts=[Collections.Generic.List[long]]::new()
 while($taskReader.Read()){$taskAccounts.Add([Convert]::ToInt64($taskReader[0]))}
 $taskReader.Dispose();$taskChoose.Dispose()
 if($taskAccounts.Count -eq 0){throw 'No suitable small posted account fixture exists.'}
 $taskAsOf=[DateTime]::Today
 $taskSql=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Sql/OneAccountStatement.sql') -Raw
 foreach($taskAccount in $taskAccounts){
  $taskExpected=[Collections.Generic.Dictionary[string,decimal]]::new()
  $taskOracle=[Data.SqlClient.SqlCommand]::new('SELECT c.CurrencyName,SUM(CONVERT(decimal(38,4),d.Amount)) AS Balance FROM dbo.tblEntriesDetails d INNER JOIN dbo.tblEntries e ON e.ID=d.ParentID INNER JOIN dbo.tblCurrencies c ON c.ID=d.CurrencyID WHERE d.AccountID=@account AND e.Debited=1 AND e.TheDate<@end GROUP BY c.CurrencyName',$taskConnection)
  $taskOracle.Parameters.Add('@account',[Data.SqlDbType]::BigInt).Value=$taskAccount
  $taskOracle.Parameters.Add('@end',[Data.SqlDbType]::DateTime).Value=$taskAsOf.AddDays(1)
  $taskReader=$taskOracle.ExecuteReader()
  while($taskReader.Read()){$taskExpected[[Convert]::ToString($taskReader[0])]=[Convert]::ToDecimal($taskReader[1])}
  $taskReader.Dispose();$taskOracle.Dispose()
  foreach($taskShowBalance in @($true,$false)){
   $taskCommand=[Data.SqlClient.SqlCommand]::new($taskSql,$taskConnection);$taskCommand.CommandTimeout=90
   $taskCommand.Parameters.Add('@AccountID',[Data.SqlDbType]::BigInt).Value=$taskAccount
   $taskCommand.Parameters.Add('@CurrencyID',[Data.SqlDbType]::BigInt).Value=[DBNull]::Value
   $taskCommand.Parameters.Add('@DateFrom',[Data.SqlDbType]::Date).Value=[DateTime]::new(2010,1,1)
   $taskCommand.Parameters.Add('@DateTo',[Data.SqlDbType]::Date).Value=$taskAsOf
   $taskCommand.Parameters.Add('@WithoutLastBalance',[Data.SqlDbType]::Bit).Value=$false
   $taskCommand.Parameters.Add('@ShowBalance',[Data.SqlDbType]::Bit).Value=$taskShowBalance
   $taskCommand.Parameters.Add('@DocType',[Data.SqlDbType]::NVarChar,50).Value=[DBNull]::Value
   $taskCommand.Parameters.Add('@ShowInvoiceDetails',[Data.SqlDbType]::Bit).Value=$false
   $taskCommand.Parameters.Add('@UserID',[Data.SqlDbType]::BigInt).Value=[DBNull]::Value
   $taskCommand.Parameters.Add('@FiscalYear',[Data.SqlDbType]::VarChar,50).Value=[DBNull]::Value
   $taskCommand.Parameters.Add('@Side',[Data.SqlDbType]::TinyInt).Value=0
   $taskCommand.Parameters.Add('@IncludeConformingNotes',[Data.SqlDbType]::Bit).Value=$true
   $taskCommand.Parameters.Add('@RoundDigits',[Data.SqlDbType]::Int).Value=2
   $taskReader=$taskCommand.ExecuteReader();$taskRows=0;$taskClosing=[Collections.Generic.Dictionary[string,decimal]]::new()
   while($taskReader.Read()){
    $taskRows++
    $taskMarker=if($taskShowBalance){[Convert]::ToString($taskReader['الرصيد'])}else{[Convert]::ToString($taskReader['العملة'])}
    if($taskMarker -eq 'الرصيد'){
     $taskDebit=[Convert]::ToString($taskReader['مدين']);$taskCredit=[Convert]::ToString($taskReader['دائن'])
     $taskDebitValue=if($taskDebit){[decimal]::Parse($taskDebit,[Globalization.CultureInfo]::InvariantCulture)}else{[decimal]0}
     $taskCreditValue=if($taskCredit){[decimal]::Parse($taskCredit,[Globalization.CultureInfo]::InvariantCulture)}else{[decimal]0}
     $taskClosing[[Convert]::ToString($taskReader['Currency'])]=$taskCreditValue-$taskDebitValue
    }
   }
   $taskReader.Dispose();$taskCommand.Dispose()
   foreach($taskCurrency in $taskClosing.Keys){if(-not $taskExpected.ContainsKey($taskCurrency) -or $taskClosing[$taskCurrency] -ne $taskExpected[$taskCurrency]){throw 'Original statement closing balance disagrees with direct posted-ledger decimal SUM.'}}
   if($taskClosing.Count -eq 0){throw 'Statement omitted currency closing rows.'}
   $taskResults.Add([ordered]@{ShowBalance=$taskShowBalance;Rows=$taskRows;CurrencyClosingsVerified=$taskClosing.Count;Passed=$true})
  }
 }
 $taskOutput=[ordered]@{Passed=$true;DatabaseEngine=$taskConnection.ServerVersion;Cases=$taskResults.Count;Checks=$taskResults;SourceQuerySha256=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'Sql/OneAccountStatement.sql')).Hash;BusinessWrites=$false;Utc=[DateTime]::UtcNow.ToString('o')}
 $taskText=$taskOutput | ConvertTo-Json -Depth 6
 if($ResultFile){[IO.File]::WriteAllText([IO.Path]::GetFullPath($ResultFile),$taskText,[Text.UTF8Encoding]::new($false))}
 $taskText
} finally {$taskConnection.Dispose();[Array]::Clear($taskBytes,0,$taskBytes.Length)}
