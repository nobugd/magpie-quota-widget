$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
# 使用系统自带的编译器，输出无控制台的单文件窗口程序。
$bin = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
& "$fx\csc.exe" /nologo /target:winexe /win32icon:"$PSScriptRoot\kitten.ico" /codepage:65001 /optimize+ /out:"$bin\QuotaWidget.exe" `
  /r:"$fx\System.Runtime.WindowsRuntime.dll" /r:"$fx\System.Numerics.dll" /r:"$fx\System.Numerics.Vectors.dll" /r:"$env:windir\System32\WinMetadata\Windows.UI.winmd" /r:"$env:windir\System32\WinMetadata\Windows.Foundation.winmd" /r:"$env:windir\System32\WinMetadata\Windows.System.winmd" /r:"$fx\System.Runtime.dll" `
  /r:"$fx\WPF\PresentationFramework.dll" /r:"$fx\WPF\PresentationCore.dll" `
  /r:"$fx\WPF\WindowsBase.dll" /r:"$fx\System.Xaml.dll" /r:System.Web.Extensions.dll `
  /win32manifest:"$PSScriptRoot\widget.manifest" /r:"$fx\WPF\UIAutomationClient.dll" /r:"$fx\WPF\UIAutomationTypes.dll" `
  /resource:"$PSScriptRoot\Menu.xaml",Menu.xaml "$PSScriptRoot\Menu.cs" `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll "$PSScriptRoot\Widget.cs" "$PSScriptRoot\Dock.cs" "$PSScriptRoot\Glass.cs" "$PSScriptRoot\Taskbar.cs" "$PSScriptRoot\Settings.cs"
if ($LASTEXITCODE) { throw '额度悬浮窗编译失败，请检查上方编译信息。' }
