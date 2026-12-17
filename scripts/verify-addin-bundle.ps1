param(
    [Parameter(Mandatory = $true)]
    [string]$BundleRoot
)

$ErrorActionPreference = "Stop"

try {
    $root = [System.IO.Path]::GetFullPath($BundleRoot)
    $packageManifestPath = Join-Path $root "PackageContents.xml"
    $addinManifestPath = Join-Path $root "InventorAssemblyGen.AddIn.Inventor.addin"

    if (-not (Test-Path -LiteralPath $packageManifestPath -PathType Leaf)) {
        throw "PackageContents.xml is missing from bundle root '$root'."
    }
    if (-not (Test-Path -LiteralPath $addinManifestPath -PathType Leaf)) {
        throw "Inventor add-in manifest is missing from bundle root '$root'."
    }

    [xml]$package = Get-Content -LiteralPath $packageManifestPath -Raw
    [xml]$addin = Get-Content -LiteralPath $addinManifestPath -Raw

    $plugin = $package.SelectSingleNode("/PackageContents/Plugins/Plugin")
    $classId = $addin.SelectSingleNode("/Addin/ClassId")
    $modulePath = $addin.SelectSingleNode("/Addin/Assembly")
    $classIdNode = $addin.SelectSingleNode("/Addin/ClassId")
    $clientIdNode = $addin.SelectSingleNode("/Addin/ClientId")

    if ($null -eq $plugin -or $null -eq $classIdNode -or $null -eq $clientIdNode -or $null -eq $modulePath) {
        throw "Package or add-in manifest is missing required plugin metadata."
    }
    if ($addin.DocumentElement.GetAttribute("Type") -ne "Standard") {
        throw "Inventor Add-In Manager requires the add-in manifest Type to be 'Standard'."
    }
    if ($plugin.GUID.Trim("{}") -ne $classIdNode.InnerText.Trim().Trim("{}")) {
        throw "Package plugin GUID does not match the add-in ClassId."
    }
    if ($clientIdNode.InnerText.Trim().Trim("{}") -ne $classIdNode.InnerText.Trim().Trim("{}")) {
        throw "Inventor add-in ClassId and ClientId must match."
    }

    $relativeModulePath = $modulePath.InnerText.Trim()
    if ([System.IO.Path]::IsPathRooted($relativeModulePath)) {
        $resolvedModulePath = [System.IO.Path]::GetFullPath($relativeModulePath)
    } else {
        $resolvedModulePath = [System.IO.Path]::GetFullPath((Join-Path $root $relativeModulePath))
    }

    $rootWithSeparator = $root.TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar) +
        [System.IO.Path]::DirectorySeparatorChar
    $rootUri = [System.Uri]::new($rootWithSeparator)
    $moduleUri = [System.Uri]::new($resolvedModulePath)
    $relativeUri = [System.Uri]::UnescapeDataString($rootUri.MakeRelativeUri($moduleUri).ToString())
    $relativeToRoot = $relativeUri.Replace("/", [System.IO.Path]::DirectorySeparatorChar)
    if ($relativeToRoot -eq ".." -or $relativeToRoot.StartsWith(".." + [System.IO.Path]::DirectorySeparatorChar) -or
        [System.IO.Path]::IsPathRooted($relativeToRoot)) {
        throw "Add-in module path escapes bundle root: '$relativeModulePath'."
    }
    if (-not (Test-Path -LiteralPath $resolvedModulePath -PathType Leaf)) {
        throw "Add-in module file does not exist: '$resolvedModulePath'."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $root "Contents\InventorAssemblyGen.Core.dll") -PathType Leaf)) {
        throw "Required managed dependency InventorAssemblyGen.Core.dll is missing from Contents."
    }
    foreach ($dependency in @("InventorAssemblyGen.ScriptCompiler.dll", "Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll")) {
        if (-not (Test-Path -LiteralPath (Join-Path $root "Contents\$dependency") -PathType Leaf)) {
            throw "Required script compiler dependency $dependency is missing from Contents."
        }
    }

    Write-Output "Bundle verified: $root"
    exit 0
}
catch {
    [Console]::Error.WriteLine("Bundle verification failed: $($_.Exception.Message)")
    exit 1
}
