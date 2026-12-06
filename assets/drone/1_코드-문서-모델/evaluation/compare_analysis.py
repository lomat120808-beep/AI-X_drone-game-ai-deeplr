"""네 AI(FSM, BT+GOAP, PPO+LSTM, PPO) 비교 분석 — 표준 라이브러리만 사용.
입력: evaluate.ps1 결과 폴더의 *.csv (FSM.csv, BTGOAP.csv, LSTM_lstm_seed<n>.csv, PPO_ppo_seed<n>.csv)
출력: <dir>/compare_analysis.md, <dir>/runs_summary.csv
 - 실행(run)별 요약: 처치율 [Wilson 95% CI], 처치 시간, KM 중앙, 상실·재탐지, 끼임, 접촉, 시야 비율
 - PPO 계열: 시드 평균 ± 표준편차(최고 시드만 고르지 않음)
 - 같은 사례 짝 비교: 시드별 McNemar(PPO vs FSM, PPO vs BT+GOAP, LSTM vs PPO 같은 시드), Holm 보정
 - --ref <dir>: 이 PC와 원래 PC의 규칙 AI 결과가 사례별로 같은지(재현성) 확인
사용: python compare_analysis.py <eval_dir> [--ref <reference_dir>]
"""
import csv, glob, math, os, statistics as st, sys
from collections import defaultdict

args = sys.argv[1:]
if not args: sys.exit(__doc__)
D = args[0]; REF = args[args.index("--ref") + 1] if "--ref" in args else None
ORDER = ["FSM", "BTGOAP", "PPO+LSTM", "PPO"]
SCEN = ["ContainerHide", "BuildingInterior", "BuildingInOut", "BetweenBuildings", "Relocation"]


def load(path):
    with open(path, encoding="utf-8") as f: rows = list(csv.DictReader(f))
    for r in rows:
        r["success"] = int(r["success"]); r["episode_time"] = float(r["episode_time"])
        r["kill_time"] = float(r["kill_time"]) if r["kill_time"] else None
        for k in ("loss_events", "reacquired", "stuck_events", "player_flees"): r[k] = int(r[k])
        for k in ("visible_ratio", "contact_time"): r[k] = float(r[k])
        r["key"] = (r["scenario"], r["mode"], int(r["case_index"]))
    return rows


def wilson(k, n, z=1.96):
    if n == 0: return float("nan"), float("nan")
    p = k / n; d = 1 + z * z / n; c = (p + z * z / (2 * n)) / d
    h = z * math.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / d
    return c - h, c + h


def km_median(rows):
    pts = sorted((r["kill_time"] if r["success"] else 60.0, r["success"]) for r in rows)
    n = len(pts); s = 1.0; i = 0
    while i < n:
        t = pts[i][0]; same = [x for x in pts[i:] if x[0] == t]; d = sum(x[1] for x in same)
        if d: s *= 1 - d / (n - i)
        if s <= .5: return t
        i += len(same)
    return None


def mcnemar(b, c):
    n = b + c
    if n == 0: return 1.0
    return min(1.0, 2 * sum(math.comb(n, i) for i in range(min(b, c) + 1)) / 2 ** n)


def holm(ps):
    order = sorted(range(len(ps)), key=lambda i: ps[i]); adj = [0.0] * len(ps); run = 0.0
    for rank, i in enumerate(order):
        run = max(run, min(1.0, (len(ps) - rank) * ps[i])); adj[i] = run
    return adj


def summ(rows):
    n = len(rows); k = sum(r["success"] for r in rows); lo, hi = wilson(k, n)
    kt = [r["kill_time"] for r in rows if r["success"]]
    loss = sum(r["loss_events"] for r in rows); rq = sum(r["reacquired"] for r in rows)
    rts = [float(r["reacquire_time_mean"]) for r in rows if r["reacquire_time_mean"]]
    return dict(n=n, kill=k / n if n else float("nan"), lo=lo, hi=hi, kt=st.mean(kt) if kt else float("nan"),
                km=km_median(rows), loss=loss / n, reacq=rq / loss if loss else float("nan"),
                rt=st.mean(rts) if rts else float("nan"), stuck=st.mean(r["stuck_events"] for r in rows),
                contact=st.mean(r["contact_time"] for r in rows), vis=st.mean(r["visible_ratio"] for r in rows),
                flee=st.mean(r["player_flees"] for r in rows))


