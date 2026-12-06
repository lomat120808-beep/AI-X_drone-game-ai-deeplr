# PPO 두 모델을 같은 학습기(mlagents-learn)·같은 설정·같은 시드 목록으로 학습한다.
#  - LSTM : configs\ppo_drone.yaml 그대로
#  - PPO  : 같은 파일에서 network_settings.memory 블록만 제거(메모리 없는 MLP). 나머지 값은 모두 동일.
#
# 결과는 단계/모델/런 폴더로 분류된다:
#   runs\<Phase>\<ppo|lstm>\<run>_seed<N>_<날짜-시간>\
#       config.yaml        학습에 실제로 쓴 설정
#       run_info.json      소요 시간·초당 스텝·CPU·설정/빌드 해시·파라미터 수
#       curve.csv          TensorBoard 스칼라 전체(보상·에피소드 길이·손실 등)를 표로
#       checkpoints\       500k 간격 체크포인트(.pt + .onnx)
#       final.onnx         마지막 모델(평가에 쓰는 것)
#       DronePursuit\      ML-Agents 원본 출력(TensorBoard 이벤트, checkpoint.pt)
#   runs\summary.csv       모든 런 한 줄 요약
#
#  .\train.ps1 -Model LSTM -Seeds 1,2,3,4,5
#  .\train.ps1 -Model PPO  -Seeds 1 -MaxSteps 20000 -Phase smoke        # 연결 확인용 짧은 실행
#  .\train.ps1 -Model PPO  -HiddenUnits 192 -Tag wide                   # (선택) 파라미터 수를 LSTM에 맞춘 대조군
#  .\train.ps1 -Model LSTM -Seeds 1 -MaxSteps 2000000 -Gamma 0.998 -Tag g998 -Phase tune_gamma
param(
    [ValidateSet('LSTM', 'PPO')][string]$Model = 'LSTM',
    [int[]]$Seeds = @(1, 2, 3, 4, 5),
    [int]$Arenas = 8,
    [int]$MaxSteps = 0,
    [double]$Gamma = 0,
    [int]$HiddenUnits = 0,
    [string]$Tag = '',
    [ValidateSet('smoke', 'tune_gamma', 'final', 'indoor')][string]$Phase = 'final',
    [string]$Config = 'configs\ppo_drone.yaml',   # 실내 진입 개선 학습: configs\ppo_drone_indoor.yaml
    [int]$Port = 0,
    [string]$Env = "$PSScriptRoot\..\Builds\Comparison\DroneCompare.exe"
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$python = "$PSScriptRoot\.venv\Scripts\python.exe"
if (-not (Test-Path $python)) { throw "먼저 .\setup_python.ps1 을 실행하세요." }
if (-not (Test-Path $Env)) { throw "학습 빌드가 없습니다: Unity 메뉴 DeepLearningLab > Comparison > Build Windows" }
$Env = (Resolve-Path $Env).Path
# Unity 프로젝트 안이면 Resources로, 학습 전용 폴더(다른 PC)면 ..\ComparisonModels 로 복사
$models = if (Test-Path "$PSScriptRoot\..\Assets") { "$PSScriptRoot\..\Assets\Game\Comparison\Resources\ComparisonModels" } else { "$PSScriptRoot\..\ComparisonModels" }

$base = Get-Content $Config -Raw -Encoding UTF8
if ($Model -eq 'PPO') {
    # memory: 와 그 아래 들여쓰기된 두 줄(memory_size, sequence_length)을 제거
    $base = [regex]::Replace($base, '(?m)^[ \t]+memory:.*\r?\n([ \t]+(memory_size|sequence_length):.*\r?\n)+', '')
    if ($base -match 'memory_size') { throw "PPO 설정에서 memory 블록 제거 실패" }
}
if ($HiddenUnits -gt 0) { $base = $base -replace 'hidden_units: \d+', "hidden_units: $HiddenUnits" }
if ($MaxSteps -gt 0) { $base = $base -replace 'max_steps: \d+', "max_steps: $MaxSteps" }
if ($Gamma -gt 0) {
    if ($Gamma -ge 1) { throw "Gamma는 1보다 작아야 합니다: $Gamma" }
    $base = $base -replace 'gamma: [\d.]+', ('gamma: ' + $Gamma.ToString([Globalization.CultureInfo]::InvariantCulture))
}

$modelDir = "runs\$Phase\$($Model.ToLower())"
New-Item -ItemType Directory -Force $modelDir | Out-Null
# 동시 실행 시 CPU를 나눠 쓰도록 PyTorch 스레드 수 제한
if (-not $env:OMP_NUM_THREADS) { $env:OMP_NUM_THREADS = '4' }
# 한국어 Windows 기본 인코딩(cp949) 대신 UTF-8로 설정 파일을 읽게 한다(한글 주석 때문)
$env:PYTHONUTF8 = '1'

foreach ($seed in $Seeds) {
    $name = $Model.ToLower(); if ($Tag) { $name = "$name-$Tag" }
    $runId = "$name`_seed$seed`_$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    $runDir = "$modelDir\$runId"
    # 시드별 설정(sampling_seed = 학습 시드). 학습에 실제로 쓴 설정을 그대로 남긴다.
    $cfg = $base -replace 'sampling_seed: \d+', "sampling_seed: $seed"
    $tmpCfg = Join-Path $env:TEMP "$runId.yaml"
    [IO.File]::WriteAllText($tmpCfg, $cfg, (New-Object Text.UTF8Encoding $false))
    $p = if ($Port -gt 0) { $Port } else { 5005 + $seed * 10 + $(if ($Model -eq 'LSTM') { 100 } else { 0 }) }

    Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 학습 시작: $runDir (port $p)"
    $start = Get-Date
    & "$PSScriptRoot\.venv\Scripts\mlagents-learn.exe" $tmpCfg --env $Env --results-dir $modelDir --run-id $runId --seed $seed --no-graphics --base-port $p --env-args -compareMode train -arenas $Arenas
    if ($LASTEXITCODE -ne 0) { throw "mlagents-learn 실패 ($runId)" }
    $end = Get-Date
    Move-Item $tmpCfg "$runDir\config.yaml" -Force

    # 기록 정리: run_info.json, curve.csv, checkpoints\, final.onnx, runs\summary.csv
    $tagArgs = if ($Tag) { @('--tag', $Tag) } else { @() }   # 빈 문자열 인자는 PowerShell 5.1이 빼 버린다
    & $python export_run.py $runDir --model $Model --seed $seed --phase $Phase @tagArgs `
        --start $start.ToString('o') --end $end.ToString('o') --cpu "$((Get-CimInstance Win32_Processor).Name)" `
        --arenas $Arenas --env $Env --base-config $Config
    if ($LASTEXITCODE -ne 0) { throw "기록 정리 실패 ($runId)" }

    if ($Phase -ne 'smoke') {
        New-Item -ItemType Directory -Force $models | Out-Null
        Copy-Item "$runDir\final.onnx" "$models\$name`_seed$seed.onnx" -Force
        Write-Host "모델 복사: $models\$name`_seed$seed.onnx"
    }
    Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 학습 끝: $runDir"
}
