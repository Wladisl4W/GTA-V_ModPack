param([switch]$Integration)
$ErrorActionPreference = 'Stop'
$repo = (Split-Path (Split-Path (Split-Path (Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent) -Parent) -Parent) -Parent)
$exe = Join-Path $repo 'scripts\ReloaderPlugins\Tools\PedToProp\Files\Runtime\PedToProp.exe'
$source = 'P:\GTA V\Peds\MinionsYellowRainbowJacket\!ready'
$name = 'minionYellowBlueJacket'
$testRoot = Join-Path $env:TEMP ('PedToPropTests-' + [guid]::NewGuid().ToString('N'))
$resolvedTemp = [IO.Path]::GetFullPath($env:TEMP).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not [IO.Path]::GetFullPath($testRoot).StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test path.' }
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
try {
    $inputDir = Join-Path $testRoot 'input'
    New-Item -ItemType Directory -Path $inputDir | Out-Null
    foreach ($ext in @('ydd','ytd','yft','ymt')) {
        Copy-Item -LiteralPath (Join-Path $source "$name.$ext") -Destination $inputDir
    }
    $files = @('ydd','ytd','yft','ymt') | ForEach-Object { Join-Path $inputDir "$name.$_" }
    function Check([string[]]$paths, [bool]$expected) {
        $psi = New-Object Diagnostics.ProcessStartInfo
        $psi.FileName = $exe
        $psi.Arguments = '--check ' + (($paths | ForEach-Object { '"' + $_ + '"' }) -join ' ')
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $process = [Diagnostics.Process]::Start($psi)
        $text = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        if (($process.ExitCode -eq 0) -ne $expected) { throw "Unexpected check result: $text" }
    }
    Check $files $true
    Check $files[0..2] $false
    Check @($files[0],$files[1],$files[2],$files[2]) $false
    $bad = Join-Path $testRoot 'bad'
    New-Item -ItemType Directory -Path $bad | Out-Null
    foreach ($path in $files) { Copy-Item -LiteralPath $path -Destination $bad }
    $badYtd = Join-Path $bad "$name.ytd"
    $bytes = [IO.File]::ReadAllBytes($badYtd)
    $bytes[0] = 0
    [IO.File]::WriteAllBytes($badYtd, $bytes)
    Check (@('ydd','ytd','yft','ymt') | ForEach-Object { Join-Path $bad "$name.$_" }) $false
    Write-Output 'Input validation: OK'

    if ($Integration) {
        $blender = 'C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe'
        $dependencies = Join-Path $env:LOCALAPPDATA 'ModPack\PedToProp\Dependencies\2.9.0'
        if (-not (Test-Path -LiteralPath (Join-Path $dependencies 'ready.txt'))) { throw 'Run setup.ps1 first.' }
        $env:PEDTOPROP_SOLLUMZ_PARENT = Join-Path $dependencies 'addon'
        $env:PEDTOPROP_SOLLUMZ_LIB = Join-Path $dependencies 'lib'
        $worker = Join-Path $repo 'scripts\ReloaderPlugins\Tools\PedToProp\Files\Source\convert_blender.py'
        $result = Join-Path $testRoot 'result'
        $previousPreference = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        $output = & $blender -b --factory-startup --python $worker -- $inputDir $name $result 2>&1
        $ErrorActionPreference = $previousPreference
        if ($LASTEXITCODE -ne 0 -or ($output -join "`n") -notmatch 'PEDTOPROP_OK') { throw "Conversion failed: $($output -join "`n")" }
        foreach ($ext in @('.ydr','_preview.png')) {
            if (-not (Test-Path -LiteralPath (Join-Path $result ('prop_p2p_' + $name.ToLowerInvariant() + $ext)))) { throw "Missing output $ext" }
        }
        if (Test-Path -LiteralPath (Join-Path $result ('prop_p2p_' + $name.ToLowerInvariant() + '.ytd'))) { throw 'Unexpected external texture dictionary.' }
        if (Test-Path -LiteralPath (Join-Path $result ('prop_p2p_' + $name.ToLowerInvariant() + '_typ.ytyp'))) { throw 'Unexpected archetype file.' }
        $verify = Join-Path $repo 'scripts\ReloaderPlugins\Tools\PedToProp\Files\Runtime\verify_blender.py'
        $ErrorActionPreference = 'Continue'
        $verified = & $blender -b --factory-startup --python $verify -- $result ('prop_p2p_' + $name.ToLowerInvariant()) 2>&1
        $ErrorActionPreference = $previousPreference
        if ($LASTEXITCODE -ne 0 -or ($verified -join "`n") -notmatch 'VERIFY_RESULT.*meshes 3 images [1-9].*missing \[\]') { throw "Exported model did not re-import correctly: $($verified -join "`n")" }
        $result2 = Join-Path $testRoot 'repeat'
        $ErrorActionPreference = 'Continue'
        $secondName = 'prop_p2p_' + $name.ToLowerInvariant() + '_2'
        $output2 = & $blender -b --factory-startup --python $worker -- $inputDir $name $result2 80.0 $secondName safe 2>&1
        $ErrorActionPreference = $previousPreference
        if ($LASTEXITCODE -ne 0 -or ($output2 -join "`n") -notmatch "PEDTOPROP_OK $secondName .*scale 80.0" -or
            -not (Test-Path -LiteralPath (Join-Path $result2 ($secondName + '.ydr')))) {
            throw 'Conversion at x80 with a distinct prop name failed.'
        }
        foreach ($case in @(
            @('captainamerica','P:\GTA V\Peds\AllThatIHave - (Unsorted)\All','40.0'),
            @('SpidermanRed','P:\GTA V\Unsorted\tempMNOGO2\3','2.0'))) {
            $caseName = $case[0]
            $caseInput = Join-Path $testRoot ('input-' + $caseName)
            $caseOutput = Join-Path $testRoot ('output-' + $caseName)
            New-Item -ItemType Directory -Path $caseInput | Out-Null
            foreach ($ext in @('ydd','ytd','yft','ymt')) {
                Copy-Item -LiteralPath (Join-Path $case[1] ($caseName + '.' + $ext)) -Destination $caseInput
            }
            $prop = 'prop_p2p_' + $caseName.ToLowerInvariant()
            $ErrorActionPreference = 'Continue'
            $converted = & $blender -b --factory-startup --python $worker -- $caseInput $caseName $caseOutput $case[2] $prop safe 2>&1
            $convertedExit = $LASTEXITCODE
            $ErrorActionPreference = $previousPreference
            if ($convertedExit -ne 0 -or ($converted -join "`n") -notmatch "PEDTOPROP_OK $prop ") {
                throw "Affected ped conversion failed: $caseName : $($converted -join "`n")"
            }
            $ErrorActionPreference = 'Continue'
            $checked = & $blender -b --factory-startup --python $verify -- $caseOutput $prop 2>&1
            $checkedExit = $LASTEXITCODE
            $ErrorActionPreference = $previousPreference
            if ($checkedExit -ne 0 -or ($checked -join "`n") -notmatch 'VERIFY_RESULT.*missing \[\]' -or
                ($checked -join "`n") -notmatch 'VERIFY_SHADERS default.sps') {
                throw "Affected ped material check failed: $caseName : $($checked -join "`n")"
            }
            $detailedOutput = Join-Path $testRoot ('detailed-' + $caseName)
            $ErrorActionPreference = 'Continue'
            $detailed = & $blender -b --factory-startup --python $worker -- $caseInput $caseName $detailedOutput $case[2] $prop detailed 2>&1
            $detailedExit = $LASTEXITCODE
            $ErrorActionPreference = $previousPreference
            if ($detailedExit -ne 0 -or ($detailed -join "`n") -notmatch "PEDTOPROP_OK $prop ") {
                throw "Detailed material conversion failed: $caseName : $($detailed -join "`n")"
            }
            $expectedShader = if ($caseName -eq 'captainamerica') { 'default.sps' } else { 'normal_spec.sps' }
            $ErrorActionPreference = 'Continue'
            $checked = & $blender -b --factory-startup --python $verify -- $detailedOutput $prop 2>&1
            $checkedExit = $LASTEXITCODE
            $ErrorActionPreference = $previousPreference
            if ($checkedExit -ne 0 -or ($checked -join "`n") -notmatch 'VERIFY_RESULT.*missing \[\]' -or
                ($checked -join "`n") -notmatch ('VERIFY_SHADERS ' + [regex]::Escape($expectedShader))) {
                throw "Detailed material check failed: $caseName : $($checked -join "`n")"
            }
        }
        $badInput = Join-Path $testRoot 'input-DCUOSuperman'
        New-Item -ItemType Directory -Path $badInput | Out-Null
        foreach ($ext in @('ydd','ytd','yft','ymt')) {
            Copy-Item -LiteralPath (Join-Path 'P:\GTA V\Peds\AllThatIHave - (Unsorted)\5' ('DCUOSuperman.' + $ext)) -Destination $badInput
        }
        $ErrorActionPreference = 'Continue'
        $badOutput = & $blender -b --factory-startup --python $worker -- $badInput DCUOSuperman (Join-Path $testRoot 'bad-output') 1.0 prop_p2p_dcuosuperman safe 2>&1
        $badExit = $LASTEXITCODE
        $ErrorActionPreference = $previousPreference
        if ($badExit -eq 0 -or ($badOutput -join "`n") -notmatch 'Не найдена diffuse-текстура') {
            throw 'Missing diffuse texture was not rejected.'
        }
        $variantName = 'spiderkong5'
        $variantInput = Join-Path $testRoot 'variant-input'
        $variantPreview = Join-Path $testRoot 'variant-preview'
        $variantOutput = Join-Path $testRoot 'variant-output'
        New-Item -ItemType Directory -Path $variantInput | Out-Null
        foreach ($ext in @('ydd','ytd','yft','ymt')) {
            Copy-Item -LiteralPath (Join-Path 'P:\GTA V\Peds\AllThatIHave - (Unsorted)\All' ($variantName + '.' + $ext)) -Destination $variantInput
        }
        $inspector = Join-Path $repo 'scripts\ReloaderPlugins\Tools\PedToProp\Files\Runtime\inspect_blender.py'
        $ErrorActionPreference = 'Continue'
        $inspected = & $blender -b --factory-startup --python $inspector -- $variantInput $variantName $variantPreview 2>&1
        $inspectExit = $LASTEXITCODE
        $ErrorActionPreference = $previousPreference
        if ($inspectExit -ne 0 -or ($inspected -join "`n") -notmatch 'PEDTOPROP_COMPONENTS 5') { throw 'Variant inspection failed.' }
        [xml]$manifest = Get-Content -LiteralPath (Join-Path $variantPreview 'components.xml') -Raw
        $parts = @($manifest.Components.Component)
        if ($parts.Count -ne 5) { throw 'Incorrect component manifest.' }
        foreach ($part in $parts) {
            if (-not (Test-Path -LiteralPath (Join-Path $variantPreview $part.preview))) { throw 'Missing component preview.' }
        }
        [xml]$selection = '<Selection><Component /></Selection>'
        $selection.DocumentElement.SelectSingleNode('Component').SetAttribute('id', $parts[1].id)
        $selectionPath = Join-Path $variantPreview 'selection.xml'
        $selection.Save($selectionPath)
        $variantProp = 'prop_p2p_spiderkong5'
        $ErrorActionPreference = 'Continue'
        $variantConverted = & $blender -b --factory-startup --python $worker -- $variantInput $variantName $variantOutput 1.0 $variantProp safe $selectionPath 2>&1
        $variantExit = $LASTEXITCODE
        $ErrorActionPreference = $previousPreference
        if ($variantExit -ne 0 -or ($variantConverted -join "`n") -notmatch 'PEDTOPROP_SELECTION 1') { throw "Selected variant conversion failed: $($variantConverted -join "`n")" }
        $ErrorActionPreference = 'Continue'
        $variantChecked = & $blender -b --factory-startup --python $verify -- $variantOutput $variantProp 2>&1
        $variantCheckedExit = $LASTEXITCODE
        $ErrorActionPreference = $previousPreference
        if ($variantCheckedExit -ne 0 -or ($variantChecked -join "`n") -notmatch 'VERIFY_RESULT.*meshes 1 images [1-9].*missing \[\]') { throw "Selected variant re-import failed: $($variantChecked -join "`n")" }
        $selection.DocumentElement.SelectSingleNode('Component').SetAttribute('id', 'missing-part')
        $selection.Save($selectionPath)
        $ErrorActionPreference = 'Continue'
        $rejected = & $blender -b --factory-startup --python $worker -- $variantInput $variantName (Join-Path $testRoot 'invalid-variant-output') 1.0 $variantProp safe $selectionPath 2>&1
        $rejectExit = $LASTEXITCODE
        $ErrorActionPreference = $previousPreference
        if ($rejectExit -eq 0 -or ($rejected -join "`n") -notmatch 'Selected ped part is missing') { throw 'Invalid variant selection was not rejected.' }
        Write-Output 'Blender conversion, x80, affected materials and missing-texture rejection: OK'
        Write-Output 'Variant previews, selected export, re-import and invalid selection: OK'
    }
} finally {
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
