# 확장 서킷 "Grand Circuit" 설계 스크립트.
#
# 직선과 원호를 조립해 폐루프를 만들고, 자유 직선 두 개(서쪽 A, 남쪽 B)의 길이로 폐합을 푼다.
# 그다음 유니티와 같은 원심 Catmull-Rom으로 다시 샘플링해서 (1) 코너 반경, (2) 트랙끼리의 최소 간격,
# (3) 플레이 구역 경계를 검사하고, 통과하면 Assets/Editor/TractionGrandCircuit.cs를 생성한다.
#
# 실행: python Tools/TrackDesign/grand_circuit.py   (프로젝트 루트에서)
import math, os, sys

LIMIT = 700.0 - 22.5 - 20.0   # 산맥 시작(0.70 × 1000m) − 트랙 영향 반경 − 여유
MIN_GAP = 60.0                # 트랙 상 150m 이상 떨어진 두 지점의 최소 간격 (8일차 기준)
SCALE = 1.2                   # 전체 크기 배율(직선 길이·코너 반경). 경계 여유를 보고 정했다

# ('S', 길이, 태그) / ('A', 반경, 회전각(+좌/−우), 태그). 시작: 동쪽(0도) 방향.
SEGS = [
    ('S', 700, 'main'),                       # 메인 스트레이트: 크레스트 + 골(제동 구간)
    ('A', 60, 90, 'T1'),                      # 긴 직선 끝 강제동 코너
    ('S', 150, ''),
    ('A', 120, -60, 'esses1'), ('A', 120, 60, 'esses2'),   # 고속 S
    ('S', 250, 'whoops'),                     # 요철
    ('A', 35, 180, 'hairpin'),                # 왼쪽 헤어핀
    ('S', 200, ''),
    ('A', 50, -180, 'hairpin2'),              # 오른쪽 헤어핀(스위치백)
    ('S', 450, 'jump'),                       # 테이블탑
    ('A', 150, 90, 'sweeper'),                # 고속 스위퍼
    ('S', 300, 'top'),                        # 두 번째 크레스트
    ('A', 80, 45, 'kink1'), ('A', 80, -45, 'kink2'),       # 킹크
    ('S', 'A', 'freeA'),                      # 자유 직선(서쪽) — 폐합 x
    ('A', 100, 90, 'T_west'),
    ('A', 55, -70, 's1'), ('A', 55, 140, 's2'), ('A', 55, -70, 's3'),  # S자 3연속
    ('A', 50, 90, 'u1'), ('S', 200, 'infield_e'),          # 인필드 U자: 동쪽으로 들어갔다
    ('A', 45, -180, 'u_hairpin'), ('S', 200, 'infield_w'), ('A', 50, 90, 'u2'),  # 되돌아 나온다
    ('S', 'B', 'freeB'),                      # 자유 직선(남쪽) — 폐합 z, 큰 언덕
    ('A', 70, 90, 'T_last'),
]

