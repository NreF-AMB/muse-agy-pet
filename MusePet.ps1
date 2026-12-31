# MusePet Launcher (runs natively on Windows .NET Framework 4.x)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcFiles = Get-ChildItem (Join-Path $ScriptDir 'src\*.cs') | Sort-Object Name | ForEach-Object {
    [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8)
}

$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
$params = New-Object System.CodeDom.Compiler.CompilerParameters
$params.GenerateInMemory = $true
$params.GenerateExecutable = $false
$params.CompilerOptions = '/optimize+'
$params.ReferencedAssemblies.AddRange(@(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll'
))

$results = $provider.CompileAssemblyFromSource($params, [string[]]$srcFiles)
if ($results.Errors.HasErrors) {
    $errs = ($results.Errors | ForEach-Object { $_.ToString() }) -join "`n"
    [System.Windows.Forms.MessageBox]::Show("MusePet 启动失败:`n$errs", "MusePet", [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
    exit 1
}

$progType = $results.CompiledAssembly.GetType('MusePet.Program')
$runMethod = $progType.GetMethod('RunWithBaseDir', [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::Static)
$runMethod.Invoke($null, [object[]]@([string]$ScriptDir))