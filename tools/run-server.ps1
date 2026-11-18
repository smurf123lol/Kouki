<#
.SYNOPSIS
    Собирает Kouki.Kagedama.Api с распознаванием речи и запускает сервер.

.DESCRIPTION
    Собирает и запускает ядро сервера. Слух (sherpa-onnx) в ядре больше не живёт
    (T149): он приходит модулем `un`, который хосту отдаётся через Kouki:ModulesPath
    (соберите его stage-modules.sh в Linux-окружении или установите деплоем модулей).

.EXAMPLE
    .\tools\run-server.ps1 -Token $env:KOUKI_TOKEN
#>
[CmdletBinding()]
param(
    [string] $Port = '5300',
    # Токен не хранится в репозитории: -Token или переменная окружения KOUKI_TOKEN
    [string] $Token = $env:KOUKI_TOKEN,
    [string] $DatabasePath,
    [string] $AudioDirectory,
    [switch] $NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'Kouki.Kagedama.Api\Kouki.Kagedama.Api.csproj'
$apiDir = Join-Path $repo 'Kouki.Kagedama.Api\bin\Debug\net10.0'
if (-not $Token) {
    throw 'Токен не задан: передайте -Token или задайте переменную окружения KOUKI_TOKEN.'
}

if (-not $NoBuild) {
    Write-Host "сборка: $project"

    & dotnet restore $project -m:1 -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw "restore завершился с кодом $LASTEXITCODE" }

    & dotnet build $project --no-restore -m:1 -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw "build завершился с кодом $LASTEXITCODE" }
}

if (-not $DatabasePath) { $DatabasePath = Join-Path $repo 'kouki.sqlite' }
if (-not $AudioDirectory) { $AudioDirectory = Join-Path $repo 'audio' }

$env:Kouki__Token = $Token
$env:Kouki__DatabasePath = [IO.Path]::GetFullPath($DatabasePath)
$env:Kouki__AudioDirectory = [IO.Path]::GetFullPath($AudioDirectory)
Write-Host "запуск: http://0.0.0.0:$Port (токен задан, БД $($env:Kouki__DatabasePath))"
Set-Location -LiteralPath $apiDir
& dotnet Kouki.Kagedama.Api.dll --urls "http://0.0.0.0:$Port"