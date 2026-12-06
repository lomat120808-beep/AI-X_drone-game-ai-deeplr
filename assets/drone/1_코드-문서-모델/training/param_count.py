"""모델 규모 기록: 학습된 각 런의 파라미터 수(정책망 / 가치망 / 합계). Adam 상태는 제외.
ML-Agents 체크포인트(runs/<phase>/<model>/<run>/DronePursuit/checkpoint.pt)에서 실제 텐서 크기를 센다.
결과: runs/<phase>/param_counts.json (모델별 값과 런별 값)
  python param_count.py --phase final"""
import argparse
import glob
import json
import os
import re

import torch

HERE = os.path.dirname(os.path.abspath(__file__))


def count_tensors(obj):
    if isinstance(obj, torch.Tensor):
        return obj.numel()
    if isinstance(obj, dict):
        return sum(count_tensors(v) for v in obj.values())
    return 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phase", default="final")
    phase_dir = os.path.join(HERE, "runs", ap.parse_args().phase)
    report = {"runs": {}, "models": {}}
    for ck in sorted(glob.glob(os.path.join(phase_dir, "*", "*_seed*", "DronePursuit", "checkpoint.pt"))):
        run = os.path.basename(os.path.dirname(os.path.dirname(ck)))
        state = torch.load(ck, map_location="cpu", weights_only=False)
        # "Policy" = 정책망(행동), "Optimizer:critic" = 가치망. 추론에는 정책망만 쓴다.
        policy = count_tensors(state.get("Policy", {}))
        critic = count_tensors(state.get("Optimizer:critic", {}))
        report["runs"][run] = {"policy": policy, "critic": critic, "total": policy + critic}
        model = re.sub(r"_seed\d+(_\d{8}-\d{6})?$", "", run)
        report["models"].setdefault(model, {"policy": policy, "critic": critic, "total": policy + critic})
    m = report["models"]
    if "lstm" in m and "ppo" in m:
        report["policy_gap_pct"] = round(100 * (m["lstm"]["policy"] - m["ppo"]["policy"]) / m["lstm"]["policy"], 1)
    print(json.dumps(report, indent=2, ensure_ascii=False))
    os.makedirs(phase_dir, exist_ok=True)
    with open(os.path.join(phase_dir, "param_counts.json"), "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2, ensure_ascii=False)


if __name__ == "__main__":
    main()
