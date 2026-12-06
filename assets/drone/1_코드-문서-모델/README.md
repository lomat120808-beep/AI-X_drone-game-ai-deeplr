# 드론 추적 AI 실험 재현 자료

FSM, BT+GOAP, PPO(MLP), PPO+LSTM을 비교한 코드·학습 설정·모델·평가 결과입니다.
학습 모델별 시드 1–5, 목표 학습량 300만 결정 스텝입니다. Test는 주 시나리오 800사례와
원거리 재은신 200사례를 각각 12개 대상에 적용했습니다. Validation도 별도 제공됩니다.

## 폴더

| 경로 | 내용 |
|---|---|
| models/ | 실제 평가에 사용한 ONNX 10개 |
| results/ | Validation/Test 원자료, 일부 궤적, 설정, 분석 결과 |
| artifacts/training/ | 실제 실행 설정, 학습 곡선, 파라미터 수와 실행 요약 |
| training/ | 학습·환경 설치·내보내기 스크립트, 공통 YAML |
| evaluation/ | 평가 및 원자료 재분석 스크립트 |
| unity/ | assignment에 보관된 비교 환경 소스 스냅샷 |
| source-dependencies/ | 원 프로젝트에서 추가 확보한 이동·센서·사격 코드 및 설정 |
| report/ | 결과와 학습 곡선 HTML 보고서 |
| docs/ | 재현 범위, 원문 문서, 파일 출처 |

## 1. 기존 평가 데이터 재분석 (Unity 불필요)

Python 3 표준 라이브러리만 필요합니다. 원자료를 유지하기 위해 복사본에서 분석합니다.
저장소 루트에서 PowerShell로:

```powershell
New-Item -ItemType Directory -Force reanalysis | Out-Null
Copy-Item results/test/main reanalysis/main -Recurse
python evaluation/compare_analysis.py reanalysis/main
Copy-Item results/test/relocation reanalysis/relocation -Recurse
python evaluation/compare_analysis.py reanalysis/relocation
```

`report/index.html`과 `report/training.html`은 브라우저에서 열어 볼 수 있습니다.
논문/블로그 수치의 근거는 results/의 CSV입니다. 제공된 보고서·원문 문서에는 과거 계획과
해석이 포함되어 있으므로 실행 사실은 설정과 로그를 기준으로 확인하세요.

## 2. 평가 재실행 (Unity 불필요, Windows)

Releases의 `drone-eval-windows.zip`을 저장소 루트에 풀면 `Builds/Comparison/DroneCompare.exe`가 생깁니다.
이 빌드에는 `models/`의 ONNX 10개가 들어 있으며, 실행하면 보관된 Validation·Test 결과
24,000 에피소드가 사례 단위로 그대로 나옵니다(2026-12-06 확인, docs/reeval/).

```powershell
powershell -ExecutionPolicy Bypass -File evaluation/evaluate.ps1 -Split Validation -OutDir reeval/Validation/main
powershell -ExecutionPolicy Bypass -File evaluation/evaluate.ps1 -Split Validation -Scenarios Relocation -OutDir reeval/Validation/relocation
python evaluation/compare_runs.py results/validation/main reeval/Validation/main
```

**사례 단위로 같은 결과를 얻으려면 `-Scenarios`, `-Arenas`(4), `-Cases`(100)를 기본값으로 두세요.**
여러 아레나가 사례를 나눠 실행하므로, 시나리오 일부만 돌리면 처치율은 비슷해도 사례별 결과가 달라집니다.
`-Agents PPO -Seeds 1`처럼 평가 대상만 고르는 것은 괜찮습니다.

`-Split Test`로 바꾸면 Test 결과를 재현합니다. 분할 하나(12개 대상 × 1,000사례)에 i7-12700 기준 약 18분 걸립니다.
학습 빌드나 중간 빌드로 평가하면 규칙 AI 결과가 달라집니다. 반드시 평가 빌드를 쓰세요.

## 3. 재학습 (Windows, Python 3.10.1–3.10.12)

