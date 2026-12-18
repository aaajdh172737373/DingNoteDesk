# Run with PowerShell 7 and a Windows .NET SDK.
param([Parameter(Mandatory)][string]$DwsExe)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $DwsExe).Path
if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne '0DB4ED09C0A9524B39980878D4B51A020A32A127BAD757B852EC1173B149EC74') {
    throw 'Expected the official Windows x64 DWS v1.0.66 executable.'
}
$root = Join-Path $PSScriptRoot ('dist/' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $root 'app'
$build = Join-Path $root 'publish'
New-Item -ItemType Directory -Path "$stage/tools" -Force | Out-Null
dotnet publish "$PSScriptRoot/DingNoteDesk.csproj" -c Release -r win-x64 --self-contained true -o $build
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Copy-Item -LiteralPath "$build/DingNoteDesk.exe" -Destination "$stage/钉钉待办便签.exe"
Copy-Item -LiteralPath $source -Destination "$stage/tools/dws.exe"
Copy-Item -LiteralPath "$PSScriptRoot/使用说明.txt" -Destination $stage
foreach ($name in @('DotNet-LICENSE.txt','WindowsDesktop-LICENSE.txt','DotNet-ThirdParty.txt','DWS/LICENSE','DWS/NOTICE','WebView2/LICENSE.txt','WebView2/NOTICE.txt')) {
    $target = Join-Path $stage "licenses/$name"
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/licenses/$name" -Destination $target
}
$zip = Join-Path $root 'DingNoteDesk-win-x64.zip'
Compress-Archive -Path "$stage/*" -DestinationPath $zip
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$root/SHA256SUMS.txt" -Value "$hash  DingNoteDesk-win-x64.zip" -Encoding ascii
Write-Output $root
