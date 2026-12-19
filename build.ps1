# 用 Windows 自带的 csc 编译（不需要装任何 SDK）
param([string]$Out = "NoShut.exe")

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "找不到 csc.exe，请改用 dotnet build NoShut.csproj" }

Push-Location $PSScriptRoot
try {
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ "/out:$Out" `
        /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll NoShut.cs
    if ($LASTEXITCODE -ne 0) { throw "编译失败" }
    Write-Host "已生成 $(Join-Path $PSScriptRoot $Out)"
}
finally { Pop-Location }
