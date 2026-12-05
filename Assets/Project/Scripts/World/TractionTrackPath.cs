using System.Collections.Generic;
using UnityEngine;

// 트랙 중심선까지의 거리장(distance field).
// 하이트맵 카빙과 스플랫 페인팅이 각자 곡선을 다시 해석하지 않고 이 배열 하나를 근거로 쓴다.
// 두 곳이 같은 숫자를 보게 만드는 것이 목적이다 — 서로 따로 계산하면 지형을 다시 뽑을 때마다
// 노면 모양과 아스팔트 자국이 미세하게 어긋난다.
public sealed class TractionTrackField
{
    public readonly int Resolution;
    // 중심선까지의 수평 거리(m). 영향권 밖은 PositiveInfinity로 남는다.
    public readonly float[] Distance;
    // 그 최근접 지점에서의 노면 목표 높이(월드 Y). 페인팅처럼 높이가 필요 없는 쪽은 0으로 둔다.
    public readonly float[] Height;

    public TractionTrackField(int resolution)
    {
        Resolution = resolution;
        Distance = new float[resolution * resolution];
        Height = new float[resolution * resolution];

        // 0이 아니라 무한대로 초기화해야 "아직 아무 샘플도 닿지 않았다"와 "중심선 위"가 구분된다.
        for (int i = 0; i < Distance.Length; i++)
        {
            Distance[i] = float.PositiveInfinity;
        }
    }

    // 하이트맵/알파맵 배열이 전부 [z, x] 순서라 인덱스 계산을 한 군데로 모아둔다.
    public int Index(int x, int z)
    {
        return z * Resolution + x;
    }
}

// 트랙 중심선을 컨트롤 포인트 + Catmull-Rom 스플라인으로 들고 있는 컴포넌트.
//
// 에디터 전용 static 클래스가 아니라 씬에 남는 런타임 컴포넌트인 이유는 두 가지다.
// 1) 지형을 다시 생성할 때 트랙 정의가 같이 살아 있어야 재생성이 반복 가능해진다.
// 2) 이후 랩 판정·리스폰·코스 이탈 판정이 전부 같은 곡선을 읽어야 한다.
//
// 컨트롤 포인트는 월드 좌표로 저장한다. 로컬로 두고 transform으로 변환하면 오브젝트를 실수로
// 옮겼을 때 지형과 트랙이 조용히 어긋나는데, 그건 화면을 봐야만 드러나는 종류의 오차다.
[DisallowMultipleComponent]
public class TractionTrackPath : MonoBehaviour
{
    [Header("경로")]
    [Tooltip("트랙 중심선의 컨트롤 포인트(월드 좌표). Y는 절대 높이가 아니라 구릉 위로 얹을 오프셋이다 — 크레스트와 점프대가 여기서 나온다.")]
    [SerializeField] private List<Vector3> controlPoints = new List<Vector3>();

    [Tooltip("서킷(폐루프)이면 켠다. 끄면 마지막 점에서 끝나는 열린 코스가 된다.")]
    [SerializeField] private bool closedLoop = true;

    [Header("폭 (m)")]
    [Tooltip("노면 절반 폭. 이 안쪽은 완전히 평탄화되고 아스팔트가 깔린다.")]
    [SerializeField, Min(1f)] private float roadHalfWidth = 6f;

    // 수정: 갓길 재질을 자갈 → 다져진 흙으로 바꿨다. 자갈은 바깥 런오프로 옮겨갔다.
    [Tooltip("노면 바깥 갓길. 높이는 노면과 같고 다져진 흙이 깔린다 — 코스 이탈이 그립 변화로 즉시 느껴지는 구간.")]
    [SerializeField, Min(0f)] private float shoulderWidth = 2.5f;

    // 추가 생성: 갓길 바깥의 자갈 런오프. 실제 서킷의 그래블 트랩처럼, 코너를 넓게 나간 바이크가
    // 여기서 그립을 잃고 감속한 뒤에야 울타리에 닿는다. 울타리는 이 바깥 끝에 선다.
    // 카빙은 건드리지 않으므로 런오프는 블렌드 구간 안쪽(원래 지형으로 돌아가는 비탈)에 놓인다.
    [Tooltip("갓길 바깥 자갈 런오프 폭. 울타리가 이 바깥 끝에 선다. 블렌드 폭보다 넓으면 블렌드 폭으로 잘린다.")]
    [SerializeField, Min(0f)] private float runoffWidth = 7f;

