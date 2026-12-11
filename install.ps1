# Kiln installer for Windows PowerShell 5.1+ and PowerShell 7+
#
#   irm https://raw.githubusercontent.com/ssayuz/kiln/main/install.ps1 | iex
#
# Downloads the latest kiln.exe from GitHub Releases into %LOCALAPPDATA%\kiln\bin
# and adds that folder to your user PATH. Run it again to update.

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

    $repo = 'ssayuz/kiln'
    $dir  = Join-Path $env:LOCALAPPDATA 'kiln\bin'
    $exe  = Join-Path $dir 'kiln.exe'
    $url  = "https://github.com/$repo/releases/latest/download/kiln.exe"

    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Write-Host "Downloading kiln from $url"
    $tmp = "$exe.download"
    Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing
    Move-Item -Force $tmp $exe

    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if (-not $userPath) { $userPath = '' }
    if (($userPath -split ';') -notcontains $dir) {
        $newPath = (($userPath.TrimEnd(';')) + ';' + $dir).TrimStart(';')
        [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
        Write-Host "Added $dir to your PATH"
    }
    if (($env:Path -split ';') -notcontains $dir) { $env:Path = "$env:Path;$dir" }

    & $exe version
    Write-Host ''
    Write-Host 'Installed. Try:'
    Write-Host '  kiln run hello.kn'
}
