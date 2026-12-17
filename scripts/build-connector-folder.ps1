param(
    # Where to create the folders, e.g. "$env:USERPROFILE\Desktop\Inventor AI".
    [Parameter(Mandatory = $true)]
    [string]$OutputRoot,
    [string]$Version = "1.0.0",
    # Build the Claude Desktop extension (.mcpb) with npx @anthropic-ai/mcpb (needs Node.js and internet).
    [switch]$SkipMcpb,
    # Public release: auto-approve OFF, LICENSE + notices included, and InventorConnector-Setup.zip for GitHub Releases.
    [switch]$Public
)

# Builds, from the dist\ output of scripts\build-dist.ps1:
#   <OutputRoot>\Inventor Connector\         one-click installer for this PC (add-in + MCP server + Claude Desktop,
#                                            auto-approve ON)
#   <OutputRoot>\Claude extension\          Inventor-Connector.mcpb: the MCP server as a Claude Desktop extension
#   <OutputRoot>\Autodesk App Store\        store zip (auto-approve off), icon, help page

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Write-Text([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text.Replace("`r`n", "`n").Replace("`n", "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
}

$work = $null
try {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $dist = Join-Path $repoRoot "dist"
    $profileZip = Join-Path $dist "InventorAssemblyGen.AutodeskProfile.zip"
    if (-not (Test-Path -LiteralPath $profileZip -PathType Leaf)) { throw "Run scripts\build-dist.ps1 first: $profileZip is missing." }

    $OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)
    $connector = Join-Path $OutputRoot "Inventor Connector"
    $extension = Join-Path $OutputRoot "Claude extension"
    $store = Join-Path $OutputRoot "Autodesk App Store"
    foreach ($dir in $connector, $extension, $store) {
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
        New-Item -ItemType Directory -Path $dir | Out-Null
    }

    # ---- 1. one-click connector for this PC
    $package = Join-Path $connector "files"
    [System.IO.Compression.ZipFile]::ExtractToDirectory($profileZip, $package)
    Write-Text (Join-Path $connector "Install Inventor Connector.bat") @'
@echo off
title Install Inventor Connector
echo Installs the Inventor Assembly Generator add-in, the MCP server and the Claude Desktop connection.
echo Auto-approve is turned ON: AI changes to your Inventor models apply without asking (they are still logged).
echo.
tasklist /FI "IMAGENAME eq Inventor.exe" 2>nul | find /I "Inventor.exe" >nul
if not errorlevel 1 (
  echo Inventor is running. Close Inventor, then run this again.
  pause
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0files\Install-InventorAssemblyGen.ps1" -AutoApprove
if errorlevel 1 (
  echo.
  echo Installation FAILED. See the message above.
  pause
  exit /b 1
)
echo.
echo Done. Start Inventor 2027, then restart Claude Desktop.
pause
'@
    Write-Text (Join-Path $connector "Turn auto-approve OFF.bat") @'
@echo off
del "%LOCALAPPDATA%\InventorAssemblyGen\connector-settings.json" 2>nul
echo Auto-approve is OFF. Inventor now asks before every AI change.
pause
'@
    Write-Text (Join-Path $connector "README.txt") @'
Inventor Connector - one-click install
======================================

1. Close Inventor.
2. Double-click "Install Inventor Connector.bat".
3. Start Inventor 2027 (the "Assembly Generator" tab appears), then restart Claude Desktop.

It installs, for your Windows user only (no administrator rights needed):
- the Inventor add-in       %APPDATA%\Autodesk\ApplicationPlugins\InventorAssemblyGen.bundle
- the MCP server            %LOCALAPPDATA%\InventorAssemblyGen\Cli\InventorAssemblyGen.Cli.exe (no .NET install needed)
- the Claude Desktop entry  "inventor" in %APPDATA%\Claude\claude_desktop_config.json (the old file is backed up)
- LM Studio snippet         %LOCALAPPDATA%\InventorAssemblyGen\lmstudio.mcp.json (paste into LM Studio's mcp.json)
- auto-approve ON           %LOCALAPPDATA%\InventorAssemblyGen\connector-settings.json

Auto-approve: AI changes to your Inventor models apply without the "Approve change" dialog, and Inventor's own
prompts get their default answer while a change runs. Every change is still written to
%LOCALAPPDATA%\InventorAssemblyGen\audit\ and is one Undo step in Inventor.
Double-click "Turn auto-approve OFF.bat" to be asked again.

Claude Code: add the server with
  claude mcp add inventor -- "%LOCALAPPDATA%\InventorAssemblyGen\Cli\InventorAssemblyGen.Cli.exe" mcp-server

Do not also install the .mcpb from the "Claude extension" folder on this PC: Claude Desktop would list the
Inventor tools twice.
'@

    if ($Public) {
        # Public release: auto-approve stays off (Inventor asks before every AI change), and the license and
        # third-party notices travel with the files. The folder is also zipped as InventorConnector-Setup.zip.
        $bat = Join-Path $connector "Install Inventor Connector.bat"
        $text = [System.IO.File]::ReadAllText($bat)
        $text = $text.Replace(' -AutoApprove', '').Replace(
            'echo Auto-approve is turned ON: AI changes to your Inventor models apply without asking (they are still logged).',
            'echo Auto-approve is OFF: Inventor asks before every AI change to your models (changes are logged).')
        Write-Text $bat $text
        Remove-Item -LiteralPath (Join-Path $connector "Turn auto-approve OFF.bat") -Force
        $readme = Join-Path $connector "README.txt"
        $text = [System.IO.File]::ReadAllText($readme)
        $text = $text.Replace('- auto-approve ON           %LOCALAPPDATA%\InventorAssemblyGen\connector-settings.json', '- auto-approve stays OFF    Inventor shows an "Approve change" dialog before every AI change')
        $cut = $text.IndexOf('Auto-approve: AI changes')
        $end = $text.IndexOf('Claude Code: add the server')
        if ($cut -ge 0 -and $end -gt $cut) { $text = $text.Remove($cut, $end - $cut) }
        $text += "`nCopyright (c) 2026 Stavros D. All rights reserved. See LICENSE.txt and THIRD-PARTY-NOTICES.md.`nAutodesk and Inventor are trademarks of Autodesk, Inc.; this project is not affiliated with Autodesk.`n"
        Write-Text $readme $text
        Copy-Item -LiteralPath (Join-Path $repoRoot "LICENSE") -Destination (Join-Path $connector "LICENSE.txt") -Force
        Copy-Item -LiteralPath (Join-Path $repoRoot "THIRD-PARTY-NOTICES.md") -Destination (Join-Path $connector "THIRD-PARTY-NOTICES.md") -Force
        $setupZip = Join-Path $OutputRoot "InventorConnector-Setup.zip"
        if (Test-Path -LiteralPath $setupZip) { Remove-Item -LiteralPath $setupZip -Force }
        [System.IO.Compression.ZipFile]::CreateFromDirectory($connector, $setupZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
        Write-Output "Release asset: $setupZip"
    }

    # ---- 2. Claude Desktop extension (.mcpb)
    $mcpbSource = Join-Path $package "Cli"
    $work = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.mcpb." + [guid]::NewGuid())
    New-Item -ItemType Directory -Path $work | Out-Null
    Copy-Item -LiteralPath $mcpbSource -Destination (Join-Path $work "server") -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "assets\icon-512.png") -Destination (Join-Path $work "icon.png") -Force
    $manifest = [ordered]@{
        manifest_version = "0.3"
        name = "inventor-assemblygen"
        display_name = "Inventor Assembly Generator"
        version = $Version
        description = "Lets Claude read and change models in a running Autodesk Inventor 2027 session."
        long_description = "Connects Claude to Autodesk Inventor 2027 through the Inventor Assembly Generator add-in, which must be installed and loaded in Inventor. Read tools inspect documents, parameters, mass properties and interference; write tools change parameters, sketches, features and occurrences inside one undoable transaction, after approval in Inventor unless auto-approve is on. Everything stays on this computer: the server talks to Inventor over a named pipe restricted to the current Windows user."
        author = [ordered]@{ name = "InventorAssemblyGen" }
        icon = "icon.png"
        server = [ordered]@{
            type = "binary"
            entry_point = "server/InventorAssemblyGen.Cli.exe"
            mcp_config = [ordered]@{
                command = '${__dirname}/server/InventorAssemblyGen.Cli.exe'
                args = @("mcp-server")
                env = [ordered]@{}
            }
        }
        tools_generated = $true
        keywords = @("inventor", "cad", "autodesk", "mechanical", "design")
        license = "Proprietary"
        compatibility = [ordered]@{ platforms = @("win32") }
    }
    Write-Text (Join-Path $work "manifest.json") ($manifest | ConvertTo-Json -Depth 8)

    if ($SkipMcpb) {
        Write-Output "Skipped .mcpb packing (-SkipMcpb)."
    } else {
        $mcpbFile = Join-Path $extension "Inventor-Connector.mcpb"
        & npx.cmd -y "@anthropic-ai/mcpb" validate (Join-Path $work "manifest.json")
        if ($LASTEXITCODE -ne 0) { throw "mcpb validate failed with exit code $LASTEXITCODE." }
        & npx.cmd -y "@anthropic-ai/mcpb" pack $work $mcpbFile
        if ($LASTEXITCODE -ne 0) { throw "mcpb pack failed with exit code $LASTEXITCODE." }
        Write-Text (Join-Path $extension "README.txt") @'
Inventor-Connector.mcpb is the MCP server packaged as a Claude Desktop extension: double-click it (or drag it into
Claude Desktop, Settings > Extensions) to install it in one click on any Windows PC with Claude Desktop.

It contains only the MCP server. The Inventor add-in must also be installed and loaded in Inventor 2027
(Autodesk App Store, or the "Inventor Connector" installer).

Not needed on a PC where "Install Inventor Connector.bat" already ran.
'@
    }

    # ---- 3. Autodesk App Store material (auto-approve off; publisher details still to fill in)
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "build-store-package.ps1") -Version $Version
    if ($LASTEXITCODE -ne 0) { throw "build-store-package.ps1 failed." }
    Move-Item -LiteralPath (Join-Path $dist "InventorAssemblyGen.AppStore.zip") -Destination $store -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "assets\icon-120.png") -Destination (Join-Path $store "icon-120x120.png") -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "InventorAssemblyGen.AddIn\Help\InventorAssemblyGen-Help.html") -Destination $store -Force
    Write-Text (Join-Path $store "README.txt") @'
Autodesk App Store submission material
======================================

InventorAssemblyGen.AppStore.zip  the add-in bundle to upload as the App File (auto-approve is OFF in it)
icon-120x120.png                  the App Icon (120 x 120, framed, no text)
InventorAssemblyGen-Help.html     the help page (also inside the bundle)

Before submitting:
1. Rebuild the zip with your publisher details:
   scripts\build-store-package.ps1 -PublisherName "..." -PublisherEmail "..." -PublisherUrl "..."
2. Test it: close Inventor, delete %APPDATA%\Autodesk\Inventor 2027\Addins\InventorAssemblyGen.addin,
   unzip the bundle into %APPDATA%\Autodesk\ApplicationPlugins, start Inventor 2027 and check the add-in
   loads once (Add-In Manager and the Assembly Generator tab). Then run the write tools once.
3. Add a support contact and a privacy policy URL (the app can send requests to OpenAI or Anthropic).
4. Take up to 10 screenshots in Inventor (max 2000 x 2000 px).
'@

    Write-Output "Connector folder: $connector"
    Write-Output "Claude extension: $extension"
    Write-Output "Store material:   $store"
}
catch {
    [Console]::Error.WriteLine("build-connector-folder failed: $($_.Exception.Message)")
    exit 1
}
finally {
    if ($work -and (Test-Path -LiteralPath $work)) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
