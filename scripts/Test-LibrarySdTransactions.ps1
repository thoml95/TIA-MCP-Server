param(
    [string]$ExecutablePath = (Join-Path $PSScriptRoot '..\src\bin\Debug\net48\TiaOpennessMcp.exe'),
    [string]$ApiDirectory = 'C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48',
    [int]$TiaProcessId,
    [string]$ExpectedProjectPath,
    [string]$PlcName,
    [string]$GroupPath = '',
    # Optional: a prepared in-work FB library type used only for the override rollback test.
    [string]$OverrideTypeName = '',
    [switch]$AllowRollbackTests
)

# Optional live test for tia_create_library_type_from_sd (PR 6): early validation and a real rollback of a project
# transaction in a disposable project copy. It writes only inside transactions that it rolls back itself; it never
# saves, downloads or deletes. Run it only with explicit approval and only against a copy of a project.
$ErrorActionPreference = 'Stop'
if (-not $AllowRollbackTests) {
    Write-Output 'NOT RUN: pass -AllowRollbackTests together with -TiaProcessId, -ExpectedProjectPath and -PlcName (disposable project copy only).'
    exit 0
}
if (-not $TiaProcessId -or [string]::IsNullOrWhiteSpace($ExpectedProjectPath) -or [string]::IsNullOrWhiteSpace($PlcName)) {
    throw 'Live library tests require -TiaProcessId, an absolute -ExpectedProjectPath and -PlcName.'
}
if (-not [System.IO.Path]::IsPathRooted($ExpectedProjectPath)) { throw '-ExpectedProjectPath must be absolute.' }

$ExecutablePath = (Resolve-Path -LiteralPath $ExecutablePath).Path
$binaryDirectory = Split-Path $ExecutablePath
$temporary = Join-Path ([System.IO.Path]::GetTempPath()) ('tia-libsd-live-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    $testExe = Join-Path $temporary 'LibrarySdTransactionTests.exe'
    $references = @(
        "/r:$ExecutablePath"
        "/r:$ApiDirectory\Siemens.Engineering.Base.dll"
        "/r:$binaryDirectory\System.Text.Json.dll"
        "/r:$binaryDirectory\System.Memory.dll"
        "/r:$binaryDirectory\Microsoft.Bcl.AsyncInterfaces.dll"
    )
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /nowarn:1685,1701,1702 "/out:$testExe" @references (Join-Path $PSScriptRoot 'Test-LibrarySdTransactions.cs')
    if ($LASTEXITCODE -ne 0) { throw "Live library test compilation failed: $LASTEXITCODE" }
    Copy-Item -LiteralPath ($ExecutablePath + '.config') -Destination ($testExe + '.config')
    & $testExe $binaryDirectory $ApiDirectory "$TiaProcessId" $ExpectedProjectPath $PlcName $GroupPath $OverrideTypeName
    if ($LASTEXITCODE -ne 0) { throw "Live library transaction tests failed: $LASTEXITCODE" }
}
finally {
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
