param(
    [switch]$SkipBuild
)

# Rebuilds dist\ (both zips and the dist\Autodesk tree) from the Release add-in build.
# Installs only into a temporary staging folder, never into the real %APPDATA%\Autodesk.

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-ZipFromEntries([string]$ZipPath, [object[]]$Entries) {
    # $Entries: objects with Name (forward-slash zip entry name) and Path (source file).
    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($e in ($Entries | Sort-Object Name)) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $e.Path, $e.Name, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally {
        $zip.Dispose()
    }
}

function Get-RelativeEntries([string]$Root, [string]$Prefix) {
    $rootFull = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
    Get-ChildItem -LiteralPath $rootFull -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($rootFull.Length + 1).Replace('\', '/')
        [pscustomobject]@{ Name = ($Prefix + $rel); Path = $_.FullName }
    }
}

$staging = $null
try {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $dist = Join-Path $repoRoot "dist"
    $distAutodesk = Join-Path $dist "Autodesk"
    $profileInstaller = Join-Path $distAutodesk "Install-InventorAssemblyGen.ps1"
    if (-not (Test-Path -LiteralPath $profileInstaller -PathType Leaf)) {
        throw "Missing $profileInstaller"
    }

    $staging = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.dist." + [guid]::NewGuid())
    New-Item -ItemType Directory -Path $staging | Out-Null

    # Self-contained Cli, so the MCP server runs on a PC without the .NET SDK or runtime installed.
    $cliOut = Join-Path $staging "Cli"
    & dotnet publish (Join-Path $repoRoot "InventorAssemblyGen.Cli\InventorAssemblyGen.Cli.csproj") -c Release -r win-x64 --self-contained true -o $cliOut
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish of the Cli failed with exit code $LASTEXITCODE." }
    if (-not (Test-Path -LiteralPath (Join-Path $cliOut "InventorAssemblyGen.Cli.exe") -PathType Leaf)) {
        throw "Cli publish did not produce InventorAssemblyGen.Cli.exe."
    }

    $installArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $repoRoot "install-addin.ps1"),
        "-SourceRoot", $repoRoot, "-DestinationRoot", $staging)
    if ($SkipBuild) { $installArgs += "-SkipBuild" }
    & powershell @installArgs
    if ($LASTEXITCODE -ne 0) { throw "install-addin.ps1 into staging failed with exit code $LASTEXITCODE." }

    Copy-Item -LiteralPath $profileInstaller -Destination $staging -Force

    $stagedBundle = Join-Path $staging "ApplicationPlugins\InventorAssemblyGen.bundle"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repoRoot "scripts\verify-addin-bundle.ps1") -BundleRoot $stagedBundle
    if ($LASTEXITCODE -ne 0) { throw "Staged bundle failed verification." }

    # install-addin.ps1 bakes the staging path into the registration; make it a location-independent
    # relative path (install-prebuilt-bundle.ps1 rewrites it to the real install path anyway).
    $stagedAddin = Join-Path $staging "Inventor 2027\Addins\InventorAssemblyGen.addin"
    $text = [System.IO.File]::ReadAllText($stagedAddin)
    $text = $text.Replace((Join-Path $stagedBundle "Contents\InventorAssemblyGen.AddIn.dll"), "ApplicationPlugins\InventorAssemblyGen.bundle\Contents\InventorAssemblyGen.AddIn.dll")
    if ($text.Contains($staging)) { throw "Staging path still present in add-in registration." }
    [System.IO.File]::WriteAllText($stagedAddin, $text, (New-Object System.Text.UTF8Encoding($true)))

    # Bundle zip: top-level InventorAssemblyGen.bundle/...
    $bundleEntries = @(Get-RelativeEntries $stagedBundle "InventorAssemblyGen.bundle/")
    # Profile zip: ApplicationPlugins/..., Inventor 2027/Addins/..., Install script
    $profileEntries = @(Get-RelativeEntries (Join-Path $staging "ApplicationPlugins") "ApplicationPlugins/")
    $profileEntries += Get-RelativeEntries (Join-Path $staging "Inventor 2027") "Inventor 2027/"
    $profileEntries += [pscustomobject]@{ Name = "Install-InventorAssemblyGen.ps1"; Path = (Join-Path $staging "Install-InventorAssemblyGen.ps1") }
    $profileEntries += Get-RelativeEntries $cliOut "Cli/"

    New-ZipFromEntries (Join-Path $dist "InventorAssemblyGen.bundle.zip") $bundleEntries
    New-ZipFromEntries (Join-Path $dist "InventorAssemblyGen.AutodeskProfile.zip") $profileEntries

    foreach ($name in "ApplicationPlugins", "Inventor 2027", "Cli") {
        $target = Join-Path $distAutodesk $name
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
        Copy-Item -LiteralPath (Join-Path $staging $name) -Destination $target -Recurse -Force
    }

    Write-Output "dist rebuilt: $($bundleEntries.Count) bundle files, $($profileEntries.Count) profile entries."
}
catch {
    [Console]::Error.WriteLine("build-dist failed: $($_.Exception.Message)")
    exit 1
}
finally {
    if ($staging -and (Test-Path -LiteralPath $staging)) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}
