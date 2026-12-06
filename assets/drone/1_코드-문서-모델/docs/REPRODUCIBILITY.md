# 재현 범위 (2026-12-06 확인)

| 단계 | 필요한 것 | 상태 |
|---|---|---|
| 1. 결과 재분석 | Python 3 표준 라이브러리 | 보관 CSV로 블로그 수치 재계산 확인 |
| 2. 평가 재실행 (네 AI, 모델 10개) | Releases `drone-eval-windows.zip` | **24,000/24,000 에피소드가 보관 결과와 사례 단위로 일치** |
| 3. 평가 빌드 재생성 | 전체 Unity 프로젝트(외부 에셋 포함, 미배포) + Unity 6000.3.23f1 | 원래 프로젝트에서 다시 빌드한 것이 2번의 ZIP |
| 4. 재학습 | Releases `drone-training-windows.zip`, Python 3.10 | 빌드는 학습 기록과 동일(해시 일치). 재학습 자체는 다시 실행하지 않음 |

## 1. 빌드 동일성
`training/export_run.py`의 `build_hash()` 규칙으로 계산했습니다.

- 학습 빌드(`drone-training-windows.zip`): `71056ff7c80f1be9a04e013f24c117f282f27b572bc2ac60ef94e1c9bca557bc`
- 학습 실행 10개의 `run_info.json` 기록: 모두 `71056ff7…7bc` → **일치**
- 이전 문서에 적힌 `17f2ea88…acc`(불일치)는 잘못 기재된 값입니다. 같은 규칙으로 다시 계산하면 일치합니다.

## 2. 평가 재실행 결과
원래 Unity 프로젝트의 복사본에 모델 10개를 넣어 다시 빌드한 뒤(이 빌드가 `drone-eval-windows.zip`) `evaluation/evaluate.ps1`로 Validation·Test 전체를 실행하고,
`evaluation/compare_runs.py`로 보관 결과와 비교했습니다. 실행 정보와 비교표는 `docs/reeval/`에 있습니다.

| 분할 | 주 시나리오 (800 × 12) | 원거리 재은신 (200 × 12) |
|---|---|---|
| Validation | 9,600 / 9,600 일치 | 2,400 / 2,400 일치 |
| Test | 9,600 / 9,600 일치 | 2,400 / 2,400 일치 |

일치 기준: `success`, `kill_time`, `hits`, `decisions`가 같고 `path_length` 차이가 0.01 m 이하.
(`path_length`는 마지막 자리 1e-4가 다른 사례가 있습니다. 그 외 값은 모두 같습니다.)
같은 빌드는 결정적이어서, 같은 명령을 다시 실행하면 같은 CSV가 나옵니다.

사례 단위 일치에는 실행 구성이 같아야 합니다. `-Scenarios`(주 시나리오 4개 또는 Relocation), `-Arenas 4`,
`-Cases 100`을 기본값으로 두세요. 시나리오 하나만 골라 실행하면(예: BuildingInterior만) 여러 아레나가 사례를
나눠 받는 구성이 달라져 처치율은 비슷해도 사례별 결과가 달라졌습니다(PPO 시드 1: 사례 일치 45%).
평가 대상을 고르는 `-Agents`, `-Seeds`는 결과에 영향이 없었습니다(Release ZIP으로 PPO 시드 1만 실행 → 800/800 일치).

주의: 학습 빌드(12-04 20:27)나 그 뒤의 중간 빌드로 규칙 AI를 평가하면 보관 결과와 일부 사례만 일치합니다.
규칙 AI 코드가 학습 이후 수정되었기 때문입니다. 평가는 반드시 평가 빌드로 실행하세요.

## 3. 소스 구성
- 빌드 가능한 전체 Unity 프로젝트는 외부 에셋(UrbanDistrict 프리팹, CesiumDrone 등)이 포함되어 있어 배포하지 않습니다.
  평가 재현은 그 프로젝트로 만든 `drone-eval-windows.zip`으로 합니다.
- 저장소의 `unity/`는 평가 **이후**(2026-12-05 19:51~20:08) 실내 진입 보상 형성 실험 코드가 추가된 스냅샷입니다.
  추가 파라미터 기본값이 0이라 평가 동작에는 영향이 없지만, 실험 당시 소스와 완전히 같지는 않습니다.
- `source-dependencies/`는 검토용 일부 코드이며 단독 컴파일되지 않습니다.

## 4. 아직 다시 실행하지 않은 것
- 300만 스텝 × 10회 재학습. 같은 빌드·설정이라도 ML-Agents/PyTorch 실행 환경에 따라 정책이 동일하게 나온다고 보장하지 않습니다.
  재학습은 "같은 수치"가 아니라 "시드별 성능 분포가 비슷한지"로 확인하세요.
- `DroneTraining/README.md`의 "5M 스텝" 표기는 과거 계획입니다. 실제 실행은 3,000,000 스텝입니다(`run_info.json`의 `max_steps`).

## 패키징 변경 사항
- 모델과 사례별 결과는 그대로 복사했습니다.
- `evaluation/eval_ppo.ps1`에 `-Project` 인자를 추가하고 모델 기본 경로를 `../models`로 변경했습니다.
- `evaluate.ps1`의 기본 분할은 실수로 Test를 쓰지 않도록 Validation입니다.
- `evaluation/compare_runs.py`(사례 단위 비교)와 `docs/reeval/`(2026-12-06 재평가 기록)을 추가했습니다.
