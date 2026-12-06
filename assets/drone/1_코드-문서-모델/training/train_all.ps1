# PPO와 PPO+LSTM을 같은 시드 목록·같은 설정으로 학습한다. 최대 -Parallel 개를 동시에 실행.
#  .\train_all.ps1                                    # 시드 1~5, 두 모델 모두, 동시 3개 (runs\final)
#  .\train_all.ps1 -Seeds 1 -MaxSteps 20000 -Phase smoke   # 연결 확인용 짧은 실행
#  .\train_all.ps1 -TuneGamma                         # 조정 단계: gamma 0.99/0.995/0.998 × 두 모델 × 시드 1 × 2M 스텝
# 각 작업의 콘솔 출력: runs\<Phase>\_logs\<작업>.log
param(
    [string[]]$Seeds = @('1', '2', '3', '4', '5'),   # powershell -File 로 부르면 "1,2"가 문자열 하나로 들어오므로 아래에서 나눈다
    [int]$Arenas = 8,
    [int]$MaxSteps = 0,
    [int]$Parallel = 3,
    [ValidateSet('smoke', 'tune_gamma', 'final', 'indoor')][string]$Phase = 'final',
    [string]$Config = 'configs\ppo_drone.yaml',   # 실내 진입 개선 학습: -Config configs\ppo_drone_indoor.yaml -Tag indoor -Phase indoor
    [string]$Tag = '',
    [switch]$TuneGamma
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if ($TuneGamma) { $Phase = 'tune_gamma' }
$Seeds = @(($Seeds -join ',') -split '[,\s]+' | Where-Object { $_ } | ForEach-Object { [int]$_ })

# 학습 중 절전 모드 방지(이 스크립트가 실행되는 동안만)
Add-Type -Namespace Win32 -Name Power -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint esFlags);'
[void][Win32.Power]::SetThreadExecutionState([uint32]'0x80000001')   # ES_CONTINUOUS | ES_SYSTEM_REQUIRED

# 작업 목록. 같은 시드의 PPO와 LSTM이 비슷한 시점에 끝나도록 번갈아 배치한다.
$jobs = @()
if ($TuneGamma) {
    $steps = if ($MaxSteps -gt 0) { $MaxSteps } else { 2000000 }
    foreach ($g in 0.99, 0.995, 0.998) {
        $tag = 'g' + ($g.ToString([Globalization.CultureInfo]::InvariantCulture) -replace '^0\.', '')
        foreach ($m in 'PPO', 'LSTM') {
            $jobs += @{ Name = "$($m.ToLower())-$tag`_seed1"; Args = @('-Model', $m, '-Seeds', '1', '-MaxSteps', "$steps", '-Gamma', $g.ToString([Globalization.CultureInfo]::InvariantCulture), '-Tag', $tag) }
        }
    }
} else {
    foreach ($s in $Seeds) {
        foreach ($m in 'PPO', 'LSTM') {
            $a = @('-Model', $m, '-Seeds', "$s")
            if ($MaxSteps -gt 0) { $a += @('-MaxSteps', "$MaxSteps") }
            if ($Tag) { $a += @('-Tag', $Tag) }
            $jobs += @{ Name = "$($m.ToLower())$(if ($Tag) { '-' + $Tag })_seed$s"; Args = $a }
        }
    }
}

$logDir = "runs\$Phase\_logs"
New-Item -ItemType Directory -Force $logDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$queue = [Collections.Queue]::new()
$i = 0
foreach ($j in $jobs) { $j.Port = 5005 + 20 * $i; $i++; $queue.Enqueue($j) }
$running = @()
$failed = @()
$t0 = Get-Date
Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 작업 $($jobs.Count)개, 동시 $Parallel 개, 단계 $Phase"

while ($queue.Count -gt 0 -or $running.Count -gt 0) {
    while ($queue.Count -gt 0 -and $running.Count -lt $Parallel) {
        $j = $queue.Dequeue()
        $log = "$logDir\$($j.Name)_$stamp.log"
        $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSScriptRoot\train.ps1`"") + $j.Args +
                   @('-Arenas', "$Arenas", '-Phase', $Phase, '-Port', "$($j.Port)", '-Config', $Config)
        $proc = Start-Process powershell.exe -ArgumentList $argList -RedirectStandardOutput $log -RedirectStandardError "$log.err" -WindowStyle Hidden -PassThru
        $null = $proc.Handle   # 핸들을 잡아 두어야 종료 후 ExitCode를 읽을 수 있다
        $running += @{ Job = $j; Proc = $proc; Log = $log; Start = Get-Date }
        Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 시작 $($j.Name) (port $($j.Port)) → $log"
        Start-Sleep -Seconds 20   # Unity 동시 기동 충돌 방지
    }
    Start-Sleep -Seconds 30
    $still = @()
    foreach ($r in $running) {
        if ($r.Proc.HasExited) {
            $mins = [math]::Round(((Get-Date) - $r.Start).TotalMinutes, 1)
            if ($r.Proc.ExitCode -eq 0) { Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 완료 $($r.Job.Name) ($mins 분)" }
            else { Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 실패 $($r.Job.Name) (코드 $($r.Proc.ExitCode)) — $($r.Log).err 확인"; $failed += $r.Job.Name }
        } else { $still += $r }
    }
    $running = $still
}

& "$PSScriptRoot\.venv\Scripts\python.exe" param_count.py --phase $Phase
[void][Win32.Power]::SetThreadExecutionState([uint32]'0x80000000')
Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 전체 끝 ($([math]::Round(((Get-Date) - $t0).TotalHours, 2)) 시간). 요약: runs\summary.csv"
if ($failed.Count) { Write-Host "실패한 작업: $($failed -join ', ')"; exit 1 }
if ($Phase -eq 'tune_gamma') { Write-Host "ComparisonModels\*-g*_seed1.onnx 를 Validation 사례로 평가해 두 모델에 같은 gamma를 고르고 configs\ppo_drone.yaml에 고정하세요." }