    [Tooltip("갓길 바깥에서 원래 지형으로 되돌아가는 구간. 짧으면 트랙이 절벽 위에 얹힌 것처럼 보인다.")]
    [SerializeField, Min(1f)] private float blendWidth = 14f;

    // 추가 생성: 물리 시연 구간(크레스트·골·점프·요철·언덕). Build Track이 노면 높이에 더한다.
    [Header("물리 시연 구간")]
    [Tooltip("중심선 거리(m)로 지정한다. Tools > Traction > 트랙·지형 > Apply Demo Features가 기본 배치를 채운다.")]
    [SerializeField] private List<TractionTrackFeature> features = new List<TractionTrackFeature>();

    [Header("샘플링")]
    [Tooltip("중심선을 몇 m 간격으로 찍을지. 하이트맵 픽셀 간격(2km/2048 ≈ 0.98m)보다 촘촘해야 거리 계산이 매끄럽다.")]
    [SerializeField, Range(0.25f, 4f)] private float sampleSpacing = 0.8f;

    public IReadOnlyList<Vector3> ControlPoints => controlPoints;
    public bool ClosedLoop => closedLoop;
    public float RoadHalfWidth => roadHalfWidth;
    public float ShoulderWidth => shoulderWidth;
    public float BlendWidth => blendWidth;
    public float SampleSpacing => sampleSpacing;
    // 추가 생성: 런오프 폭과, 중심선에서 런오프 바깥 끝(=울타리 위치)까지의 거리.
    // 블렌드 폭으로 자르는 이유: 런오프가 영향 반경(InfluenceRadius) 밖으로 나가면 페인터의
    // 거리장이 거기까지 안 닿아서 자갈이 칠해지지 않는다 — 물리만 자갈이고 화면은 풀이 된다.
    public float RunoffWidth => Mathf.Min(runoffWidth, blendWidth);
    public float RunoffEdge => roadHalfWidth + shoulderWidth + RunoffWidth;

    // 추가 생성: 피처 목록과, 중심선 거리 distance에서 노면에 더할 높이(Hill 제외 — Hill은 지형 자체를 올린다).
    public IReadOnlyList<TractionTrackFeature> Features => features;

    public void SetFeatures(IEnumerable<TractionTrackFeature> newFeatures)
    {
        features.Clear();
        features.AddRange(newFeatures);
    }

    public float FeatureHeightAt(float distance)
    {
        float sum = 0f;
        foreach (TractionTrackFeature f in features)
        {
            sum += TractionTrackProfile.HeightAt(f, distance - f.startDistance);
        }
        return sum;
    }

    // 지형 페인터가 자갈·바위가 시작되는 높이를 잡을 때 쓴다. 언덕이 그만큼 높아졌는데 기준을 그대로 두면
    // 언덕 꼭대기가 산기슭처럼 자갈로 칠해진다.
    public float MaxHillHeight
    {
        get
        {
            float max = 0f;
            foreach (TractionTrackFeature f in features)
            {
                if (f.kind == TractionFeatureKind.Hill) max = Mathf.Max(max, f.height);
            }
            return max;
        }
    }

    // 컨트롤 포인트 Y(구릉 위 오프셋)를 전부 0으로. 예전 크레스트/컴프레션을 피처로 옮길 때 쓴다.
    public void ClearControlPointHeights()
    {
        for (int i = 0; i < controlPoints.Count; i++)
        {
            Vector3 p = controlPoints[i];
            controlPoints[i] = new Vector3(p.x, 0f, p.z);
        }
    }

    // 지형을 건드리는 최대 반경. 카빙과 페인팅이 도장을 찍을 범위가 곧 이 값이다.
    public float InfluenceRadius => roadHalfWidth + shoulderWidth + blendWidth;

    // 폐루프면 세그먼트 수가 점 개수와 같고(마지막→첫 점), 열린 경로면 하나 적다.
    public int SegmentCount
    {
        get
        {
            if (controlPoints.Count < 2) return 0;
            return closedLoop ? controlPoints.Count : controlPoints.Count - 1;
        }
    }

    // 에디터에서 핸들로 점을 끌 때 쓴다.
    public void SetControlPoint(int index, Vector3 worldPosition)
    {
        if (index < 0 || index >= controlPoints.Count) return;
        controlPoints[index] = worldPosition;
    }

    public void SetControlPoints(IEnumerable<Vector3> points)
    {
        controlPoints.Clear();
        controlPoints.AddRange(points);
    }

