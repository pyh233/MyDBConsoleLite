param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
$tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
    Sort-Object FullName -Descending | Select-Object -First 1
if (!$tool -or !$env:WIN_SIGN_SHA1) { throw 'Missing SignTool or signing identity' }
& $tool.FullName sign /sha1 $env:WIN_SIGN_SHA1 /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $Path
if ($LASTEXITCODE) { throw "Failed signing $Path" }
& $tool.FullName verify /pa /all /v $Path
if ($LASTEXITCODE) { throw "Invalid signature for $Path" }
