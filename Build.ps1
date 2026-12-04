param([string]$Destination = (Join-Path $PSScriptRoot 'build'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Join-Path $env:windir 'System32\WinMetadata'
$destinationPath = New-Item -Type Directory -Path $Destination -Force
$references = @(
  'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Net.Http.dll',
  'System.Web.Extensions.dll', 'System.Windows.Forms.dll', 'System.Xaml.dll',
  'System.Runtime.dll', 'WPF\WindowsBase.dll',
  'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'WPF\UIAutomationClient.dll',
  'WPF\UIAutomationTypes.dll'
) | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$winrt = @('Foundation', 'Globalization', 'Graphics', 'Media', 'Storage') |
  ForEach-Object { '/reference:' + (Join-Path $metadata "Windows.$_.winmd") }
$sourceFiles = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName
$options = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', '/platform:x64',
  "/out:$($destinationPath.FullName)\YiMa.exe", "/win32manifest:$PSScriptRoot\app.manifest",
  "/win32icon:$PSScriptRoot\YiMa.ico", "/resource:$PSScriptRoot\YiMa.ico,YiMa.ico",
  "/resource:$PSScriptRoot\Main.xaml,Main.xaml", "/resource:$PSScriptRoot\History.xaml,History.xaml",
  "/resource:$PSScriptRoot\ApiSettings.xaml,ApiSettings.xaml")
& (Join-Path $framework 'csc.exe') @options @references @winrt @sourceFiles
if ($LASTEXITCODE -ne 0) { throw "C# build failed ($LASTEXITCODE)." }