    public void InsertControlPoint(int index, Vector3 worldPosition)
    {
        controlPoints.Insert(Mathf.Clamp(index, 0, controlPoints.Count), worldPosition);
    }

    public void RemoveControlPoint(int index)
    {
        if (index < 0 || index >= controlPoints.Count) return;
        controlPoints.RemoveAt(index);
    }

    // 폐루프면 인덱스를 순환시키고, 열린 경로면 양 끝을 클램프해서 끝점 접선을 만든다.
    private Vector3 GetPoint(int index)
    {
        int count = controlPoints.Count;
        if (count == 0) return Vector3.zero;

        if (closedLoop)
        {
            return controlPoints[((index % count) + count) % count];
        }
        return controlPoints[Mathf.Clamp(index, 0, count - 1)];
    }

    // Catmull-Rom을 쓰는 이유: 곡선이 컨트롤 포인트를 반드시 통과한다.
    // 베지어처럼 점을 "끌어당기기만" 하면 Scene 뷰에서 찍은 자리와 실제 트랙이 달라져서,
    // 헤어핀 반경을 손으로 맞출 때 수렴하지 않는다.
    //
    // 추가 생성: 균일(uniform) 매개변수화가 아니라 원심(centripetal, alpha=0.5) 매개변수화를 쓴다.
    // 이 트랙은 350m 직선과 40m대 헤어핀이 한 곡선 안에 섞여 있는데, 균일 Catmull-Rom은 이웃
    // 구간의 길이 차가 크면(직선 140m vs 헤어핀 진입 14m, 약 10배) 접합부에서 곡선이 실제로
    // 오버슈트한다. 좌표를 아무리 옮겨도 이 결함 자체는 없어지지 않는다 — 헤어핀 반경을 늘리려고
    // 컨트롤 포인트를 벌렸더니 반대편(직선-헤어핀 접합부)이 더 조여지는 현상으로 나타났던 것이
    // 이거였다. Barry-Goldman 공식으로 매듭 간격을 실제 거리의 제곱근에 비례시키면 이 오버슈트가
    // 구조적으로 사라진다.
    public Vector3 Evaluate(int segment, float t)
    {
        Vector3 p0 = GetPoint(segment - 1);
        Vector3 p1 = GetPoint(segment);
        Vector3 p2 = GetPoint(segment + 1);
        Vector3 p3 = GetPoint(segment + 2);

        const float t0 = 0f;
        float t1 = t0 + KnotDelta(p0, p1);
        float t2 = t1 + KnotDelta(p1, p2);
        float t3 = t2 + KnotDelta(p2, p3);

        // 세그먼트 내부 t(0~1)를 [t1, t2] 구간의 실제 매듭 값으로 재사상한다.
        float u = Mathf.Lerp(t1, t2, t);

        Vector3 a1 = Remap(p0, p1, t0, t1, u);
        Vector3 a2 = Remap(p1, p2, t1, t2, u);
        Vector3 a3 = Remap(p2, p3, t2, t3, u);
        Vector3 b1 = Remap(a1, a2, t0, t2, u);
        Vector3 b2 = Remap(a2, a3, t1, t3, u);
        return Remap(b1, b2, t1, t2, u);
    }

    // 매듭 간격 = 실거리의 제곱근(alpha=0.5). 0이면 균일(옛 방식), 1이면 현곡선(코너에서 급하게
    // 감기는 경향)이라 그 중간인 0.5가 표준 절충값이다.
    private static float KnotDelta(Vector3 a, Vector3 b)
    {
        return Mathf.Sqrt(Vector3.Distance(a, b));
    }

    private static Vector3 Remap(Vector3 a, Vector3 b, float ta, float tb, float u)
    {
        if (Mathf.Abs(tb - ta) < 1e-5f) return a;
        return Vector3.Lerp(a, b, (u - ta) / (tb - ta));
    }

