# Builds SkyWright: the rulebook (generated\corpus.json and the reference files, by SkyWright.Rulebook) when it is missing,
# made by another generator or Mutagen, or asked for (-Rulebook), then the Debug and the Release build, each into
# bin\<Configuration>\<.NET version>\ (SkyWright.exe, Probes\, Tools\, Data\), and after each the houseCARL integration
# module into integration\housecarl\bin\<Configuration>\. Windows PowerShell 5.1.
#   powershell -File scripts\build.ps1 [-Rulebook] [-Configuration Debug|Release]
param(
    [switch]$Rulebook,
    [ValidateSet('Debug', 'Release', 'Both')][string]$Configuration = 'Both'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    # The Mutagen version a project resolved, from its restore output.
    function Get-MutagenVersion([string]$project) {
        $assets = Join-Path (Split-Path -Parent $project) 'obj\project.assets.json'
        if (-not (Test-Path $assets)) { throw "$project has not been restored ($assets is missing); run dotnet restore SkyWright.sln." }
        $names = (Get-Content $assets -Raw | ConvertFrom-Json).libraries.PSObject.Properties.Name
        $found = @($names | Where-Object { $_ -like 'Mutagen.Bethesda.Skyrim/*' })
        if ($found.Count -ne 1) { throw "$assets names $($found.Count) Mutagen.Bethesda.Skyrim versions, not one; run dotnet restore SkyWright.sln." }
        return $found[0].Split('/')[1]
    }

    # The rulebook is SkyWright.Rulebook's: remade when asked for (-Rulebook), when any file it writes is missing or no
    # longer has the SHA-256 the stamp recorded for it (deleted, damaged or edited by hand), or when it would be made by
    # another Mutagen or other generator sources (the stamp names the Mutagen version and the SHA-256 of the generator's
    # sources, Schema.cs included). A remake starts from an empty generated\ folder.
    $generator = 'src\SkyWright.Rulebook\SkyWright.Rulebook.csproj'
    $out = 'generated'
    $corpus = Join-Path $out 'corpus.json'
    $stamp = Join-Path $out 'corpus.stamp'
    $outputs = @('corpus.json', 'corpus.summary.md') + (@('arms', 'enums', 'index', 'polymorphic', 'records', 'structs') | ForEach-Object { "reference/$_.jsonl" })
    $sha = [System.Security.Cryptography.SHA256]::Create()
    function Get-Sha([string]$path) { -join ($sha.ComputeHash([System.IO.File]::ReadAllBytes($path)) | ForEach-Object { $_.ToString('x2') }) }
    dotnet build $generator -c Release -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "the rulebook generator did not build; see the errors above." }
    dotnet restore src\SkyWright.Core\SkyWright.Core.csproj -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "SkyWright.Core did not restore; see the errors above." }
    $mutagen = Get-MutagenVersion $generator
    $coreMutagen = Get-MutagenVersion 'src\SkyWright.Core\SkyWright.Core.csproj'
    if ($mutagen -ne $coreMutagen) { throw "the rulebook generator builds on Mutagen $mutagen and SkyWright.Core on $coreMutagen; set the same version in both project files." }
    $sources = @(Get-ChildItem 'src\SkyWright.Rulebook' -File -Include *.cs, *.csproj -Recurse | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) + @(Get-Item 'src\SkyWright.Core\Schema.cs')
    $lines = $sources | Sort-Object { $_.FullName.Substring($root.Length).ToLowerInvariant() } | ForEach-Object {
        "$(Get-Sha $_.FullName)  $($_.FullName.Substring($root.Length + 1).Replace('\', '/'))"
    }
    $inputs = (@("mutagen $mutagen") + $lines) -join "`n"
    # what each output hashes to now, in the stamp's form; a missing one reads "missing", which no stamp holds
    $have = ($outputs | ForEach-Object { $f = Join-Path $root (Join-Path $out $_); "$(if (Test-Path $f) { Get-Sha $f } else { 'missing' })  output $_" }) -join "`n"
    $made = if (Test-Path $stamp) { (Get-Content $stamp -Raw).Trim() -replace "`r", '' } else { '' }
    $why = if ($Rulebook) { 'asked for' } elseif ($made -eq '') { 'not made yet' } elseif (-not $made.StartsWith($inputs + "`n")) { 'the generator or Mutagen changed' } elseif ($made -ne "$inputs`n$have") { 'an output is missing or changed' } else { '' }
    if ($why) {
        Write-Host "making the rulebook ($corpus) with SkyWright.Rulebook on Mutagen $mutagen ($why)"
        if (Test-Path $out) { Remove-Item $out -Recurse -Force }
        dotnet run --project $generator -c Release --no-build -- $out (Join-Path $out 'reference')
        if ($LASTEXITCODE -ne 0) { throw "the rulebook generator failed; see the errors above." }
        $missing = @($outputs | Where-Object { -not (Test-Path (Join-Path $out $_)) })
        if ($missing.Count -gt 0) { throw "the rulebook generator did not write $($missing -join ', '); if its outputs changed, update the list in scripts\build.ps1." }
        $have = ($outputs | ForEach-Object { "$(Get-Sha (Join-Path $root (Join-Path $out $_)))  output $_" }) -join "`n"
        [System.IO.File]::WriteAllText((Join-Path $root $stamp), "$inputs`n$have`n")
    }

    # houseCARL's generator, built in the pin only for the run-coverage and tool-index guards (SkyWright.Guards runs it;
    # decoupling stage 5 moves their rules), and the module's navmesh write test. It makes no rulebook here.
    $pinGenerator = 'external\houseCARL\src\housecarl-generator'
    $pinStamp = 'external\houseCARL\generated\generator.pin'
    $pin = (git -C external\houseCARL rev-parse HEAD).Trim()
    $pinBuilt = if (Test-Path $pinStamp) { (Get-Content $pinStamp -Raw).Trim() } else { '' }
    if ($pinBuilt -ne $pin -or -not (Test-Path "$pinGenerator\bin\Release\net9.0\housecarl-generator.exe")) {
        Write-Host "building houseCARL's generator for the guards ($pin)"
        dotnet build $pinGenerator -c Release -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "houseCARL's generator in the submodule did not build; see the errors above." }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $pinStamp) | Out-Null
        Set-Content -Path $pinStamp -Value $pin -Encoding ASCII
    }

    $configs = if ($Configuration -eq 'Both') { @('Debug', 'Release') } else { @($Configuration) }
    foreach ($c in $configs) {
        Write-Host "building $c"
        dotnet build SkyWright.sln -c $c -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "the $c build failed; see the errors above (a running SkyWright or probe locks its files)." }
        $app = Get-ChildItem -Path "bin\$c" -Filter SkyWright.exe -Recurse -Depth 1 | Select-Object -First 1
        Write-Host "  $($app.FullName)"
        # the houseCARL integration module: its own solution, built after the app into its own folder (Directory.Build.props)
        Write-Host "building the houseCARL integration module, $c"
        dotnet build integration\housecarl\housecarl-integration.sln -c $c -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "the houseCARL integration module's $c build failed; see the errors above (a running lookprobe locks its files)." }
    }
}
finally { Pop-Location }
