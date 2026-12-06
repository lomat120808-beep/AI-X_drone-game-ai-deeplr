# 학습된 PPO·PPO+LSTM 모델 평가 → 결과 내보내기 (한 번에)
#  1) ONNX 모델을 프로젝트 Resources로 복사   2) Unity 배치 빌드(모델이 빌드에 포함됨)
#  3) 네 AI 평가: 주 시나리오 4개 + 평가 전용 Relocation(따로)   4) 분석   5) 결과 폴더·zip 생성
# 사용 예:
#  .\eval_ppo.ps1                                   # Validation, 시드 1-5, 네 AI
#  .\eval_ppo.ps1 -Cases 5 -Seeds 1                 # 빠른 확인(몇 분)
#  .\eval_ppo.ps1 -Split Validation -Cases 25 -Agents PPO,LSTM -Seeds 1 -Tag g995 -NoRelocation   # gamma 조정 후보
#  .\eval_ppo.ps1 -Split Test -ConfirmTest          # 최종 평가(모든 설정을 고정한 뒤 한 번만)
param(
    [string]$Models = "$PSScriptRoot\..\models",
    [string]$Project = "",
    [string]$Unity = "C:\Program Files\Unity\Hub\Editor\6000.3.23f1\Editor\Unity.exe",
    [string]$Split = 'Validation',
    [int]$Cases = 100,
    [string[]]$Seeds = @(1, 2, 3, 4, 5),
    [string]$Tag = '',
    [string[]]$Agents = @('FSM', 'BTGOAP', 'LSTM', 'PPO'),
    [int]$TrajCases = 3,
    [string]$Python = '',
    [switch]$SkipBuild,
    [switch]$NoRelocation,
    [switch]$ConfirmTest
)
$ErrorActionPreference = 'Stop'
# powershell -File 로 부르면 "1,2"가 배열이 아니라 문자열로 들어온다(정수 배열이면 12가 됨) → 쉼표로 나눠 정규화
function Split-List($v) { @($v | ForEach-Object { "$_" -split '[,\s]+' } | Where-Object { $_ }) }
[int[]]$Seeds = @(Split-List $Seeds | ForEach-Object { [int]$_ })
$Agents = Split-List $Agents
if (-not $Project) { throw "Specify -Project with the complete original Unity project (Assets, Packages, ProjectSettings). The source snapshot is incomplete." }
$root = (Resolve-Path -LiteralPath $Project).Path
if (-not (Test-Path "$root\Assets\Game\Comparison")) { throw "Comparison source missing in -Project" }
if ($Split -eq 'Test' -and -not $ConfirmTest) { throw "Test 분할은 최종 평가에 한 번만 씁니다. 정말 실행하려면 -ConfirmTest 를 붙이세요." }
$stamp = Get-Date -Format 'yyyyMMdd_HHmm'
$name = $Split; if ($Tag) { $name += "_$Tag" }
$export = "$root\Results\export\${name}_$stamp"
New-Item -ItemType Directory -Force $export | Out-Null
Start-Transcript -Path "$export\console.log" | Out-Null
try {
    # ── 1) 모델 복사 ──
    $dest = "$root\Assets\Game\Comparison\Resources\ComparisonModels"
    New-Item -ItemType Directory -Force $dest | Out-Null
    $need = @()
    foreach ($a in $Agents | Where-Object { $_ -in 'LSTM', 'PPO' }) {
        $prefix = $a.ToLower(); if ($Tag) { $prefix += "-$Tag" }
        foreach ($s in $Seeds) { $need += "$prefix`_seed$s.onnx" }
    }
    $hashes = [ordered]@{}
    if ($need.Count -gt 0) {
        $missing = $need | Where-Object { -not (Test-Path (Join-Path $Models $_)) }
        if ($missing) { throw "모델이 없습니다 ($Models):`n  " + ($missing -join "`n  ") }
        foreach ($m in $need) {
            Copy-Item (Join-Path $Models $m) $dest -Force
            $hashes[$m] = (Get-FileHash (Join-Path $Models $m) -Algorithm SHA256).Hash
        }
        Write-Host "모델 $($need.Count)개 복사 → $dest"
    }

    # ── 2) 빌드 ──
    $exe = "$root\Builds\Comparison\DroneCompare.exe"
    if (-not $SkipBuild) {
        if (-not (Test-Path $Unity)) { throw "Unity를 찾을 수 없습니다: $Unity  (-Unity 로 경로 지정)" }
        if (Get-Process Unity -ErrorAction SilentlyContinue) { Write-Warning "Unity 에디터가 열려 있으면 빌드가 실패합니다. 이 프로젝트를 연 에디터는 닫으세요." }
        Write-Host "Unity 빌드 중... (처음에는 프로젝트 가져오기로 20-60분 걸릴 수 있음)"
        $log = "$export\build.log"
        $p = Start-Process $Unity -PassThru -Wait -ArgumentList @('-batchmode', '-quit', '-projectPath', "`"$root`"",
            '-executeMethod', 'DroneLab.Comparison.Editor.ComparisonTools.BuildBatch', '-logFile', "`"$log`"")
        if ($p.ExitCode -ne 0 -or -not (Select-String -Path $log -Pattern 'COMPARE_BUILD_PASS' -Quiet)) { throw "빌드 실패 (로그 $log)" }
        Write-Host "빌드 완료"
    }
    if (-not (Test-Path $exe)) { throw "빌드가 없습니다: $exe" }

    # ── 3) 평가 ──
    $common = @{ Split = $Split; Cases = $Cases; Seeds = $Seeds; Tag = $Tag; Agents = $Agents; TrajCases = $TrajCases; Env = $exe }
    & "$PSScriptRoot\evaluate.ps1" @common -OutDir "$export\main"
    if (-not $NoRelocation) { & "$PSScriptRoot\evaluate.ps1" @common -Scenarios Relocation -OutDir "$export\relocation" }

    # ── 4) 분석 ──
    if (-not $Python) {
        foreach ($c in "$PSScriptRoot\..\training\.venv\Scripts\python.exe", "$PSScriptRoot\.venv\Scripts\python.exe") { if (Test-Path $c) { $Python = $c; break } }
    }
    $pyArgs = @()
    if (-not $Python) {
        if (Get-Command py -ErrorAction SilentlyContinue) { $Python = 'py'; $pyArgs = @('-3') }
        elseif (Get-Command python -ErrorAction SilentlyContinue) { $Python = 'python' }
    }
    $env:PYTHONIOENCODING = 'utf-8'
    foreach ($part in 'main', 'relocation') {
        $dir = "$export\$part"; if (-not (Test-Path $dir)) { continue }
        $ref = "$root\Results\reference\$Split\$part"
        $a = @("$PSScriptRoot\compare_analysis.py", $dir)
        if ((Test-Path $ref) -and $Cases -eq 100) { $a += @('--ref', $ref) }
        if ($Python) { & $Python @pyArgs @a; if ($LASTEXITCODE -ne 0) { Write-Warning "분석 실패($part). CSV는 그대로 있습니다." } }
        else { Write-Warning "Python을 찾지 못해 분석을 건너뜁니다. 원래 PC에서 compare_analysis.py로 분석할 수 있습니다." }
    }

    # ── 5) 기록·압축 ──
    $info = [ordered]@{
        created = (Get-Date -Format 's'); split = $Split; cases_per_combo = $Cases; seeds = $Seeds; tag = $Tag; agents = $Agents
        relocation = (-not $NoRelocation); models_dir = $Models; model_sha256 = $hashes
        build_time = (Get-Item "$root\Builds\Comparison\DroneCompare_Data\Managed\Assembly-CSharp.dll").LastWriteTime.ToString('s'); unity = $Unity
        cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name; os = (Get-CimInstance Win32_OperatingSystem).Caption
    }
    $info | ConvertTo-Json -Depth 4 | Set-Content "$export\run_info.json" -Encoding utf8
    Copy-Item "$root\Builds\Comparison\DroneCompare_Data\StreamingAssets\compare_settings.json" $export -ErrorAction SilentlyContinue
}
finally { Stop-Transcript | Out-Null }
Compress-Archive -Path "$export\*" -DestinationPath "$export.zip" -Force
Write-Host "`n완료: $export"
Write-Host "가져갈 파일: $export.zip"
