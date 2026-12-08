# Builds a native ARM64 QuickAsk.exe against .NET Framework 4.8.1.
# Uses Visual Studio's Roslyn compiler, because the csc.exe that ships with Windows can't target ARM64.
$roslyn = Get-ChildItem 'C:\Program Files\Microsoft Visual Studio' -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
    Where-Object FullName -match '\\Roslyn\\' | Select-Object -First 1 -ExpandProperty FullName
if (-not $roslyn) { throw "Visual Studio's Roslyn compiler (csc.exe) was not found." }

$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
Get-Process QuickAsk -ErrorAction SilentlyContinue | Stop-Process -Force

& $roslyn /nologo /noconfig /nostdlib /target:winexe /platform:arm64 /optimize+ /nowarn:CS8012 `
    /win32manifest:"$PSScriptRoot\app.manifest" `
    /out:"$PSScriptRoot\QuickAsk.exe" `
    /r:"$fw\mscorlib.dll" /r:"$fw\System.dll" /r:"$fw\System.Windows.Forms.dll" /r:"$fw\System.Drawing.dll" `
    /r:"$fw\WPF\UIAutomationClient.dll" /r:"$fw\WPF\UIAutomationTypes.dll" /r:"$fw\WPF\WindowsBase.dll" `
    /r:"$fw\WPF\PresentationCore.dll" /r:"$fw\WPF\PresentationFramework.dll" /r:"$fw\System.Xaml.dll" `
    "$PSScriptRoot\QuickAsk.cs" "$PSScriptRoot\Popup.cs"
if ($LASTEXITCODE -eq 0) { "Built $PSScriptRoot\QuickAsk.exe" }