`drone-training-windows.zip`의 빌드 해시는 학습 실행 10개의 `build_sha256`(`71056ff7…`)과 일치합니다
(docs/build_identity.json). 이 패키징 과정에서 재학습 자체는 다시 실행하지 않았습니다.

`drone-training-windows.zip`을 저장소 루트에 풀어 `Builds/Comparison/DroneCompare.exe`가 생기도록 합니다.
평가 빌드와 경로가 같으므로 둘 중 하나만 풀어 두세요. EXE 하나만 옮기면 실행되지 않습니다.

```powershell
cd training
powershell -ExecutionPolicy Bypass -File .\setup_python.ps1
powershell -ExecutionPolicy Bypass -File .\train_all.ps1 -Seeds 1 -MaxSteps 100000 -Phase smoke -Parallel 2
powershell -ExecutionPolicy Bypass -File .\train_all.ps1 -MaxSteps 3000000
```

실제 사용 환경: Unity 6000.3.23f1, ML-Agents Python 1.1.0, PyTorch 2.2.2+cpu,
Python 3.10.11, Windows 11, Intel Core i7-12700. 새 학습 결과는 training/runs/ 및
ComparisonModels/에 저장되며, 제공된 최종 모델 models/와 분리됩니다.
서로 다른 실행 환경에서 재학습한 정책이 동일한 수치가 된다고 보장하지 않습니다.

## 4. Unity 프로젝트에서 평가 빌드 다시 만들기

저장소의 `unity/`는 일부 소스 스냅샷이라 단독으로 빌드되지 않습니다. 빌드할 수 있는 전체 Unity 프로젝트는
외부 에셋(UrbanDistrict 프리팹, CesiumDrone 등)이 포함되어 있어 이 저장소와 Releases에 넣지 않았습니다.
평가 재현에는 2절의 `drone-eval-windows.zip`을 쓰세요.

전체 프로젝트를 가지고 있다면 Unity 6000.3.23f1에서 아래 명령으로 모델을 Resources에 복사하고
빌드·평가·분석까지 실행합니다. `<프로젝트 경로>`에는 Unity 프로젝트 폴더를 넣습니다.

```powershell
powershell -ExecutionPolicy Bypass -File evaluation/eval_ppo.ps1 -Project '<프로젝트 경로>' -Models '.\models' -Split Validation
# 과거 Test 결과의 실행 재현용 (새 모델의 독립적인 최종 평가로 사용하지 않음)
powershell -ExecutionPolicy Bypass -File evaluation/eval_ppo.ps1 -Project '<프로젝트 경로>' -Models '.\models' -Split Test -ConfirmTest
```

빌드 결과는 `<프로젝트 경로>/Builds/Comparison/`, 평가 결과는 `<프로젝트 경로>/Results/export/<분할>_<시각>/`에 생깁니다.
2026-12-06에 원래 프로젝트로 이 과정을 다시 실행해 만든 빌드가 `drone-eval-windows.zip`입니다.

원본 평가 모델 SHA256은 results/test/run_info.json에 기록되어 있습니다.
`python tools/verify_package.py`로 파일 해시, 모델 일치와 평가 사례 수를 점검합니다.
GitHub Actions는 포함하지 않았으며 외부 업로드도 수행하지 않았습니다.

## Releases 첨부 파일

- drone-eval-windows.zip: 최종 모델 10개를 넣어 다시 빌드한 평가 빌드. 보관 결과를 그대로 재현.
- drone-training-windows.zip: 학습용 실행 환경. 학습 기록의 빌드 해시와 일치.
- drone-training-checkpoints.zip: 중간/최종 체크포인트, TensorBoard 및 학습 기록.

Releases 파일은 저장소 Git 이력에 직접 넣지 않습니다. ZIP은 저장소 루트에 풀도록 구성했습니다.
재현 범위는 docs/REPRODUCIBILITY.md를 참고하세요.

## 권리 및 출처

이 저장소의 코드와 자료는 MIT 라이선스(LICENSE)를 따릅니다.
외부 Unity 에셋 원본은 포함하지 않았습니다. Releases의 실행 빌드에 포함된 외부 구성요소는
MIT 적용 대상이 아니며, 각 고지는 빌드에 동봉된 파일을 따릅니다.
