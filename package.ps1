param([string]$Changelog = "Classement avec TMDb, suivi des transferts et déplacement local sur le NAS sous Linux.")
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$meta = Get-Content meta.json -Raw -Encoding UTF8 | ConvertFrom-Json
$version = ([version]$meta.version).ToString(3)
$archive = "Import-$version.zip"
dotnet build -c Release
if ($LASTEXITCODE) { throw "Échec de compilation" }
dotnet run --project tests
if ($LASTEXITCODE) { throw "Échec des tests" }
$dll = Get-Item bin/Release/net10.0/Jellyfin.Plugin.NasImport.dll
if ([Reflection.AssemblyName]::GetAssemblyName($dll.FullName).Version.ToString() -ne $meta.version) { throw "Version incohérente" }
Compress-Archive -Path $dll.FullName,meta.json,README.md,import.png,logo.png -DestinationPath $archive -Force
$previous = @()
if (Test-Path manifest.json) {
    $old = Get-Content manifest.json -Raw -Encoding UTF8 | ConvertFrom-Json
    $previous = @($old.versions | Where-Object version -ne $meta.version)
}
$release = [ordered]@{
    version = $meta.version
    changelog = $Changelog
    targetAbi = $meta.targetAbi
    sourceUrl = "https://github.com/Nounours-82/jellyfin-import/releases/download/v$version/$archive"
    checksum = (Get-FileHash $archive -Algorithm MD5).Hash
    timestamp = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
}
$package = [ordered]@{
    name = $meta.name
    guid = $meta.guid
    owner = $meta.owner
    category = $meta.category
    imageUrl = 'https://raw.githubusercontent.com/Nounours-82/jellyfin-import/main/import.png'
    overview = $meta.overview
    description = $meta.description
    versions = @($release) + $previous
}
[IO.File]::WriteAllText("$PSScriptRoot/manifest.json", (ConvertTo-Json -InputObject @($package) -Depth 8))
Get-FileHash $archive -Algorithm SHA256 | Select-Object -ExpandProperty Hash
