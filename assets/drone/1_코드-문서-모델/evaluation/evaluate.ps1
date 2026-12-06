# 7.2 반복 평가: 같은 평가 사례(주 시나리오 4 × 행동 2 × 100 = 800)를
# FSM, BT+GOAP, PPO+LSTM 시드 5개, PPO 시드 5개에 적용 → 총 800 × 12 = 9,600회.
# 평가 전용 시나리오 Relocation은 -Scenarios Relocation 으로 따로 돌리고 따로 집계한다.
#  .\evaluate.ps1                                  # Test, 주 시나리오 4개, 네 AI 전부
#  .\evaluate.ps1 -Split Validation                # 검증 사례
#  .\evaluate.ps1 -Split Validation -Scenarios Relocation   # 평가 전용 시나리오(결과: <Split>_Relocation)
#  조정 단계(gamma 후보별, Validation 사례 25 × 8 = 200개, 결과는 Results\eval\Validation_<Tag>):
#  .\evaluate.ps1 -Split Validation -Cases 25 -Agents PPO,LSTM -Seeds 1 -Tag g99
# ONNX 모델은 빌드에 포함되어야 한다(Assets\Game\Comparison\Resources\ComparisonModels → 빌드). eval_ppo.ps1이 이 과정을 자동으로 한다.
param(
    [string]$Split = 'Validation',
    [int]$Cases = 100,
    [string[]]$Seeds = @(1, 2, 3, 4, 5),
    [int]$Arenas = 4,
    [int]$TrajCases = 3,
    [string]$Tag = '',
    [string[]]$Scenarios = @('ContainerHide', 'BuildingInterior', 'BuildingInOut', 'BetweenBuildings'),
    [string]$OutDir = '',
    [string]$Env = "$PSScriptRoot\..\Builds\Comparison\DroneCompare.exe",
    [string[]]$Agents = @('FSM', 'BTGOAP', 'LSTM', 'PPO')
)
$ErrorActionPreference = 'Stop'
# powershell -File 로 부르면 "1,2"가 배열이 아니라 문자열로 들어온다(정수 배열이면 12가 됨) → 쉼표로 나눠 정규화
function Split-List($v) { @($v | ForEach-Object { "$_" -split '[,\s]+' } | Where-Object { $_ }) }
[int[]]$Seeds = @(Split-List $Seeds | ForEach-Object { [int]$_ })
$Agents = Split-List $Agents
$Scenarios = Split-List $Scenarios
# 상대 경로 -OutDir / -Env 는 호출한 위치 기준으로 해석한다(아래 Set-Location 전에 절대 경로로 바꾼다).
if ($OutDir -and -not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = [IO.Path]::GetFullPath((Join-Path (Get-Location).Path $OutDir)) }
if ($PSBoundParameters.ContainsKey('Env') -and -not [IO.Path]::IsPathRooted($Env)) { $Env = [IO.Path]::GetFullPath((Join-Path (Get-Location).Path $Env)) }
Set-Location $PSScriptRoot
if (-not (Test-Path $Env)) { throw "빌드가 없습니다: $Env" }
$out = $OutDir
if (-not $out) {
    $out = "$PSScriptRoot\..\Results\eval\$Split"
    if ($Scenarios.Count -eq 1 -and $Scenarios[0] -eq 'Relocation') { $out += '_Relocation' }
    if ($Tag) { $out += "_$Tag" }
}
New-Item -ItemType Directory -Force $out | Out-Null
$out = (Resolve-Path $out).Path
$scenarioArg = ($Scenarios -join ',')

function Invoke-Eval([string]$brain, [string]$model, [string]$seed) {
    $name = if ($model) { "$brain`_$model" } else { $brain }
    $csv = "$out\$name.csv"
    Remove-Item $csv, "$out\$name.traj.csv" -ErrorAction SilentlyContinue -Confirm:$false
    $argList = @('-batchmode', '-nographics', '-compareMode', 'eval', '-brain', $brain, '-split', $Split, '-cases', $Cases,
              '-scenarios', $scenarioArg, '-arenas', $Arenas, '-trainSeed', $seed, '-out', "`"$csv`"", '-trajCases', $TrajCases, '-logFile', "`"$out\$name.log`"")
    if ($model) { $argList += @('-model', $model) }
    Write-Host "평가: $name  ($Split, $scenarioArg)"
    $p = Start-Process -FilePath $Env -ArgumentList $argList -PassThru -Wait -NoNewWindow
    if ($p.ExitCode -ne 0) { throw "평가 실패: $name (로그 $out\$name.log)" }
    $rows = (Get-Content $csv | Measure-Object -Line).Lines - 1
    $want = $Cases * $Scenarios.Count * 2
    if ($rows -ne $want) { throw "평가 결과 행 수가 다릅니다: $name $rows / $want (로그 $out\$name.log)" }
}

foreach ($a in $Agents) {
    if ($a -in 'FSM', 'BTGOAP') { Invoke-Eval $a '' '-' }
    else {
        $prefix = $a.ToLower(); if ($Tag) { $prefix += "-$Tag" }
        foreach ($s in $Seeds) { Invoke-Eval $a "$prefix`_seed$s" "$s" }
    }
}
Write-Host "평가 완료 → $out"
