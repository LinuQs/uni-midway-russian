param([string]$Out="$PSScriptRoot\..\out", [string]$Payload, [string]$Banner, [string]$Icon)
$ErrorActionPreference='Stop'
$fw=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$catalog = '-'
if ($Payload) { $catalog=(Resolve-Path -LiteralPath $Payload).Path }
$Out=(New-Item -Force -Type Directory $Out).FullName
python -B "$PSScriptRoot\bundle.py" $catalog "$Out\patch.gz"
if ($LASTEXITCODE) { throw 'Packaging failed' }
$common=@('/nologo','/platform:x64','/optimize+','/codepage:65001',"/win32manifest:$PSScriptRoot\app.manifest","/lib:$fw\WPF",'/r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll,System.Windows.Forms.dll',"/resource:$Out\patch.gz,patch","/resource:$PSScriptRoot\Window.xaml,window","$PSScriptRoot\Vpk.cs","$PSScriptRoot\Localization.cs","$PSScriptRoot\Patch.cs","$PSScriptRoot\Program.cs")
if ($Icon) { $common += "/win32icon:$((Resolve-Path -LiteralPath $Icon).Path)" }
if ($Banner) { $common += "/resource:$((Resolve-Path -LiteralPath $Banner).Path),art" }
& "$fw\csc.exe" /target:winexe "/out:$Out\Uni-Midway.exe" @common
if ($LASTEXITCODE) { throw 'Application compilation failed' }
if (!$Payload) { Get-FileHash "$Out\Uni-Midway.exe"; return }
& "$fw\csc.exe" /nologo /platform:x64 /codepage:65001 /target:exe "/out:$Out\MidwayChecks.exe" "/lib:$fw\WPF" /r:PresentationCore.dll,PresentationFramework.dll,WindowsBase.dll,System.Xaml.dll "/r:$Out\Uni-Midway.exe" "$PSScriptRoot\Check.cs"
if ($LASTEXITCODE) { throw 'Check compilation failed' }
& "$Out\MidwayChecks.exe" $catalog $Out
if ($LASTEXITCODE) { throw 'Verification failed' }
Get-FileHash "$Out\Uni-Midway.exe"
