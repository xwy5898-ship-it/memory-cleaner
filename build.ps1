param([switch]$Test)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$common = @('/nologo', '/platform:x64', '/codepage:65001', '/optimize+', '/warnaserror+')

Push-Location -LiteralPath $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path codex_workspace | Out-Null
    & $compiler @common /target:exe /out:codex_workspace\QingYuHost.exe src\ChromeProtocol.cs src\NativeHost.cs
    if ($LASTEXITCODE -ne 0) { throw '本机消息宿主编译失败' }
    if ($Test) {
        & $compiler @common /target:exe /out:codex_workspace\MemoryTests.exe src\Memory.cs tests\MemoryTests.cs
        if ($LASTEXITCODE -ne 0) { throw '测试编译失败' }
        & .\codex_workspace\MemoryTests.exe
        if ($LASTEXITCODE -ne 0) { throw '测试未通过' }
        & $compiler @common /target:exe /out:codex_workspace\DiagnosticsTests.exe `
            '/r:System.Net.Http.dll,System.Runtime.Serialization.dll,System.Xml.Linq.dll,System.Management.dll' `
            src\Diagnostics.cs src\Temperatures.cs tests\DiagnosticsTests.cs
        if ($LASTEXITCODE -ne 0) { throw '体检测试编译失败' }
        & .\codex_workspace\DiagnosticsTests.exe
        if ($LASTEXITCODE -ne 0) { throw '体检测试未通过' }
    }
    & $compiler @common /target:winexe '/out:一键加速.exe' /win32icon:src\App.ico `
        /resource:src\Main.xaml,Main.xaml /resource:src\Ball.xaml,Ball.xaml "/lib:$framework\WPF" `
        '/resource:chrome-extension\icon16.png,icon16.png' '/resource:chrome-extension\icon24.png,icon24.png' `
        '/resource:chrome-extension\icon32.png,icon32.png' '/resource:chrome-extension\icon48.png,icon48.png' `
        '/resource:chrome-extension\icon128.png,icon128.png' `
        '/resource:chrome-extension\manifest.json,manifest.json' '/resource:chrome-extension\worker.js,worker.js' `
        '/resource:chrome-extension\popup.html,popup.html' '/resource:chrome-extension\popup.js,popup.js' `
        '/resource:chrome-extension\guard.js,guard.js' '/resource:codex_workspace\QingYuHost.exe,QingYuHost.exe' `
        '/r:System.Xaml.dll,PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Drawing.dll,System.Management.dll' `
        '/r:System.Net.Http.dll,System.Runtime.Serialization.dll,System.Xml.Linq.dll,System.Windows.Forms.dll' `
        src\App.cs src\Desktop.cs src\Memory.cs src\ChromeProtocol.cs src\ChromeLink.cs src\Diagnostics.cs src\Temperatures.cs src\Panels.cs
    if ($LASTEXITCODE -ne 0) { throw '应用编译失败，请确认程序已退出' }
    if ($Test) {
        & $compiler @common /target:exe /main:QingYu.BridgeTests /out:codex_workspace\BridgeTests.exe `
            src\ChromeProtocol.cs src\ChromeLink.cs src\NativeHost.cs tests\BridgeTests.cs
        if ($LASTEXITCODE -ne 0) { throw '通信测试编译失败' }
        & .\codex_workspace\BridgeTests.exe
        if ($LASTEXITCODE -ne 0) { throw '通信测试未通过' }
    }
    Get-Item -LiteralPath .\一键加速.exe
} finally {
    Pop-Location
}