def f(x, p=3):
    if x is None or (isinstance(x, float) and math.isnan(x)): return "-"
    return f"{x:.{p}f}" if isinstance(x, float) else str(x)


def ms(vals, p=3):
    vals = [v for v in vals if v is not None and not (isinstance(v, float) and math.isnan(v))]
    if not vals: return "-"
    return f"{st.mean(vals):.{p}f} ± {st.stdev(vals):.{p}f}" if len(vals) > 1 else f"{vals[0]:.{p}f}"


# ── 불러오기: run = (agent, seed) ──
runs = {}
for p in sorted(glob.glob(os.path.join(D, "*.csv"))):
    if p.endswith(".traj.csv") or os.path.basename(p) in ("runs_summary.csv",): continue
    rows = load(p)
    if not rows: continue
    a, s = rows[0]["agent"], rows[0]["train_seed"]
    runs[(a, s)] = {r["key"]: r for r in rows}
if not runs: sys.exit(f"{D}: 평가 CSV가 없습니다")
keysets = [set(v) for v in runs.values()]; keys = sorted(set.intersection(*keysets))
if any(len(k) != len(keys) for k in keysets): print("경고: 실행마다 사례 집합이 다릅니다. 공통 사례만 비교합니다.")
agents = [a for a in ORDER if any(r[0] == a for r in runs)] + sorted({r[0] for r in runs} - set(ORDER))
seeds = lambda a: sorted((s for (x, s) in runs if x == a), key=lambda s: (len(s), s))
scen = [s for s in SCEN if any(k[0] == s for k in keys)] + sorted({k[0] for k in keys} - set(SCEN))

out = []; P = out.append
split = next(iter(next(iter(runs.values())).values()))["split"]
P(f"# 네 AI 비교 ({split}, 사례 {len(keys)}개, 시나리오: {', '.join(scen)})\n")
P("PPO 계열은 학습 시드별로 평가하고 시드 평균 ± 표준편차로 요약한다. 처치 시간 평균은 성공 사례만, KM 중앙은 시간 초과를 60초 중도 절단으로 둔 값.\n")

# 1. AI별 요약
P("## 1. AI별 요약\n")
P("| AI | 시드 수 | 처치율 | 처치 시간(성공) | KM 중앙 | 상실/에피소드 | 재탐지율 | 재탐지 시간 | 끼임/에피소드 | 접촉 s | 시야 비율 |")
P("|---|---|---|---|---|---|---|---|---|---|---|")
S = {r: summ([runs[r][k] for k in keys]) for r in runs}
for a in agents:
    ss = [S[(a, s)] for s in seeds(a)]
    if len(ss) == 1:
        x = ss[0]; kill = f"{x['kill']:.3f} [{x['lo']:.3f}, {x['hi']:.3f}]"
    else: kill = ms([x["kill"] for x in ss])
    P(f"| {a} | {len(ss)} | {kill} | {ms([x['kt'] for x in ss], 1)} | {ms([x['km'] for x in ss], 1)} | {ms([x['loss'] for x in ss], 2)} | "
      f"{ms([x['reacq'] for x in ss])} | {ms([x['rt'] for x in ss], 2)} | {ms([x['stuck'] for x in ss], 2)} | {ms([x['contact'] for x in ss], 2)} | {ms([x['vis'] for x in ss])} |")

# 2. 시드별
P("\n## 2. 실행(시드)별\n")
P("| AI | 시드 | 처치율 [95% CI] | 처치 시간 | KM 중앙 | 재탐지율 | 재탐지 시간 | 끼임 | 접촉 s |")
P("|---|---|---|---|---|---|---|---|---|")
with open(os.path.join(D, "runs_summary.csv"), "w", newline="", encoding="utf-8") as fh:
    w = csv.writer(fh); w.writerow(["agent", "train_seed", "n", "kill_rate", "ci_lo", "ci_hi", "kill_time_mean", "km_median", "loss_per_ep", "reacquire_rate", "reacquire_time", "stuck_per_ep", "contact_time", "visible_ratio", "player_flees"])
    for a in agents:
        for s in seeds(a):
            x = S[(a, s)]
            P(f"| {a} | {s} | {x['kill']:.3f} [{x['lo']:.3f}, {x['hi']:.3f}] | {f(x['kt'], 1)} | {f(x['km'], 1)} | {f(x['reacq'])} | {f(x['rt'], 2)} | {x['stuck']:.2f} | {x['contact']:.2f} |")
            w.writerow([a, s, x["n"], *(round(v, 4) if isinstance(v, float) else v for v in (x["kill"], x["lo"], x["hi"], x["kt"], x["km"], x["loss"], x["reacq"], x["rt"], x["stuck"], x["contact"], x["vis"], x["flee"]))])

