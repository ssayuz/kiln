# Kiln paste support for PowerShell (loaded from your profile by install.ps1).
#
# Paste Kiln code straight into PowerShell and press Enter: it is saved to a temp
# file and run with `kiln run`. Code is recognised when it starts with '@' or '//'.
# The input is run once its braces are balanced and it contains '@ main'.

# Windows PowerShell loads PSReadLine only after the profile has run, so load it here.
if ($Host.Name -ne 'ConsoleHost') { return }
try { Import-Module PSReadLine -ErrorAction Stop } catch { return }

Set-PSReadLineKeyHandler -Key Enter -BriefDescription KilnAwareEnter -ScriptBlock {
    $line = $null; $cursor = $null
    [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)

    if ($line -match '^\s*(@|//)') {
        $open  = ([regex]::Matches($line, '\{')).Count
        $close = ([regex]::Matches($line, '\}')).Count
        $more  = $false
        try { $more = [Console]::KeyAvailable } catch { }
        if ($open -eq 0 -or $open -gt $close -or $line -notmatch '@\s*main\b' -or $more) {
            [Microsoft.PowerShell.PSConsoleReadLine]::AddLine()   # keep collecting the paste
            return
        }
        $dir = Join-Path $env:TEMP 'kiln'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $file = Join-Path $dir 'pasted.kn'
        [IO.File]::WriteAllText($file, $line)
        [Microsoft.PowerShell.PSConsoleReadLine]::RevertLine()
        [Microsoft.PowerShell.PSConsoleReadLine]::Insert("kiln run `"$file`"")
    }
    [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
}
