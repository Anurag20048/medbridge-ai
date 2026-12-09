$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
function Run([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}
if ([Environment]::OSVersion.Platform -ne 'Win32NT') { throw 'Use Windows 11 for this script.' }
if ((Get-Item .).PSDrive.Free -lt 2GB) { throw 'At least 2 GB of free disk space is required for local dependencies.' }
foreach ($command in 'py','dotnet','node','npm.cmd','git') { Get-Command $command -ErrorAction Stop | Out-Null }
if (-not (dotnet --list-sdks | Where-Object { $_ -match '^10\.' })) { throw 'Install the .NET 10 SDK.' }
if ([int](node -p "process.versions.node.split('.')[0]") -lt 22) { throw 'Install Node.js 22 or later.' }
if (Get-Command docker -ErrorAction SilentlyContinue) { Write-Host 'Docker detected. Local mode runs without it.' }
Run py @('-3','-c','import sys; assert sys.version_info >= (3, 10), "Install Python 3.10 or later"')
Run py @('-3','-m','venv','.venv')
$python = Join-Path (Get-Location) '.venv\Scripts\python.exe'
Run $python @('-m','pip','install','-r','ai-service/requirements-dev.txt')
Run dotnet @('build','backend/MedBridge.sln')
Run npm.cmd @('--prefix','frontend','ci')
Run npm.cmd @('--prefix','frontend','run','build')
Push-Location ai-service
try { Run $python @('train.py') } finally { Pop-Location }
Push-Location backend/MedBridge.Api
try {
    if (-not (Test-Path 'medbridge.db') -and -not $env:MEDBRIDGE_ADMIN_PASSWORD) {
        $password = Read-Host 'Set the admin password (14-128 characters)' -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
        try { $env:MEDBRIDGE_ADMIN_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
    }
    Run dotnet @('bin/Debug/net10.0/MedBridge.Api.dll','--initialize')
} finally {
    Remove-Item Env:MEDBRIDGE_ADMIN_PASSWORD -ErrorAction SilentlyContinue
    Pop-Location
}
Write-Host 'Setup complete. Start MedBridge with start_windows.bat.'