    // 중심선을 sampleSpacing 간격으로 균일하게 뽑는다.
    // Catmull-Rom의 t는 등속이 아니라서 t를 균등 분할하면 급코너에서만 점이 촘촘해진다.
    // 그래서 촘촘한 임시 폴리라인을 만든 뒤 호길이를 걸어가며 다시 샘플링한다.
    public List<Vector3> SampleCenterline()
    {
        List<Vector3> result = new List<Vector3>();
        int segments = SegmentCount;
        if (segments <= 0) return result;

        const int StepsPerSegment = 32;
        List<Vector3> dense = new List<Vector3>(segments * StepsPerSegment + 1);
        for (int s = 0; s < segments; s++)
        {
            for (int i = 0; i < StepsPerSegment; i++)
            {
                dense.Add(Evaluate(s, i / (float)StepsPerSegment));
            }
        }
        if (!closedLoop)
        {
            dense.Add(Evaluate(segments - 1, 1f));
        }

        result.Add(dense[0]);

        // carry = 직전 구간에서 다음 샘플까지 못 채우고 넘어온 거리.
        // 이걸 안 들고 가면 구간 경계마다 샘플이 한 번씩 몰린다.
        float carry = 0f;
        int spans = closedLoop ? dense.Count : dense.Count - 1;
        for (int i = 0; i < spans; i++)
        {
            Vector3 a = dense[i];
            Vector3 b = dense[(i + 1) % dense.Count];
            float length = Vector3.Distance(a, b);
            if (length <= 0.0001f) continue;

            float travelled = sampleSpacing - carry;
            while (travelled <= length)
            {
                result.Add(Vector3.Lerp(a, b, travelled / length));
                travelled += sampleSpacing;
            }
            carry = length - (travelled - sampleSpacing);
        }

        return result;
    }

