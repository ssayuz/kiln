# Kiln installer for Windows PowerShell 5.1+ and PowerShell 7+
#
#   irm https://raw.githubusercontent.com/ssayuz/kiln/main/install.ps1 | iex
#
# - downloads the latest kiln.exe from GitHub Releases into %LOCALAPPDATA%\kiln\bin
# - adds that folder to your user PATH
# - adds paste support: paste Kiln code into PowerShell, press Enter, it runs
# Run it again to update.

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

    $repo = 'ssayuz/kiln'
    $dir  = Join-Path $env:LOCALAPPDATA 'kiln\bin'
    $exe  = Join-Path $dir 'kiln.exe'
    $base = "https://github.com/$repo/releases/latest/download"

    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Write-Host "Downloading kiln from $base"
    Invoke-WebRequest -Uri "$base/kiln.exe" -OutFile "$exe.download" -UseBasicParsing
    Move-Item -Force "$exe.download" $exe
    $paste = Join-Path $dir 'kiln-paste.ps1'
    Invoke-WebRequest -Uri "$base/kiln-paste.ps1" -OutFile $paste -UseBasicParsing

    # PATH
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if (-not $userPath) { $userPath = '' }
    if (($userPath -split ';') -notcontains $dir) {
        $newPath = (($userPath.TrimEnd(';')) + ';' + $dir).TrimStart(';')
        [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
        Write-Host "Added $dir to your PATH"
    }
    if (($env:Path -split ';') -notcontains $dir) { $env:Path = "$env:Path;$dir" }

    # Profile hook (Windows PowerShell and PowerShell 7). Existing profile content is kept byte for byte.
    $begin = '# >>> kiln >>>'
    $end   = '# <<< kiln <<<'
    $block = "$begin`r`n`$kilnPaste = Join-Path `$env:LOCALAPPDATA 'kiln\bin\kiln-paste.ps1'`r`nif (Test-Path `$kilnPaste) { . `$kilnPaste }`r`n$end`r`n"
    $docs  = [Environment]::GetFolderPath('MyDocuments')
    $latin = [Text.Encoding]::GetEncoding(28591)   # byte-preserving
    foreach ($p in @("$docs\WindowsPowerShell\Microsoft.PowerShell_profile.ps1",
                     "$docs\PowerShell\Microsoft.PowerShell_profile.ps1")) {
        New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
        $old = ''
        if (Test-Path $p) { $old = $latin.GetString([IO.File]::ReadAllBytes($p)) }
        $old = [regex]::Replace($old, '(?s)\r?\n?' + [regex]::Escape($begin) + '.*?' + [regex]::Escape($end) + '\r?\n?', "`r`n")
        $sep = if ($old.Length -gt 0 -and -not $old.EndsWith("`n")) { "`r`n" } else { '' }
        [IO.File]::WriteAllBytes($p, $latin.GetBytes($old + $sep + $block))
    }
    . $paste   # active in this window right away

    & $exe version
    Write-Host ''
    Write-Host 'Installed. Now you can:'
    Write-Host '  - paste Kiln code into PowerShell and press Enter'
    Write-Host '  - kiln run file.kn'
    Write-Host '  - kiln            (paste mode, also works in cmd)'
}