def build(free):
    x, z, h = 0.0, 0.0, 0.0
    pts, marks = [(x, z)], {}
    for seg in SEGS:
        tag = seg[-1]
        marks[tag] = len(pts) - 1
        if seg[0] == 'S':
            L = free[seg[1]] if isinstance(seg[1], str) else seg[1] * SCALE
            n = max(1, int(L // 2))
            for k in range(1, n + 1):
                pts.append((x + math.cos(math.radians(h)) * L * k / n, z + math.sin(math.radians(h)) * L * k / n))
            x, z = pts[-1]
        else:
            R, ang = seg[1] * SCALE, seg[2]
            sgn = 1 if ang > 0 else -1
            cx = x - sgn * R * math.sin(math.radians(h)); cz = z + sgn * R * math.cos(math.radians(h))
            n = max(2, int(abs(math.radians(ang)) * R // 2))
            for k in range(1, n + 1):
                hh = h + ang * k / n
                pts.append((cx + sgn * R * math.sin(math.radians(hh)), cz - sgn * R * math.cos(math.radians(hh))))
            x, z = pts[-1]; h += ang
    return pts, marks, (x, z), h

# 폐합: A는 서쪽(−x), B는 남쪽(−z)으로만 움직이므로 끝점 오차를 그대로 길이로 옮긴다.
_, _, (ex, ez), heading = build({'A': 0, 'B': 0})
assert abs(heading - 360) < 1e-6, heading
free = {'A': ex, 'B': ez}
if free['A'] <= 20 or free['B'] <= 20:
    sys.exit(f"폐합 실패: A={free['A']:.0f} B={free['B']:.0f}")
dense, marks, end, _ = build(free)
dense = dense[:-1]
# 중앙 정렬
xs = [p[0] for p in dense]; zs = [p[1] for p in dense]
ox, oz = (max(xs) + min(xs)) / 2, (max(zs) + min(zs)) / 2
dense = [(p[0] - ox, p[1] - oz) for p in dense]

# 컨트롤 포인트: 12m 간격. 24m로 두면 헤어핀 원호 사이를 스플라인이 질러가 반경이 27m까지 조여진다
cum = [0.0]
for a, b in zip(dense, dense[1:] + dense[:1]):
    cum.append(cum[-1] + math.dist(a, b))
total_turtle = cum[-1]
ctrl, last = [], -1e9
for i, p in enumerate(dense):
    if cum[i] - last >= 12:
        ctrl.append(p); last = cum[i]

# 유니티와 같은 원심 Catmull-Rom으로 재샘플링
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
# 최소 간격: 트랙 상 150m 이상 떨어진 점끼리
step = max(1, len(curve) // 1500)
sub = list(range(0, len(curve), step)); gap = 1e9
for a in range(len(sub)):
    for b in range(a + 1, len(sub)):
        da = abs(ccum[sub[a]] - ccum[sub[b]]); da = min(da, total - da)
        if da > 150:
            gap = min(gap, math.dist(curve[sub[a]], curve[sub[b]]))

def dist_of(tag):
    tx, tz = dense[marks[tag] % len(dense)]
    i = min(range(len(curve)), key=lambda k: (curve[k][0] - tx) ** 2 + (curve[k][1] - tz) ** 2)
    return ccum[i]
seglen = {s[-1]: (free[s[1]] if s[0] == 'S' and isinstance(s[1], str) else (s[1] * SCALE if s[0] == 'S' else abs(math.radians(s[2])) * s[1] * SCALE)) for s in SEGS}

print(f"length {total:.0f} m, ctrl {n}, minR {minR:.1f} m, bound {bound:.0f} (limit {LIMIT:.0f}), min gap {gap:.1f} m, freeA {free['A']:.0f} freeB {free['B']:.0f}")
for s in SEGS:
    print(f"  {s[-1]:12s} @ {dist_of(s[-1]):6.0f} m  len {seglen[s[-1]]:5.0f}")
ok = bound <= LIMIT and gap >= MIN_GAP and minR >= 30
if not ok:
    sys.exit("검사 실패 — 생성하지 않음")

# 피처 배치: 직선 태그 기준 상대 위치
d = dist_of
features = [
    ('Crest',    d('main') + 180,  63, 2.5),
    ('Dip',      d('main') + 520,  55, 2.0),
    # 수정(10일차): 높이 0.35 → 0.12 m, 시작 +50 → +80 m. 0.35 m는 서스펜션 트래블(0.137 m)의 2.6배라 어느 속도로
    # 들어가도 바닥을 치고 튕겨서 "서스펜션이 노면을 따라간다"가 아니라 "넘어진다"만 보였다. 시작을 미룬 건 앞 코너
    # (고속 S) 때문에 측정 런업이 55 m로 잘렸기 때문 — 이제 80 m 런업이 직선 안에 들어간다.
    ('Whoops',   d('whoops') + 80, 160, 0.12),
    ('Tabletop', d('jump') + 170,  60, 2.5),
    ('Crest',    d('top') + 110,   60, 3.0),
    # 수정(10일차): 높이 30 → 22 m, 길이 480 → 360 m, 시작 +20 → +100 m.
    # 30 m는 최고속(108 km/h)으로 들어가도 탄력만으로 못 넘었다(실측 21.8 m에서 멈춤). 높이만 낮추면 경사가 완만해져
    # 같은 높이를 오르는 거리가 길어지고 손실이 그만큼 쌓여서, 길이를 같이 줄여 경사를 세웠다(최대 12.5도).
    # 실측 3회로 손실을 보정한 시뮬레이션에서 80 km/h 14.5 m 멈춤, 95 km/h 19.6 m 멈춤, 108 km/h 정상 23 km/h 통과 —
    # "95는 못 넘고 108은 넘는다"가 양쪽 다 2 m 넘는 여유로 나온다.
    # 시작을 미룬 건 바로 앞이 반경 60 m 코너라서다. +20 m면 실주행에서도 가속할 거리가 없고, 측정 런업도 코너에 걸렸다.
    ('Hill',     d('freeB') + 100, min(360, seglen['freeB'] - 120), 22),
]
for f in features:
    print(f"  feature {f[0]:9s} {f[1]:6.0f}~{f[1] + f[2]:6.0f}")

pts_cs = ",\n".join(f"        new Vector3({p[0]:.1f}f, 0f, {p[1]:.1f}f)" for p in ctrl)
feat_cs = ",\n".join(f"        new TractionTrackFeature(TractionFeatureKind.{k}, {s:.0f}f, {L:.0f}f, {h}f)" for k, s, L, h in features)
cs = f'''using UnityEditor;
using UnityEngine;

// 추가 생성(자동 생성 — Tools/TrackDesign/grand_circuit.py가 만든다. 직접 고치지 말고 스크립트를 고칠 것).
//
// 확장 서킷 "Grand Circuit". 길이 {total:.0f} m, 컨트롤 포인트 {n}개, 최소 반경 {minR:.0f} m, 트랙 간 최소 간격 {gap:.0f} m.
// 직선·원호를 조립하고 자유 직선 두 개로 루프 폐합을 푼 뒤, 유니티와 같은 원심 Catmull-Rom으로
// 다시 샘플링해 반경·간격·경계를 검사한 결과다. 구성: 700m 메인 스트레이트 → 강제동 코너 → 고속 S →
// 요철 → 헤어핀 2연속(스위치백) → 점프 직선 → 고속 스위퍼 → 킹크 → S자 3연속 → 인필드 U자 → 큰 언덕.
public static class TractionGrandCircuit
{{
    [MenuItem("Tools/Traction/트랙·지형/Apply Grand Circuit")]
    public static void Apply()
    {{
        TractionTrackPath track = Object.FindFirstObjectByType<TractionTrackPath>();
        if (track == null)
        {{
            Debug.LogError("[Traction] 씬에 TractionTrackPath가 없다.");
            return;
        }}

        Undo.RegisterCompleteObjectUndo(track, "Apply Grand Circuit");
        track.SetControlPoints(Points);
        track.SetFeatures(Features);
        EditorUtility.SetDirty(track);
        Debug.Log("[Traction] Grand Circuit 적용 — 이어서 Tools > Traction > 트랙·지형 > Build Track을 실행하고, F5로 스타트 라인에 바이크를 놓을 것.");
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
out = os.path.join("Assets", "Editor", "TractionGrandCircuit.cs")
open(out, "w", encoding="utf-8").write(cs)
print("written", out)
