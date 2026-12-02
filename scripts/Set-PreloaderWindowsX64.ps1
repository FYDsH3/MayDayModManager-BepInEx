param(
    [Parameter(Mandatory)][string] $SourceCore,
    [Parameter(Mandatory)][string] $DestinationCore
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $SourceCore 'BepInEx.Preloader.dll'
$expected = '55D3895351A9D16B63B6F35F1C01B44AC650979E853D0BD3A442B92A082AF64F'
if ((Get-FileHash -LiteralPath $source).Hash -ne $expected) {
    throw 'This Windows x64 patch requires the original BepInEx 5.4.23.5 preloader.'
}

[void][Reflection.Assembly]::LoadFrom((Join-Path $SourceCore 'Mono.Cecil.dll'))
$module = [Mono.Cecil.ModuleDefinition]::ReadModule($source)
try {
    $method = $module.GetType('BepInEx.Preloader.PlatformUtils').Methods |
        Where-Object Name -eq 'SetPlatform'
    $instructions = $method.Body.Instructions
    $probe = $instructions | Where-Object Offset -eq 0x1e9
    if ($probe.Operand.DeclaringType.FullName -ne 'System.Reflection.Module' -or
        $probe.Operand.Name -ne 'GetPEKind') {
        throw 'BepInEx platform probe did not match the expected method.'
    }

    # Preserve OS and pointer-size detection. The removed branch only adds the
    # ARM flag, which is inapplicable to this Windows x64 loader bundle.
    foreach ($instruction in $instructions) {
        if ($instruction.Offset -ge 0x1d6 -and $instruction.Offset -lt 0x1ff) {
            $instruction.OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
            $instruction.Operand = $null
        }
    }

    $module.Write((Join-Path $DestinationCore 'BepInEx.Preloader.dll'))
} finally {
    $module.Dispose()
}
