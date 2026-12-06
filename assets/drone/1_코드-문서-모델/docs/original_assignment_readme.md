# 드론 추적 AI 4종 비교: 결과와 재현 자료

FSM, BT+GOAP, PPO+LSTM, PPO를 같은 Unity 환경에서 평가한 결과와, 학습·평가를 다시 실행하는 데 필요한 자료입니다. 설계는 저장소 최상위 README(1–8장)를 따르며, 실행하면서 바뀐 점은 `report/index.html`의 0절에 정리했습니다.

## 결과 요약 (Test, 주 시나리오 800 사례)

| AI | 처치율 | 처치 시간(성공) | 재탐지율 | 재탐지 시간 |
|---|---|---|---|---|
| FSM | 90.9% | 17.3 s | 97.8% | 4.0 s |
| BT+GOAP | 90.3% | 18.1 s | 97.4% | 4.3 s |
| PPO+LSTM (시드 5개) | 91.1 ± 7.5% | 13.8 ± 3.4 s | 93.0 ± 6.2% | 2.9 ± 0.7 s |
| PPO (시드 5개) | 86.8 ± 10.9% | 12.9 ± 2.2 s | 88.8 ± 10.5% | 2.9 ± 0.9 s |

- 학습 정책 10개 중 6개가 **건물 내부 · 고정 플레이어** 조건에서 처치율 0%(건물에 들어가지 않음). 이 조건을 빼면 두 학습 정책 모두 규칙 AI보다 높음.
- 반응형 플레이어가 건물에 있을 때 학습 정책이 규칙 AI보다 훨씬 높음(PPO+LSTM 94–97%, 규칙 AI 67–74%).
- Validation과 Test의 처치율 차이는 12개 실행 모두 1.4%p 이내.

자세한 내용은 `report/index.html`(브라우저로 열기)을 보세요. 학습 곡선은 `report/training.html`에 있습니다.

## 폴더 구조

```
assignment/
  report/
    index.html          테스트·검증·평가 결과 글 (4개 AI 비교)
    training.html       PPO와 PPO+LSTM 학습 곡선 글
  results/
    validation/         Validation 사례 평가 (12 대상 × 1,000 사례)
    test/               Test 사례 최종 평가 (2026-12-05 1회)
      main/             주 시나리오 4개 × 고정·반응형 × 100
        <AI>.csv          사례별 원자료 (처치 여부, 시간, 재탐지, 접촉, 끼임, 고도 …)
        <AI>.traj.csv     조합별 앞 3 사례의 결정 단위 궤적
        <AI>.settings.json 적용된 공통 설정
        runs_summary.csv  실행별 요약
        compare_analysis.md 요약표, 시나리오별 처치율, McNemar 짝 비교
      relocation/       평가 전용 시나리오(원거리 재은신) × 고정·반응형 × 100
      run_info.json     모델 SHA256, 빌드 시각, CPU, OS
  models/               평가에 쓴 ONNX 10개 (ppo_seed1–5, lstm_seed1–5)
  training/
    configs/ppo_drone.yaml  두 모델 공통 학습 설정 (PPO는 memory 블록만 제거)
    train_all.ps1, train.ps1, setup_python.ps1, export_run.py, param_count.py, requirements.txt
    TRAINING_PROTOCOL.md    학습·평가 설계서
    runs/final/<ppo|lstm>/<run>/
      config.yaml, run_info.json, curve.csv, checkpoints/(50만 스텝 간격), final.onnx, DronePursuit/(TensorBoard, checkpoint.pt)
    runs/summary.csv
  evaluation/
    eval_ppo.ps1        모델 복사 → Unity 빌드 → 4개 AI 평가 → 분석 → zip
    evaluate.ps1        평가만
    compare_analysis.py 분석(표준 라이브러리만)
    reference/          원래 PC의 규칙 AI Validation 결과(PC 간 재현성 확인용)
  unity/                비교 환경의 우리 코드(Assets/Game/Comparison), Unity 버전, 패키지 목록
```

## 재현 방법

### 1. 학습 (Windows, Python 3.10.x)

학습 환경 빌드(`DroneCompare.exe`)는 용량(약 145 MB) 때문에 저장소에 넣지 않았습니다. GitHub Releases에 따로 올리거나, 아래 Unity 프로젝트에서 빌드합니다. 빌드를 `Builds/Comparison/`에 두고:

```powershell
cd training
powershell -ExecutionPolicy Bypass -File .\setup_python.ps1
powershell -ExecutionPolicy Bypass -File .\train_all.ps1 -Seeds 1 -MaxSteps 100000 -Phase smoke -Parallel 2   # 연결 확인
powershell -ExecutionPolicy Bypass -File .\train_all.ps1                                                     # 본 학습
```

- 두 모델 × 시드 1–5, 시드당 300만 결정 스텝, 3개 동시 실행. i7-12700 CPU 기준 약 3–3.5시간.
- 결과는 `runs/<단계>/<모델>/<런>/`에 저장되고, 모델은 `ComparisonModels/`로 복사됩니다.

### 2. 평가 (Unity 6000.3.23f1)

학습한 모델은 Unity 빌드 안에 넣어야 실행됩니다. 평가 스크립트가 복사, 빌드, 평가, 분석을 한 번에 합니다.

```powershell
cd evaluation
powershell -ExecutionPolicy Bypass -File .\eval_ppo.ps1 -Models <ONNX 폴더>                      # Validation
powershell -ExecutionPolicy Bypass -File .\eval_ppo.ps1 -Models <ONNX 폴더> -Split Test -ConfirmTest   # Test (설정 고정 후 1회)
```

- `eval_ppo.ps1`은 원래 Unity 프로젝트의 `Training/` 폴더에서 실행하도록 만들어져 있습니다(프로젝트 루트를 상대 경로로 찾음).
- 규칙 AI 결과가 `evaluation/reference/`와 사례 단위로 100% 같으면 PC 간 물리 계산 차이가 없는 것입니다. 이번 실행은 1,000/1,000 일치했습니다.

### 3. 확인할 것

- 사례는 시드로 생성되므로 같은 빌드·같은 분할이면 같은 사례가 나옵니다.
- `results/*/run_info.json`의 모델 SHA256이 `models/`의 파일과 같은지 확인하세요.

## 저장소에 넣지 않은 것

| 항목 | 이유 |
|---|---|
| Unity 프로젝트 전체(약 410 MB, Library 제외) | 용량, 그리고 외부 에셋(Mixamo, 도시 에셋 등)의 재배포 조건. 우리 코드(`unity/Assets/Game/Comparison`)만 포함 |
| Unity 빌드(`DroneCompare.exe`, 약 145 MB) | 용량. Releases에 올리는 것을 권장 |
| Python 가상환경(`.venv`) | `setup_python.ps1`로 다시 만듦 |
| 이전 빌드(처치 4발)로 학습한 결과, 짧은 확인 실행 결과 | 비교에 쓰지 않은 결과 |
| Unity 실행 로그(`*.log`) | 용량. 콘솔 요약은 `console.log`에 남김 |

로그와 설정 파일에 있던 로컬 사용자 경로는 `%USERPROFILE%`로 바꿨습니다.

## 실행 환경

- CPU: Intel Core i7-12700, Windows 11, GPU 없이 CPU 학습
- Unity 6000.3.23f1, ML-Agents 1.1.0 (Python), torch 2.2.2+cpu, Python 3.10.11
- 평가 빌드: 2026-12-05 17:57, 학습 빌드: 2026-12-04 20:27
