"""학습이 끝난 런 폴더 하나를 정리한다(train.ps1 이 자동 호출).

runs/<phase>/<model>/<run_id>/
  run_info.json   소요 시간, 초당 스텝, CPU, 설정·빌드 해시, 파라미터 수, 마지막 보상
  curve.csv       TensorBoard 스칼라 전체(step 기준 표)
  checkpoints/    DronePursuit-<step>.pt / .onnx (500k 간격)
  final.onnx      마지막 모델
그리고 runs/summary.csv 를 모든 run_info.json 으로부터 다시 만든다.
"""
import argparse
import csv
import glob
import hashlib
import json
import os
import platform
import shutil
from datetime import datetime

HERE = os.path.dirname(os.path.abspath(__file__))
RUNS = os.path.join(HERE, "runs")
BEHAVIOR = "DronePursuit"


def sha256(path, limit=None):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        h.update(f.read() if limit is None else f.read(limit))
    return h.hexdigest()


def build_hash(env_exe):
    """빌드 식별용: exe와 Data 폴더의 주요 에셋 파일 해시를 합친다."""
    h = hashlib.sha256()
    data_dir = os.path.splitext(env_exe)[0] + "_Data"
    files = [env_exe] + sorted(glob.glob(os.path.join(data_dir, "*")))
    for p in files:
        if os.path.isfile(p):
            h.update(os.path.basename(p).encode())
            h.update(sha256(p).encode())
    return h.hexdigest()


def export_curve(run_dir):
    from tensorboard.backend.event_processing.event_accumulator import EventAccumulator

    rows, tags = {}, []
    for ev in sorted(glob.glob(os.path.join(run_dir, "**", "events.out.tfevents.*"), recursive=True)):
        acc = EventAccumulator(ev, size_guidance={"scalars": 0})
        acc.Reload()
        for tag in acc.Tags().get("scalars", []):
            if tag not in tags:
                tags.append(tag)
            for e in acc.Scalars(tag):
                rows.setdefault(e.step, {})[tag] = e.value
    with open(os.path.join(run_dir, "curve.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["step"] + tags)
        for step in sorted(rows):
            w.writerow([step] + [rows[step].get(t, "") for t in tags])
    last = rows[max(rows)] if rows else {}
    return last


def count_params(run_dir):
    ck = os.path.join(run_dir, BEHAVIOR, "checkpoint.pt")
    if not os.path.exists(ck):
        return None
    import torch

    def count(obj):
        if isinstance(obj, torch.Tensor):
            return obj.numel()
        if isinstance(obj, dict):
            return sum(count(v) for v in obj.values())
        return 0

    state = torch.load(ck, map_location="cpu", weights_only=False)
    policy, critic = count(state.get("Policy", {})), count(state.get("Optimizer:critic", {}))
    return {"policy": policy, "critic": critic, "total": policy + critic}


def organize_checkpoints(run_dir):
    src = os.path.join(run_dir, BEHAVIOR)
    dst = os.path.join(run_dir, "checkpoints")
    os.makedirs(dst, exist_ok=True)
    moved = []
    for p in sorted(glob.glob(os.path.join(src, f"{BEHAVIOR}-*.*"))):
        if p.endswith((".pt", ".onnx")):
            shutil.move(p, os.path.join(dst, os.path.basename(p)))
            moved.append(os.path.basename(p))
    final = os.path.join(run_dir, f"{BEHAVIOR}.onnx")
    if os.path.exists(final):
        shutil.copy2(final, os.path.join(run_dir, "final.onnx"))
    return moved


def rebuild_summary():
    cols = ["phase", "model", "tag", "seed", "run_id", "max_steps", "wall_minutes", "steps_per_sec",
            "final_cumulative_reward", "final_episode_length", "policy_params", "start", "path"]
    infos = []
    for p in glob.glob(os.path.join(RUNS, "*", "*", "*", "run_info.json")):
        with open(p, encoding="utf-8") as f:
            infos.append(json.load(f))
    infos.sort(key=lambda i: (i["phase"], i["model"], i.get("tag", ""), i["seed"], i["start"]))
    tmp = os.path.join(RUNS, "summary.csv.tmp")
    with open(tmp, "w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(cols)
        for i in infos:
            w.writerow([i["phase"], i["model"], i.get("tag", ""), i["seed"], i["run_id"], i.get("max_steps"),
                        i["wall_minutes"], i.get("steps_per_sec"), i.get("final_cumulative_reward"),
                        i.get("final_episode_length"), (i.get("params") or {}).get("policy"), i["start"], i["path"]])
    os.replace(tmp, os.path.join(RUNS, "summary.csv"))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("run_dir")
    ap.add_argument("--model", required=True)
    ap.add_argument("--seed", type=int, required=True)
    ap.add_argument("--phase", required=True)
    ap.add_argument("--tag", default="")
    ap.add_argument("--start", required=True)
    ap.add_argument("--end", required=True)
    ap.add_argument("--cpu", default="")
    ap.add_argument("--arenas", type=int, default=0)
    ap.add_argument("--env", default="")
    ap.add_argument("--base-config", default=os.path.join("configs", "ppo_drone.yaml"))
    a = ap.parse_args()

    run_dir = os.path.abspath(a.run_dir)
    cfg_path = os.path.join(run_dir, "config.yaml")
    import yaml

    with open(cfg_path, encoding="utf-8") as f:
        cfg = yaml.safe_load(f)
    max_steps = cfg["behaviors"][BEHAVIOR]["max_steps"]

    start, end = datetime.fromisoformat(a.start[:26]), datetime.fromisoformat(a.end[:26])
    wall = (end - start).total_seconds()
    last = export_curve(run_dir)
    checkpoints = organize_checkpoints(run_dir)

    info = {
        "run_id": os.path.basename(run_dir),
        "phase": a.phase,
        "model": a.model,
        "tag": a.tag,
        "seed": a.seed,
        "max_steps": max_steps,
        "arenas": a.arenas,
        "start": a.start,
        "end": a.end,
        "wall_seconds": round(wall, 1),
        "wall_minutes": round(wall / 60, 1),
        "steps_per_sec": round(max_steps / wall, 1) if wall > 0 else None,
        "final_cumulative_reward": last.get("Environment/Cumulative Reward"),
        "final_episode_length": last.get("Environment/Episode Length"),
        "params": count_params(run_dir),
        "checkpoints": checkpoints,
        "config_sha256": sha256(cfg_path),
        "base_config": a.base_config.replace("\\", "/"),
        "base_config_sha256": sha256(os.path.join(HERE, a.base_config)),
        "build_sha256": build_hash(a.env) if a.env and os.path.exists(a.env) else None,
        "hardware": {"cpu": a.cpu, "os": platform.platform(), "python": platform.python_version()},
        "path": os.path.relpath(run_dir, HERE),
    }
    try:
        import mlagents.trainers, torch
        info["versions"] = {"mlagents": mlagents.trainers.__version__, "torch": torch.__version__}
    except Exception:
        pass
    with open(os.path.join(run_dir, "run_info.json"), "w", encoding="utf-8") as f:
        json.dump(info, f, indent=2, ensure_ascii=False)
    rebuild_summary()
    print(json.dumps({k: info[k] for k in ("run_id", "wall_minutes", "steps_per_sec", "final_cumulative_reward")},
                     ensure_ascii=False))


if __name__ == "__main__":
    main()