    // 중심선 샘플 주변의 지형 픽셀만 순회해 거리장을 만든다. (15일차부터 샘플 사이 선분 단위 — 아래 루프 주석)
    //
    // 픽셀마다 전체 중심선을 훑는 방식은 2049² × 샘플 2000개 = 약 84억 번이라 쓸 수 없다.
    // 반대로 샘플에서 바깥으로 도장을 찍으면 트랙이 실제로 덮는 면적에만 비례한다(약 400만 번).
    // 5일차에 바퀴 반지름을 "전 정점 평균"이 아니라 "각 조각의 바깥 점"으로 추적한 것과 같은 전환이다 —
    // 전수 조사를 국소 갱신으로 바꾼다.
    //
    // centerlineHeights는 각 샘플의 노면 목표 높이(월드 Y). 페인팅처럼 높이가 필요 없으면 null을 넘긴다.
    public TractionTrackField BuildField(Terrain terrain, int resolution, IReadOnlyList<Vector3> centerline, IReadOnlyList<float> centerlineHeights)
    {
        TractionTrackField field = new TractionTrackField(resolution);
        if (terrain == null || centerline == null || centerline.Count == 0 || resolution < 2)
        {
            return field;
        }

        Vector3 origin = terrain.transform.position;
        Vector3 size = terrain.terrainData.size;
        float stepX = size.x / (resolution - 1);
        float stepZ = size.z / (resolution - 1);
        float radius = InfluenceRadius;

        // 수정(15일차): 샘플 "점"이 아니라 이웃한 두 샘플을 잇는 "선분"에서 거리를 재고, 높이는 선분 위 위치로 두 샘플 높이를 보간한다.
        // 예전에는 픽셀마다 가장 가까운 샘플 하나의 높이를 그대로 썼다. 샘플이 0.8 m 간격이라 노면이 0.8 m 폭의 계단이 됐고
        // (4.5% 오르막이면 한 계단 3.6 cm), 바이크가 그 계단을 시속 100 km로 타 넘으며 덜컹거렸다 — 바퀴 하중이 0.02초마다
        // −4,300 ~ +7,700 N을 오갔고(정지 하중 1,100 N), 그 덜컹임에 머리카락 Cloth가 0.1초마다 튀었다(사용자 확인).
        // 거리도 선분까지로 재므로 노면 폭 경계가 샘플 사이에서 물결치지 않는다. 닫힌 트랙이면 마지막 → 첫 샘플 선분도 넣는다.
        int spans = closedLoop ? centerline.Count : centerline.Count - 1;
        for (int s = 0; s < spans; s++)
        {
            int next = (s + 1) % centerline.Count;
            Vector3 a = centerline[s], b = centerline[next];
            float heightA = 0f, heightB = 0f;
            if (centerlineHeights != null && s < centerlineHeights.Count && next < centerlineHeights.Count)
            {
                heightA = centerlineHeights[s];
                heightB = centerlineHeights[next];
            }

            float abX = b.x - a.x, abZ = b.z - a.z;
            float lengthSq = abX * abX + abZ * abZ;

            int xMin = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.x, b.x) - radius - origin.x) / stepX));
            int xMax = Mathf.Min(resolution - 1, Mathf.FloorToInt((Mathf.Max(a.x, b.x) + radius - origin.x) / stepX));
            int zMin = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.z, b.z) - radius - origin.z) / stepZ));
            int zMax = Mathf.Min(resolution - 1, Mathf.FloorToInt((Mathf.Max(a.z, b.z) + radius - origin.z) / stepZ));

            for (int z = zMin; z <= zMax; z++)
            {
                float pz = origin.z + z * stepZ;
                int rowStart = z * resolution;

                for (int x = xMin; x <= xMax; x++)
                {
                    float px = origin.x + x * stepX;
                    // 선분 위에서 이 픽셀에 가장 가까운 점의 비율 t(0 = a, 1 = b).
                    float t = lengthSq > 1e-8f ? Mathf.Clamp01(((px - a.x) * abX + (pz - a.z) * abZ) / lengthSq) : 0f;
                    float dx = px - (a.x + abX * t);
                    float dz = pz - (a.z + abZ * t);
                    float distance = Mathf.Sqrt(dx * dx + dz * dz);
                    if (distance > radius) continue;

                    int index = rowStart + x;
                    if (distance >= field.Distance[index]) continue;

                    field.Distance[index] = distance;
                    field.Height[index] = Mathf.Lerp(heightA, heightB, t);
                }
            }
        }

        return field;
    }

    public float MeasureLength(IReadOnlyList<Vector3> centerline)
    {
        if (centerline == null || centerline.Count < 2) return 0f;

        float total = 0f;
        int spans = closedLoop ? centerline.Count : centerline.Count - 1;
        for (int i = 0; i < spans; i++)
        {
            total += Vector3.Distance(centerline[i], centerline[(i + 1) % centerline.Count]);
        }
        return total;
    }

    // 세 점을 지나는 원의 반지름(외접원). 코너가 실제로 몇 m 반경인지 눈이 아니라 숫자로 읽기 위한 것이다.
    // README 구간표의 "헤어핀 R≈35 / 롱 스윕 R≈120"이 지켜졌는지 판정하는 근거가 여기서 나온다.
    // listSpacing은 넘긴 centerline이 실제로 몇 m 간격인지다. Scene 뷰 미리보기처럼 성글게 뽑은
    // 목록을 넘길 때 이걸 안 맞추면 현을 훨씬 길게 잡아 코너 반경이 실제보다 크게 나온다.
    public float RadiusAt(IReadOnlyList<Vector3> centerline, int index, float chordMetres = 8f, float listSpacing = 0f)
    {
        if (centerline == null || centerline.Count < 3) return float.PositiveInfinity;

        float spacing = listSpacing > 0f ? listSpacing : sampleSpacing;
        int step = Mathf.Max(1, Mathf.RoundToInt(chordMetres / Mathf.Max(0.01f, spacing)));
        int count = centerline.Count;

        int i0 = index - step;
        int i2 = index + step;
        if (closedLoop)
        {
            i0 = ((i0 % count) + count) % count;
            i2 = i2 % count;
        }
        else
        {
            if (i0 < 0 || i2 >= count) return float.PositiveInfinity;
        }

        // 곡률은 XZ 평면에서만 잰다. 크레스트 때문에 생긴 Y 변화가 반경을 부풀리면 안 된다.
        Vector2 a = new Vector2(centerline[i0].x, centerline[i0].z);
        Vector2 b = new Vector2(centerline[index].x, centerline[index].z);
        Vector2 c = new Vector2(centerline[i2].x, centerline[i2].z);

        float ab = Vector2.Distance(a, b);
        float bc = Vector2.Distance(b, c);
        float ca = Vector2.Distance(c, a);

        // 삼각형 넓이(외적의 절반). 세 점이 일직선이면 0이 되고 반경은 무한대 = 직선이다.
        float area = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) * 0.5f;
        if (area < 0.0001f) return float.PositiveInfinity;

        return (ab * bc * ca) / (4f * area);
    }

    // 기즈모는 매 프레임 돌아가므로 실제 샘플링(0.8m)이 아니라 세그먼트당 고정 스텝으로 성글게 그린다.
    private void OnDrawGizmos()
    {
        int segments = SegmentCount;
        if (segments <= 0) return;

        const int GizmoSteps = 12;
        Gizmos.color = new Color(1f, 0.85f, 0.2f, 0.9f);

        for (int s = 0; s < segments; s++)
        {
            Vector3 previous = Evaluate(s, 0f);
            for (int i = 1; i <= GizmoSteps; i++)
            {
                Vector3 current = Evaluate(s, i / (float)GizmoSteps);
                Gizmos.DrawLine(previous, current);
                previous = current;
            }
        }
    }
}
