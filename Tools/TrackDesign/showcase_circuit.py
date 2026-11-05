# 시연 영상용 코스 "Showcase Circuit" 설계 스크립트(16일차).
#
# 목표(사용자): 한 바퀴 약 1분(약 1.4 km), 짧지만 이 프로젝트의 물리를 한 번씩 다 보여 주는 다이내믹한 코스.
# 순서: 스타트 직선(가속·변속음, 크레스트 이륙) → 강제동 헤어핀(하중 이동·드리프트·부스트 탈출) → 요철 직선(서스펜션)
#      → 직각 코너 두 개 → 고속 S(좌우 기울기 전환) → 테이블탑 직선(공중·착지) → 스위퍼 → 언덕·골 직선(오르막 감속,
#      내리막 가속, 컴프레션 하중) → 마지막 코너 → 스타트.
#
# grand_circuit.py와 같은 방법이다: 직선·원호를 조립하고, 길이를 정하지 않은 직선 두 개로 루프를 닫은 뒤, 유니티와 같은
# 원심 Catmull-Rom으로 다시 샘플링해서 코너 반경·트랙끼리의 간격·플레이 구역 경계를 검사하고, 통과하면
# Assets/Editor/TractionShowcaseCircuit.cs를 생성한다.
# 다른 점: Grand Circuit은 자유 직선이 서쪽·남쪽으로 고정이었다(끝점 오차를 그대로 길이로 옮김). 이 코스는 작아서 그 방향이
# 맞지 않으므로, 자유 직선 두 개의 방향이 무엇이든 2×2 연립방정식으로 두 길이를 푼다.
#
# 실행: python Tools/TrackDesign/showcase_circuit.py   (프로젝트 루트에서)
import math, os, sys

LIMIT = 700.0 - 22.5 - 20.0   # 산맥 시작(0.70 × 1000m) − 트랙 영향 반경 − 여유 (grand_circuit.py와 같음)
MIN_GAP = 50.0                # 트랙 상 100m 이상 떨어진 두 지점의 최소 간격. 장벽·노면 영향 반경(22.5m) 두 개 + 여유
MIN_RADIUS = 30.0             # 스플라인으로 다시 샘플링했을 때 허용하는 최소 코너 반경

# ('S', 길이, 태그) / ('S', 'F1' 또는 'F2', 태그) = 길이를 폐합으로 정하는 직선 / ('A', 반경, 회전각(+좌/−우), 태그).
# 시작: 동쪽(0도) 방향.
SEGS = [
    ('S', 'F1', 'main'),                      # 스타트 직선: 가속·변속음, 크레스트(전개면 이륙), 끝에서 강제동
    ('A', 34, 180, 'hairpin'),                # 왼쪽 헤어핀: 앞 하중 → 드리프트 → 부스트 탈출
    ('S', 110, 'whoops'),                     # 요철: 서스펜션
    ('A', 40, -90, 'T3'),                     # 직각 오른쪽(북쪽으로)
    # 고속 S는 북쪽으로 올라가는 동안 둔다 — 서쪽으로 가는 동안 두면 그만큼 스타트 직선이 길어져야 루프가 닫힌다(첫 계산 628 m).
    ('A', 70, -45, 's1'), ('A', 70, 90, 's2'), ('A', 70, -45, 's3'),   # 고속 S: 좌우 기울기 전환
    ('A', 40, 90, 'T4'),                      # 직각 왼쪽(서쪽으로)
    ('S', 150, 'jump'),                       # 테이블탑
    ('A', 55, 90, 'sweeper'),                 # 스위퍼
    ('S', 'F2', 'hill'),                      # 언덕 → 골
    ('A', 45, 90, 'last'),                    # 마지막 코너
]

