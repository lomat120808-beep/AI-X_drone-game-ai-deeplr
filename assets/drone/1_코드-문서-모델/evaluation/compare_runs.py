"""재평가 결과와 보관된 결과를 사례 단위로 비교한다 (Python 표준 라이브러리만 사용).

사용: python evaluation/compare_runs.py <보관 결과 폴더> <재평가 결과 폴더> [--out report.md]
예:   python evaluation/compare_runs.py results/validation/main reeval/Validation/main

각 에이전트 CSV(BTGOAP.csv, FSM.csv, LSTM_lstm_seed1.csv ...)에 대해
  - 사례 단위 완전 일치: success, kill_time, hits, decisions 가 같고 path_length 차이가 0.01 m 이하인 사례 수
  - 처치 성공 일치: success 값이 같은 사례 수
  - 처치율(보관 / 재평가)
를 표로 출력한다.
"""
import argparse
import csv
import sys
from pathlib import Path

KEY = ("scenario", "mode", "case_index")
EXACT = ("success", "kill_time", "hits", "decisions", "path_length")
# 이동 거리 같은 실수는 빌드·CPU에 따라 마지막 자리(1e-4)가 달라질 수 있어 허용오차를 둔다.
TOL = {"path_length": 0.01}


def same(a, b, col):
    if col in TOL:
        try:
            return abs(float(a) - float(b)) <= TOL[col]
        except ValueError:
            return a == b
    return a == b


def load(path):
    with open(path, encoding="utf-8-sig", newline="") as f:
        return {tuple(r[k] for k in KEY): r for r in csv.DictReader(f)}


def agent_files(folder):
    return sorted(p.name for p in Path(folder).glob("*.csv")
                  if ".traj." not in p.name and p.name != "runs_summary.csv")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("archived")
    ap.add_argument("rerun")
    ap.add_argument("--out")
    a = ap.parse_args()

    lines = ["| 대상 | 사례 수 | 사례 완전 일치 | 성공 여부 일치 | 처치율 보관 | 처치율 재평가 |",
             "|---|---:|---:|---:|---:|---:|"]
    total = exact_total = succ_total = 0
    for name in agent_files(a.archived):
        new_path = Path(a.rerun) / name
        if not new_path.exists():
            lines.append(f"| {name[:-4]} | - | 재평가 결과 없음 | | | |")
            continue
        old, new = load(Path(a.archived) / name), load(new_path)
        keys = sorted(set(old) & set(new))
        exact = sum(all(same(old[k][c], new[k][c], c) for c in EXACT) for k in keys)
        same_succ = sum(old[k]["success"] == new[k]["success"] for k in keys)
        r_old = sum(old[k]["success"] == "1" for k in keys) / len(keys)
        r_new = sum(new[k]["success"] == "1" for k in keys) / len(keys)
        missing = len(set(old) ^ set(new))
        note = f" (불일치 키 {missing})" if missing else ""
        lines.append(f"| {name[:-4]}{note} | {len(keys)} | {exact} ({exact/len(keys):.1%}) | "
                     f"{same_succ} ({same_succ/len(keys):.1%}) | {r_old:.1%} | {r_new:.1%} |")
        total += len(keys); exact_total += exact; succ_total += same_succ
    if total:
        lines.append(f"| **합계** | {total} | {exact_total} ({exact_total/total:.1%}) | "
                     f"{succ_total} ({succ_total/total:.1%}) | | |")
    text = "\n".join(lines)
    print(text)
    if a.out:
        Path(a.out).write_text(text + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
