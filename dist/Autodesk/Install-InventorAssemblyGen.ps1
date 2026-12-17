param(
    [string]$PackageRoot,
    [string]$DestinationRoot = (Join-Path $env:APPDATA "Autodesk"),
    [string]$CliDestination = (Join-Path $env:LOCALAPPDATA "InventorAssemblyGen\Cli"),
    [string]$ClaudeDesktopConfigPath = (Join-Path $env:APPDATA "Claude\claude_desktop_config.json"),
    [string]$LmStudioSnippetPath = (Join-Path $env:LOCALAPPDATA "InventorAssemblyGen\lmstudio.mcp.json"),
    [string]$ConnectorSettingsPath = (Join-Path $env:LOCALAPPDATA "InventorAssemblyGen\connector-settings.json"),
    [switch]$SkipMcpConfig,
    # Write tools apply changes without the approval dialog (still audited). Without this switch an existing
    # connector-settings.json is left as it is, and a new install has auto-approve off.
    [switch]$AutoApprove
)

$ErrorActionPreference = "Stop"

function Write-Utf8NoBom([string]$Path, [string]$Text) {
    $dir = Split-Path -Parent $Path
    if ($dir) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

try {
    if ([string]::IsNullOrWhiteSpace($PackageRoot)) {
        if (Test-Path -LiteralPath (Join-Path $PSScriptRoot "ApplicationPlugins") -PathType Container) {
            $PackageRoot = $PSScriptRoot
        } else {
            $PackageRoot = Join-Path (Split-Path -Parent $PSScriptRoot) "dist\Autodesk"
        }
    }

    $PackageRoot = [System.IO.Path]::GetFullPath($PackageRoot)
    $DestinationRoot = [System.IO.Path]::GetFullPath($DestinationRoot)
    $sourceBundle = Join-Path $PackageRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
    $sourceAddin = Join-Path $PackageRoot "Inventor 2027\Addins\InventorAssemblyGen.addin"
    $sourceAssembly = Join-Path $sourceBundle "Contents\InventorAssemblyGen.AddIn.dll"
    $sourceCore = Join-Path $sourceBundle "Contents\InventorAssemblyGen.Core.dll"
    $sourceCli = Join-Path $PackageRoot "Cli\InventorAssemblyGen.Cli.exe"
    $bundleDestination = Join-Path $DestinationRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
    $contentsDestination = Join-Path $bundleDestination "Contents"
    $assemblyDestination = Join-Path $contentsDestination "InventorAssemblyGen.AddIn.dll"
    $addinDestination = Join-Path $DestinationRoot "Inventor 2027\Addins\InventorAssemblyGen.addin"

    foreach ($requiredPath in @(
        (Join-Path $sourceBundle "PackageContents.xml"),
        $sourceAddin,
        $sourceAssembly,
        $sourceCore,
        $sourceCli
    )) {
        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            throw "Prebuilt Autodesk package is incomplete; required file is missing: $requiredPath"
        }
    }

    [xml]$registration = Get-Content -LiteralPath $sourceAddin -Raw
    $assemblyNode = $registration.SelectSingleNode("/Addin/Assembly")
    if ($null -eq $assemblyNode -or $registration.DocumentElement.GetAttribute("Type") -ne "Standard") {
        throw "Prebuilt add-in registration must use Inventor's Standard add-in format with an Assembly element."
    }
    $classId = $registration.SelectSingleNode("/Addin/ClassId")
    $clientId = $registration.SelectSingleNode("/Addin/ClientId")
    if ($null -eq $classId -or $null -eq $clientId) {
        throw "Prebuilt add-in registration is missing ClassId or ClientId."
    }

    $pluginsDestination = Join-Path $DestinationRoot "ApplicationPlugins"
    $addinsDestination = Join-Path $DestinationRoot "Inventor 2027\Addins"
    New-Item -ItemType Directory -Path $pluginsDestination -Force | Out-Null
    New-Item -ItemType Directory -Path $addinsDestination -Force | Out-Null
    Copy-Item -LiteralPath $sourceBundle -Destination $pluginsDestination -Recurse -Force

    $classId.InnerText = $clientId.InnerText
    $assemblyNode.InnerText = $assemblyDestination
    $registration.Save($addinDestination)

    if (-not (Test-Path -LiteralPath $assemblyDestination -PathType Leaf)) {
        throw "Installed add-in assembly is missing: $assemblyDestination"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $contentsDestination "InventorAssemblyGen.Core.dll") -PathType Leaf)) {
        throw "Installed Core dependency is missing from the bundle."
    }
    if (-not (Test-Path -LiteralPath $addinDestination -PathType Leaf)) {
        throw "Inventor registration was not installed: $addinDestination"
    }

    # The MCP server (self-contained, no .NET install needed) goes to a fixed per-user folder.
    $CliDestination = [System.IO.Path]::GetFullPath($CliDestination)
    $sourceCliFolder = Join-Path $PackageRoot "Cli"
    # An AI app (Claude Desktop, Claude/Codex/Gemini CLI) may be running the installed MCP server, which locks
    # its files. Stop only server processes started from the install folder; the app restarts them when needed.
    $running = @(Get-Process -Name "InventorAssemblyGen.Cli" -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($CliDestination, [System.StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count -gt 0) {
        Write-Output "Stopping $($running.Count) running Inventor MCP server process(es) so they can be updated. Restart your AI app afterwards."
        $running | Stop-Process -Force
        foreach ($process in $running) { $process.WaitForExit(5000) | Out-Null }
    }
    if (Test-Path -LiteralPath $CliDestination) { Remove-Item -LiteralPath $CliDestination -Recurse -Force }
    Copy-Item -LiteralPath $sourceCliFolder -Destination $CliDestination -Recurse -Force
    $cliExe = Join-Path $CliDestination "InventorAssemblyGen.Cli.exe"
    if (-not (Test-Path -LiteralPath $cliExe -PathType Leaf)) {
        throw "Installed MCP server is missing: $cliExe"
    }

    $serverEntry = [pscustomobject]@{
        command = $cliExe
        args    = @("mcp-server")
    }
    $serverJson = [pscustomobject]@{ mcpServers = [pscustomobject]@{ inventor = $serverEntry } } | ConvertTo-Json -Depth 6
    Write-Utf8NoBom $LmStudioSnippetPath $serverJson

    if (-not $SkipMcpConfig) {
        $ClaudeDesktopConfigPath = [System.IO.Path]::GetFullPath($ClaudeDesktopConfigPath)
        if (Test-Path -LiteralPath $ClaudeDesktopConfigPath -PathType Leaf) {
            $raw = [System.IO.File]::ReadAllText($ClaudeDesktopConfigPath)
            try {
                $config = if ([string]::IsNullOrWhiteSpace($raw)) { [pscustomobject]@{} } else { $raw | ConvertFrom-Json }
            } catch {
                throw "Claude Desktop config is not valid JSON, so it was left unchanged: $ClaudeDesktopConfigPath"
            }
            $backup = "$ClaudeDesktopConfigPath.bak-$(Get-Date -Format yyyyMMddHHmmss)"
            Copy-Item -LiteralPath $ClaudeDesktopConfigPath -Destination $backup -Force
            Write-Output "Backed up Claude Desktop config to $backup"
        } else {
            $config = [pscustomobject]@{}
        }
        if ($null -eq $config.PSObject.Properties["mcpServers"]) {
            $config | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{})
        }
        $config.mcpServers | Add-Member -NotePropertyName inventor -NotePropertyValue $serverEntry -Force
        Write-Utf8NoBom $ClaudeDesktopConfigPath (($config | ConvertTo-Json -Depth 10) + "`r`n")
        Write-Output "Claude Desktop config updated: $ClaudeDesktopConfigPath"
    }

    if ($AutoApprove) {
        Write-Utf8NoBom $ConnectorSettingsPath ("{`r`n  `"autoApprove`": true`r`n}`r`n")
        Write-Output "Auto-approve ON: AI changes to Inventor models apply without asking (still logged). Settings: $ConnectorSettingsPath"
    } elseif (Test-Path -LiteralPath $ConnectorSettingsPath -PathType Leaf) {
        Write-Output "Connector settings kept as they were: $ConnectorSettingsPath"
    } else {
        Write-Output "Auto-approve OFF: Inventor asks before every AI change."
    }

    Write-Output "Installation complete."
    Write-Output "Bundle: $bundleDestination"
    Write-Output "Inventor registration: $addinDestination"
    Write-Output "MCP server: $cliExe"
    Write-Output "LM Studio snippet (paste into mcp.json): $LmStudioSnippetPath"
    Write-Output "Restart Inventor; the add-in loads automatically at startup. Restart Claude Desktop or LM Studio to load the MCP server."
}
catch {
    [Console]::Error.WriteLine("Prebuilt installation failed: $($_.Exception.Message)")
    exit 1
}
