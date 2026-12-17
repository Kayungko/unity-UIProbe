# Run against a dedicated, open Unity packaging project with a copy of UIProbe/.
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Output,
    [string]$Pipeline = 'upipe'
)
$ErrorActionPreference = 'Stop'
$projectPath = (Resolve-Path -LiteralPath $Project).Path
$destination = (Resolve-Path -LiteralPath $Output).Path
for ($dir = Get-Item -LiteralPath $destination; $dir; $dir = $dir.Parent) {
    if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint -or
        (Test-Path -LiteralPath "$($dir.FullName)/.git") -or
        (Test-Path -LiteralPath "$($dir.FullName)/Assets") -or
        (Test-Path -LiteralPath "$($dir.FullName)/ProjectSettings")) {
        throw '请选择工程和仓库之外的独立输出目录。'
    }
}
$asset = 'Assets/Editor/unity-UIProbe/UIProbe'
$source = Join-Path $PSScriptRoot UIProbe
$staged = Join-Path $projectPath $asset
$scripts = @(Get-ChildItem -LiteralPath $source -Recurse -File -Filter '*.cs')
$payload = @(Get-ChildItem -LiteralPath $staged -Recurse -File -Force | Where-Object Extension -ne '.meta')
if (!$scripts.Count -or $payload.Count -ne $scripts.Count) { throw '打包工程中存在额外文件或缺少脚本。' }
foreach ($script in $scripts) {
    $copy = Join-Path $staged ([IO.Path]::GetRelativePath($source,$script.FullName))
    if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $script.FullName).Hash) {
        throw "打包源码与工作树不符 $copy"
    }
}
$version = [regex]::Match((Get-Content "$source/UIProbeUpdateChecker.cs" -Raw),'const string VERSION = "(\d+\.\d+\.\d+)"').Groups[1].Value
if (!$version) { throw '未找到 UIProbe 版本号。' }
$base = Join-Path $destination "unity-UIProbe-v$version"
$package = "$base.unitypackage"
$archive = "$base-hub.zip"
foreach ($file in $package,$archive,"$package.sha256","$archive.sha256") {
    if (Test-Path -LiteralPath $file) { throw "输出文件已存在 $file" }
}
$paths = ConvertTo-Json -InputObject @($asset) -Compress
$result = & $Pipeline exec export_asset_package --project-path $projectPath --set "assets=$paths" --set "output=$package" --json
if ($LASTEXITCODE -or !($result | ConvertFrom-Json).ok) { throw 'Pipeline 导出失败。' }
Compress-Archive -LiteralPath $package -DestinationPath $archive
foreach ($file in $package,$archive) {
    $digest = (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$file.sha256" -Value "$digest  $([IO.Path]::GetFileName($file))" -Encoding ascii
    Get-Item -LiteralPath $file
}