# 3. 시나리오 × 행동 처치율
P("\n## 3. 시나리오 × 행동별 처치율 (PPO 계열은 시드 평균 ± 표준편차)\n")
P("| 조건 | " + " | ".join(agents) + " |"); P("|---" * (len(agents) + 1) + "|")
for sc in scen:
    for m in ("Fixed", "Reactive"):
        ks = [k for k in keys if k[0] == sc and k[1] == m]
        if not ks: continue
        cells = []
        for a in agents:
            vals = [sum(runs[(a, s)][k]["success"] for k in ks) / len(ks) for s in seeds(a)]
            cells.append(ms(vals))
        P(f"| {sc} · {m} | " + " | ".join(cells) + " |")

# 4. 같은 사례 짝 비교
P("\n## 4. 같은 사례 짝 비교 (McNemar 정확 검정, 비교군별 Holm 보정)\n")
P("b = 왼쪽만 성공, c = 오른쪽만 성공.\n")
fams = []
for a in ("PPO+LSTM", "PPO"):
    for rule in ("FSM", "BTGOAP"):
        if a in agents and rule in agents: fams.append((f"{a} vs {rule}", [((a, s), (rule, "-")) for s in seeds(a)]))
if "PPO+LSTM" in agents and "PPO" in agents:
    common = [s for s in seeds("PPO+LSTM") if s in seeds("PPO")]
    fams.append(("PPO+LSTM vs PPO (같은 시드)", [(("PPO+LSTM", s), ("PPO", s)) for s in common]))
if "FSM" in agents and "BTGOAP" in agents: fams.append(("FSM vs BTGOAP", [(("FSM", "-"), ("BTGOAP", "-"))]))
for name, pairs in fams:
    pairs = [(l, r) for l, r in pairs if l in runs and r in runs]
    if not pairs: continue
    res = []
    for l, r in pairs:
        b = sum(1 for k in keys if runs[l][k]["success"] and not runs[r][k]["success"])
        c = sum(1 for k in keys if runs[r][k]["success"] and not runs[l][k]["success"])
        res.append((l, r, b, c, mcnemar(b, c)))
    adj = holm([x[4] for x in res])
    better = sum(1 for x in res if x[2] > x[3]); worse = sum(1 for x in res if x[2] < x[3])
    P(f"### {name}\n\n왼쪽이 더 많이 이긴 시드 {better}개, 오른쪽 {worse}개, 같음 {len(res) - better - worse}개\n")
    P("| 왼쪽 | 오른쪽 | b | c | p | Holm p |"); P("|---|---|---|---|---|---|")
    for (l, r, b, c, p), pa in zip(res, adj):
        P(f"| {l[0]} seed {l[1]} | {r[0]} {'' if r[1] == '-' else 'seed ' + r[1]} | {b} | {c} | {p:.3g} | {pa:.3g} |")
    P("")

# 5. 재현성 확인(규칙 AI)
if REF:
    P("## 5. 재현성: 원래 PC 결과와 사례별 비교 (규칙 AI)\n")
    for a, fn in (("FSM", "FSM.csv"), ("BTGOAP", "BTGOAP.csv")):
        rp = os.path.join(REF, fn)
        if (a, "-") not in runs or not os.path.exists(rp): continue
        ref = {r["key"]: r for r in load(rp)}; ks = [k for k in keys if k in ref]
        same = sum(1 for k in ks if ref[k]["success"] == runs[(a, "-")][k]["success"] and abs(ref[k]["episode_time"] - runs[(a, "-")][k]["episode_time"]) < .021)
        P(f"- {a}: 공통 사례 {len(ks)}개 중 결과·시간이 같은 사례 {same}개 ({same / max(1, len(ks)):.1%})")
    P("\n100%가 아니면 두 PC의 물리 계산이 조금 다르다는 뜻이다. 이 경우 네 AI를 모두 같은 PC 결과로 비교한다(이 폴더 결과만 사용).\n")

with open(os.path.join(D, "compare_analysis.md"), "w", encoding="utf-8") as fh: fh.write("\n".join(out) + "\n")
print("\n".join(out[:20 + len(agents)]))
print(f"\n→ {os.path.join(D, 'compare_analysis.md')}")
