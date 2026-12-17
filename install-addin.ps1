param(
    [string]$SourceRoot = $PSScriptRoot,
    [string]$DestinationRoot = (Join-Path $env:APPDATA "Autodesk"),
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"

try {
    $SourceRoot = [System.IO.Path]::GetFullPath($SourceRoot)
    $DestinationRoot = [System.IO.Path]::GetFullPath($DestinationRoot)
    $addinProject = Join-Path $SourceRoot "InventorAssemblyGen.AddIn\InventorAssemblyGen.AddIn.csproj"
    $addinSource = Join-Path $SourceRoot "InventorAssemblyGen.AddIn"
    $buildOutput = Join-Path $addinSource "bin\Release\net10.0-windows"
    $bundleRoot = Join-Path $DestinationRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
    $contents = Join-Path $bundleRoot "Contents"
    $inventorAddins = Join-Path $DestinationRoot "Inventor 2027\Addins"

    if (-not (Test-Path -LiteralPath $addinProject -PathType Leaf)) {
        throw "Add-in project not found: $addinProject"
    }
    if (-not $SkipBuild) {
        & dotnet build $addinProject -c Release
        if ($LASTEXITCODE -ne 0) {
            throw "Release build failed with exit code $LASTEXITCODE."
        }
    }

    $addinDll = Join-Path $buildOutput "InventorAssemblyGen.AddIn.dll"
    if (-not (Test-Path -LiteralPath $addinDll -PathType Leaf)) {
        throw "Build output is missing: $addinDll"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $buildOutput "InventorAssemblyGen.Core.dll") -PathType Leaf)) {
        throw "Build output is missing InventorAssemblyGen.Core.dll."
    }

    New-Item -ItemType Directory -Path $contents -Force | Out-Null
    New-Item -ItemType Directory -Path $inventorAddins -Force | Out-Null
    Get-ChildItem -LiteralPath $buildOutput -Filter "*.dll" -File |
        Where-Object { $_.Name -notmatch "^(Autodesk\.Inventor\.Interop|autodesk\.inventor\.interop)\.dll$" -and $_.Name -notmatch "^UglyToad\.PdfPig.*\.dll$" } |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $contents -Force }
    $helpSource = Join-Path $addinSource "Help"
    if (Test-Path -LiteralPath $helpSource -PathType Container) {
        Copy-Item -LiteralPath $helpSource -Destination $contents -Recurse -Force
    }

    Copy-Item -LiteralPath (Join-Path $addinSource "PackageContents.xml") -Destination $bundleRoot -Force
    $bundleAddinPath = Join-Path $bundleRoot "InventorAssemblyGen.AddIn.Inventor.addin"
    Copy-Item -LiteralPath (Join-Path $addinSource "InventorAssemblyGen.AddIn.Inventor.addin") -Destination $bundleAddinPath -Force

    $installedAddin = Join-Path $inventorAddins "InventorAssemblyGen.addin"
    [xml]$registration = Get-Content -LiteralPath $bundleAddinPath -Raw
    $assemblyNode = $registration.SelectSingleNode("/Addin/Assembly")
    if ($null -eq $assemblyNode -or $registration.DocumentElement.GetAttribute("Type") -ne "Standard") {
        throw "Add-in manifest must use Inventor's Standard add-in format with an Assembly element."
    }
    $registration.SelectSingleNode("/Addin/ClassId").InnerText = $registration.SelectSingleNode("/Addin/ClientId").InnerText
    $assemblyNode.InnerText = Join-Path $contents "InventorAssemblyGen.AddIn.dll"
    $registration.Save($installedAddin)

    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $SourceRoot "scripts\verify-addin-bundle.ps1") -BundleRoot $bundleRoot
    if ($LASTEXITCODE -ne 0) {
        throw "Installed bundle failed verification."
    }
    if (-not (Test-Path -LiteralPath $installedAddin -PathType Leaf)) {
        throw "Inventor add-in registration was not installed: $installedAddin"
    }

    Write-Output ""
    Write-Output "Installation complete."
    Write-Output "Bundle: $bundleRoot"
    Write-Output "Inventor registration: $installedAddin"
    Write-Output "Restart Inventor; the add-in loads at startup. If it is disabled, enable Inventor Assembly Generator in Manage > Add-Ins."
}
catch {
    [Console]::Error.WriteLine("Installation failed: $($_.Exception.Message)")
    exit 1
}
