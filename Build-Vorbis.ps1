#requires -PSEdition Core
param([Parameter(Mandatory=$true)][string]$GameDir)
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll')
Add-Type -Path (Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll')
$root=$PSScriptRoot
$sourcePath=Join-Path $PSScriptRoot 'third-party/NVorbis'
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
Get-ChildItem $sourcePath -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object {$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($_.FullName)))}
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText('[assembly:System.Reflection.AssemblyVersion("0.10.5.0")]'))
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
Get-ChildItem (Join-Path $GameDir 'NuclearOption_Data/Managed') -Filter *.dll | Sort-Object Name | ForEach-Object {$refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($_.FullName))}
$opt=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true)
$comp=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('OVERWATCH.Vorbis',$trees,$refs,$opt)
$dest=Join-Path $root 'bin/OVERWATCH.Vorbis.dll'
$stream=[IO.File]::Create($dest)
try{$result=$comp.Emit($stream)}finally{$stream.Dispose()}
$result.Diagnostics | Where-Object Severity -eq Error | ForEach-Object {$_.ToString()}
if(!$result.Success){throw 'Decoder compile failed'}
Write-Output 'Compiled NVorbis 0.10.5 source against the existing Unity runtime; no duplicate framework DLLs needed.'