def build(free):
    x, z, h = 0.0, 0.0, 0.0
    pts, marks = [(x, z)], {}
    for seg in SEGS:
        tag = seg[-1]
        marks[tag] = len(pts) - 1
        if seg[0] == 'S':
            L = free[seg[1]] if isinstance(seg[1], str) else seg[1]
            n = max(1, int(L // 2))
            for k in range(1, n + 1):
                pts.append((x + math.cos(math.radians(h)) * L * k / n, z + math.sin(math.radians(h)) * L * k / n))
            x, z = pts[-1]
        else:
            R, ang = seg[1], seg[2]
            sgn = 1 if ang > 0 else -1
            cx = x - sgn * R * math.sin(math.radians(h)); cz = z + sgn * R * math.cos(math.radians(h))
            n = max(2, int(abs(math.radians(ang)) * R // 2))
            for k in range(1, n + 1):
                hh = h + ang * k / n
                pts.append((cx + sgn * R * math.sin(math.radians(hh)), cz - sgn * R * math.cos(math.radians(hh))))
            x, z = pts[-1]; h += ang
    return pts, marks, (x, z), h

def heading_of(name):
    # 자유 직선이 놓이는 방향: 그 앞 원호들의 회전각 합.
    h = 0.0
    for seg in SEGS:
        if seg[0] == 'S' and seg[1] == name:
            return h
        if seg[0] == 'A':
            h += seg[2]
    raise KeyError(name)

# 폐합: 자유 직선 길이 0으로 조립한 끝점 오차 e를 F1·F2 방향 단위 벡터의 조합으로 메운다. L1·u1 + L2·u2 = −e.
_, _, (ex, ez), heading = build({'F1': 0, 'F2': 0})
assert abs(heading - 360) < 1e-6, f"회전각 합이 360이 아님: {heading}"
u1 = (math.cos(math.radians(heading_of('F1'))), math.sin(math.radians(heading_of('F1'))))
u2 = (math.cos(math.radians(heading_of('F2'))), math.sin(math.radians(heading_of('F2'))))
det = u1[0] * u2[1] - u1[1] * u2[0]
if abs(det) < 1e-6:
    sys.exit("자유 직선 두 개가 평행이라 폐합을 풀 수 없음")
L1 = (-ex * u2[1] + ez * u2[0]) / det
L2 = (-ez * u1[0] + ex * u1[1]) / det
free = {'F1': L1, 'F2': L2}
if L1 <= 20 or L2 <= 20:
    sys.exit(f"폐합 실패: F1={L1:.0f} F2={L2:.0f}")

dense, marks, end, _ = build(free)
dense = dense[:-1]
xs = [p[0] for p in dense]; zs = [p[1] for p in dense]
ox, oz = (max(xs) + min(xs)) / 2, (max(zs) + min(zs)) / 2
dense = [(p[0] - ox, p[1] - oz) for p in dense]

# 컨트롤 포인트 12m 간격(grand_circuit.py 주석: 24m면 헤어핀 원호 사이를 스플라인이 질러가 반경이 조여진다)
cum = [0.0]
for a, b in zip(dense, dense[1:] + dense[:1]):
    cum.append(cum[-1] + math.dist(a, b))
ctrl, last = [], -1e9
for i, p in enumerate(dense):
    if cum[i] - last >= 12:
        ctrl.append(p); last = cum[i]

def cr(p0, p1, p2, p3, t):
    def tj(ti, a, b): return ti + max(1e-6, math.dist(a, b)) ** 0.5
    t0 = 0; t1 = tj(t0, p0, p1); t2 = tj(t1, p1, p2); t3 = tj(t2, p2, p3)
    tt = t1 + (t2 - t1) * t
    L = lambda a, b, ta, tb: tuple((tb - tt) / (tb - ta) * u + (tt - ta) / (tb - ta) * v for u, v in zip(a, b))
    A1 = L(p0, p1, t0, t1); A2 = L(p1, p2, t1, t2); A3 = L(p2, p3, t2, t3)
    return L(L(A1, A2, t0, t2), L(A2, A3, t1, t3), t1, t2)
n = len(ctrl); curve = []
for k in range(n):
    for j in range(16):
        curve.append(cr(ctrl[k - 1], ctrl[k], ctrl[(k + 1) % n], ctrl[(k + 2) % n], j / 16))
ccum = [0.0]
for a, b in zip(curve, curve[1:]):
    ccum.append(ccum[-1] + math.dist(a, b))
total = ccum[-1] + math.dist(curve[-1], curve[0])

def radius(i, ch=8):
    m = len(curve)
    def walk(step):
        j, d = i, 0.0
        while d < ch:
            d += math.dist(curve[j % m], curve[(j + step) % m]); j += step
        return curve[j % m]
    A, B, C = walk(-1), curve[i], walk(1)
    cross = (B[0] - A[0]) * (C[1] - A[1]) - (B[1] - A[1]) * (C[0] - A[0])
    if abs(cross) < 1e-9: return 1e9
    return math.dist(A, B) * math.dist(B, C) * math.dist(A, C) / (2 * abs(cross))

minR = min(radius(i) for i in range(0, len(curve), 3))
bound = max(max(abs(p[0]) for p in curve), max(abs(p[1]) for p in curve))
step = max(1, len(curve) // 1500)
sub = list(range(0, len(curve), step)); gap = 1e9
for a in range(len(sub)):
    for b in range(a + 1, len(sub)):
        da = abs(ccum[sub[a]] - ccum[sub[b]]); da = min(da, total - da)
        if da > 100:
            gap = min(gap, math.dist(curve[sub[a]], curve[sub[b]]))

def dist_of(tag):
    tx, tz = dense[marks[tag] % len(dense)]
    i = min(range(len(curve)), key=lambda k: (curve[k][0] - tx) ** 2 + (curve[k][1] - tz) ** 2)
    return ccum[i]
seglen = {s[-1]: (free[s[1]] if s[0] == 'S' and isinstance(s[1], str) else (s[1] if s[0] == 'S' else abs(math.radians(s[2])) * s[1])) for s in SEGS}

print(f"length {total:.0f} m, ctrl {n}, minR {minR:.1f} m, bound {bound:.0f} (limit {LIMIT:.0f}), min gap {gap:.1f} m, F1 {L1:.0f} F2 {L2:.0f}")
for s in SEGS:
    print(f"  {s[-1]:10s} @ {dist_of(s[-1]):6.0f} m  len {seglen[s[-1]]:5.0f}")
ok = bound <= LIMIT and gap >= MIN_GAP and minR >= MIN_RADIUS
if not ok:
    sys.exit("검사 실패 — 생성하지 않음")

# 피처 배치: 직선 태그 기준 상대 위치. 모양·높이의 근거는 TractionTrackBuilder.DemoFeatures와 grand_circuit.py 주석과 같다.
d = dist_of
features = [
    # 크레스트 63m·2.5m = 반경 약 80m → 시속 101 km 넘게 들어오면 잠깐 뜬다(전개로 달릴 때만). 직선 중간, 제동 전에 둔다.
    ('Crest',    d('main') + 0.45 * seglen['main'], 63, 2.5),
    # 요철 0.12m(서스펜션 트래블 0.137m 안 — 10일차 교훈), 헤어핀 탈출 뒤 30m 런업.
    ('Whoops',   d('whoops') + 30, 90, 0.12),
    # 테이블탑: 앞에 S자 탈출 가속 70m.
    ('Tabletop', d('jump') + 70, 60, 2.5),
    # 언덕: 스위퍼 탈출 뒤 30m부터, 끝에 골(컴프레션)을 붙이고 마지막 코너 전 25m를 남긴다.
    ('Hill',     d('hill') + 30, seglen['hill'] - 30 - 55 - 25, 7),
    ('Dip',      d('hill') + seglen['hill'] - 55 - 25, 55, 1.8),
]
for f in features:
    print(f"  feature {f[0]:9s} {f[1]:6.0f}~{f[1] + f[2]:6.0f}")
if features[3][2] < 100:
    sys.exit("언덕 직선이 너무 짧음 — 생성하지 않음")

pts_cs = ",\n".join(f"        new Vector3({p[0]:.1f}f, 0f, {p[1]:.1f}f)" for p in ctrl)
feat_cs = ",\n".join(f"        new TractionTrackFeature(TractionFeatureKind.{k}, {s:.0f}f, {L:.0f}f, {h}f)" for k, s, L, h in features)
cs = f'''using UnityEditor;
using UnityEngine;

// 추가 생성(16일차, 자동 생성 — Tools/TrackDesign/showcase_circuit.py가 만든다. 직접 고치지 말고 스크립트를 고칠 것).
//
// 시연 영상용 코스 "Showcase Circuit". 길이 {total:.0f} m(한 바퀴 약 1분 목표), 컨트롤 포인트 {n}개, 최소 반경 {minR:.0f} m,
// 트랙 간 최소 간격 {gap:.0f} m. 짧은 한 바퀴 안에 물리를 한 번씩 보여 주는 순서: 스타트 직선(가속·크레스트) → 강제동 헤어핀
// (하중 이동·드리프트·부스트) → 요철(서스펜션) → 직각 코너 둘 → 고속 S(좌우 기울기 전환) → 테이블탑 → 스위퍼 → 언덕·골
// (오르막 감속·내리막 가속·컴프레션) → 마지막 코너.
public static class TractionShowcaseCircuit
{{
    [MenuItem("Tools/Traction/Apply Showcase Circuit")]
    public static void Apply()
    {{
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {{
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다.");
            return;
        }}

        Undo.RegisterCompleteObjectUndo(track, "Apply Showcase Circuit");
        track.SetControlPoints(Points);
        track.SetFeatures(Features);
        EditorUtility.SetDirty(track);
        Debug.Log("[Traction] Showcase Circuit 적용 — 이어서 Tools > Traction > Build Track을 실행하고, F5로 스타트 라인에 바이크를 놓을 것.");
    }}

    private static readonly Vector3[] Points =
    {{
{pts_cs}
    }};

    private static readonly TractionTrackFeature[] Features =
    {{
{feat_cs}
    }};
}}
'''
out = os.path.join("Assets", "Editor", "TractionShowcaseCircuit.cs")
open(out, "w", encoding="utf-8").write(cs)
print("written", out)
