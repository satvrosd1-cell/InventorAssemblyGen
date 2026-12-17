param(
    [string]$PackageRoot,
    [string]$DestinationRoot = (Join-Path $env:APPDATA "Autodesk")
)

$ErrorActionPreference = "Stop"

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
    $bundleDestination = Join-Path $DestinationRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
    $contentsDestination = Join-Path $bundleDestination "Contents"
    $assemblyDestination = Join-Path $contentsDestination "InventorAssemblyGen.AddIn.dll"
    $addinDestination = Join-Path $DestinationRoot "Inventor 2027\Addins\InventorAssemblyGen.addin"

    foreach ($requiredPath in @(
        (Join-Path $sourceBundle "PackageContents.xml"),
        $sourceAddin,
        $sourceAssembly,
        $sourceCore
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

    # The MCP clients (Claude Desktop / Claude Code) start %LOCALAPPDATA%\InventorAssemblyGen\Cli\InventorAssemblyGen.Cli.exe,
    # which serves tools/list. Update it from the profile zip too, or the clients keep the old tool schemas.
    $profileZip = Join-Path (Split-Path -Parent $PackageRoot) "InventorAssemblyGen.AutodeskProfile.zip"
    $cliDestination = Join-Path $env:LOCALAPPDATA "InventorAssemblyGen\Cli"
    if (Test-Path -LiteralPath $profileZip -PathType Leaf) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [System.IO.Compression.ZipFile]::OpenRead($profileZip)
        try {
            $cliEntries = @($zip.Entries | Where-Object { $_.FullName -like "Cli/*" -and $_.Name -ne "" })
            if ($cliEntries.Count -gt 0) {
                try {
                    foreach ($entry in $cliEntries) {
                        $target = Join-Path $cliDestination ($entry.FullName.Substring(4) -replace '/', '\')
                        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
                        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
                    }
                    Write-Output "MCP server (Cli): $cliDestination ($($cliEntries.Count) files). Restart the MCP client to load the new tool list."
                }
                catch {
                    Write-Warning "The MCP server in $cliDestination was not updated (close Claude Desktop / Claude Code, which run it, and install again): $($_.Exception.Message)"
                }
            }
        }
        finally {
            $zip.Dispose()
        }
    }

    Write-Output "Installation complete."
    Write-Output "Bundle: $bundleDestination"
    Write-Output "Inventor registration: $addinDestination"
    Write-Output "Restart Inventor, then enable Inventor Assembly Generator in Manage > Add-Ins."
}
catch {
    [Console]::Error.WriteLine("Prebuilt installation failed: $($_.Exception.Message)")
    exit 1
}
