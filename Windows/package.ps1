param([Parameter(Mandatory)][ValidateSet('x64','x86')][string]$Arch)
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$env:PATH = "${env:ProgramFiles(x86)}\NSIS;$env:PATH"
if (!(Get-Command makensis -ErrorAction SilentlyContinue)) {
    choco install nsis -y --no-progress
    if ($LASTEXITCODE) { throw 'NSIS installation failed' }
}
$output = if ($Arch -eq 'x86') { '.build/win-publish-x86' } else { '.build/win-publish' }
python Shared/notices.py $output
if ($LASTEXITCODE) { throw 'License collection failed' }
$pfx = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
$cert = $null
try {
    if ($env:WIN_CERT_PFX -or $env:WIN_CERT_PASSWORD) {
        if (!$env:WIN_CERT_PASSWORD -or !$env:WIN_CERT_PFX) { throw 'Incomplete signing configuration' }
        [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:WIN_CERT_PFX))
        $pass = ConvertTo-SecureString $env:WIN_CERT_PASSWORD -AsPlainText -Force
        $cert = Import-PfxCertificate -FilePath $pfx -CertStoreLocation Cert:\CurrentUser\My -Password $pass |
            Where-Object HasPrivateKey | Select-Object -First 1
        if (!$cert) { throw 'No signing identity' }
        $env:WIN_SIGN_SHA1 = $cert.Thumbprint
        $env:WIN_CERT_PFX = $env:WIN_CERT_PASSWORD = $null
    } else {
        Write-Warning 'Windows Authenticode signing is not configured.'
    }
    python Windows/package.py $Arch
    if ($LASTEXITCODE) { throw 'Windows packaging failed' }
} finally {
    if ($cert) { Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey }
    Remove-Item -Force -ErrorAction SilentlyContinue $pfx
}
