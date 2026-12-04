using UnityEngine;

// 추가 생성(15일차): 달리는 속도에 맞춰 라이더의 Cloth(머리카락, 이후 넥타이·치마)에 돌풍을 넣는다.
//
// 물리 자체는 유니티 내장 Cloth가 한다(TractionRiderClothSetup). Cloth의 공기 저항(worldVelocityScale)은 "달리는 반대쪽으로 미는
// 일정한 힘"이라, 평지를 일정한 속도로 달리면 머리카락이 뒤로 눕기만 하고 물결이 생길 계기가 없다. 사용자 평: 평지에서는 잘게
// 떨기만 하고("퍼퍼퍼"), 큰 덜컹임에서만 펄럭인다 — 원하는 건 깃발처럼 크고 느리게 물결치는 "펄럭펄럭".
// 실제 맞바람은 일정하지 않고 소용돌이가 떨어져 나가며 출렁인다. 그 출렁임을 Cloth의 내장 입력인 externalAcceleration(바깥 힘)에
// 매 프레임 넣는다. 유니티의 WindZone은 나무와 파티클에만 걸리고 Cloth에는 걸리지 않아서, 이 작은 컴포넌트가 필요하다.
//
// 돌풍은 바이크의 좌우·위아래 방향으로, Mathf.PerlinNoise(유니티 내장 부드러운 잡음)로 만든다. 무작위 값을 매 프레임 새로 뽑으면
// (Cloth.randomAcceleration처럼) 잘게 떨기만 하므로, 시간에 따라 부드럽게 변하는 잡음을 써서 1초에 몇 번 크게 출렁이게 한다.
// 세기와 빠르기는 속도에 비례한다 — 서 있으면 0, 빠를수록 세고 잦게. 실제로도 소용돌이가 떨어지는 빈도는 바람 속도에 비례한다.
//
// TractionRiderClothSetup이 캐릭터에 붙인다. 걸어 다닐 때(바이크에 안 탔을 때)는 돌풍을 0으로 둔다.
//
// 수정(16일차): 명조(워더링 웨이브) 느낌으로. 사용자 방향 — 실제 라이더처럼 잘게 마구 흩날리는 건 보는 맛이 없다, 이건 게임 기능
// 소개다. 그래서 물리적으로 맞는 바람이 아니라 화면에서 읽히는 바람을 넣는다:
//   1) 일정한 맞바람(뒤쪽 + 약간 위) — 머리카락이 한 덩어리로 뒤로 떠서 흐른다. 실제 항력은 속도의 제곱이지만, 저속에서도 흐름이
//      보이도록 속도에 비례시키고, 최고속 근처에서 지나치지 않게 1.5배(시속 150 km)에서 묶는다.
//   2) 좌우로만 크고 느린 물결 — 사인파(규칙적인 S자 흔들림)에 잡음으로 세기만 조금씩 바꾼다. 위아래 출렁임은 뺐다 — 평지에서
//      머리카락이 "통통" 튄다는 사용자 지적의 유력한 원인이었고, 위아래로 까딱이는 건 흐름으로 읽히지 않는다.
// 필드 이름을 바꾼 것(gustAt100 → waveAt100 등)은 씬에 저장된 예전 값이 새 기본값을 덮지 않게 하려는 것이다.
//
// 추가 생성(16일차): 순간이동 지우기. Cloth는 캐릭터가 한 프레임에 움직인 만큼을 관성(worldVelocityScale·worldAccelerationScale)으로
// 받는다. 그래서 리스폰으로 바이크가 수십 m를 한 프레임에 옮겨 가면 그걸 엄청난 속도로 읽고, 긴 가닥이 허용 거리 끝까지 휘날렸다가
// 돌아온다. 유니티에는 이걸 위한 내장 함수 Cloth.ClearTransformMotion()이 있다 — "방금 이동은 순간이동이니 시뮬레이션에 넣지 마라".
// 순간이동하는 곳은 여럿이다(T 리스폰·F5 재시작·크래쉬 복귀·완주 테스트는 레이스 디렉터, R 세우기는 바이크, 타기·내리기는 탑승
// 컨트롤러). 각각에 이벤트를 달아 연결하는 대신, 머리카락 쪽에서 "물리 속도로 설명되지 않는 이동"을 보고 한 곳에서 처리한다.
// 유니티에는 순간이동 이벤트가 따로 없어서 감지는 직접 한다 — 앞으로 순간이동하는 코드가 늘어도 이쪽은 고칠 필요가 없다.
public class TractionClothWind : MonoBehaviour
{
    // 수정(16일차): 명조 느낌으로 값을 새로 짰다(파일 머리 주석). 예전 필드: gustAt100 8, baseFrequency 0.8, frequencyAt100 1.8,
    // verticalShare 0.5(위아래 출렁임 — 뺐다).
    [Tooltip("시속 100 km(27.8 m/s)에서 머리카락을 뒤로 미는 맞바람(m/s²). 중력(9.8)보다 크면 가닥이 아래보다 뒤로 더 눕는다.")]
    // 수정(16일차, 두 번째): 14 / 4 / 6 → 5 / 0 / 3. 사용자 화면 — 가닥이 수평으로 날리며 찢어지고 그 사이로 안쪽 면(살색)이
    // 보였다. 이 에셋의 뒷머리는 겉·안 두 겹 껍데기 메시라, 중력보다 센 맞바람과 띄우는 힘으로 뒤집히면 두 겹이 벌어진다.
    // 맞바람은 중력보다 약하게(뒤로 기울기만), 띄우는 힘은 없앴다. 실제 값은 TractionRiderClothSetup이 씬에 직접 넣는다.
    [SerializeField] private float headwindAt100 = 5f;
    [Tooltip("시속 100 km에서 머리카락을 띄우는 힘(m/s²). 크면 가닥이 위로 뒤집혀 안쪽 면이 보인다 — 이 에셋에서는 0.")]
    [SerializeField] private float liftAt100 = 0f;
    [Tooltip("시속 100 km에서 좌우 물결 세기(m/s²).")]
    [SerializeField] private float waveAt100 = 3f;
    [Tooltip("막 출발했을 때의 좌우 물결 빈도(Hz). 속도가 붙으면 아래 값만큼 더 잦아진다.")]
    [SerializeField] private float waveBaseHz = 0.5f;
    [Tooltip("시속 100 km에서 더해지는 물결 빈도(Hz). 크고 느린 물결이 읽히게 낮게 둔다.")]
    [SerializeField] private float waveHzAt100 = 0.7f;

    // 추가 생성(16일차): 순간이동으로 보는 기준.
    [Tooltip("물리 속도로 설명되지 않는 이동이 한 프레임에 이만큼(m)을 넘으면 순간이동으로 보고 Cloth에 알린다.")]
    [SerializeField] private float teleportDistance = 1f;
    [Tooltip("물리 회전 속도로 설명되지 않는 회전이 한 프레임에 이만큼(도)을 넘으면 순간이동으로 본다(R로 누운 바이크를 세울 때 등).")]
    [SerializeField] private float teleportAngle = 25f;

    private Cloth[] cloths;
    private TractionBikeController bike;
    private float phase;             // 잡음을 읽는 시간축. 빈도가 바뀌어도 끊기지 않게 적분한다.
    private float seed;

    // 추가 생성(16일차): 순간이동 감지용 — 탄 바이크의 Rigidbody(지금 속도를 읽는다)와 지난 프레임의 캐릭터 위치·회전.
    private Rigidbody bikeBody;
    private Vector3 lastPosition;
    private Quaternion lastRotation;
    private bool hasLastPose;

    private void Awake()
    {
        cloths = GetComponentsInChildren<Cloth>(true);
        seed = Random.value * 100f;   // 잡음을 읽는 자리를 매번 다르게(같은 장면이 매번 똑같이 출렁이지 않게)
    }

    // 추가 생성(16일차): 꺼졌다 켜지면 그동안 움직인 거리를 한 프레임 이동으로 읽지 않게 지난 자세를 버린다.
    private void OnEnable()
    {
        hasLastPose = false;
    }

    // 수정(16일차): Update → LateUpdate. 순간이동은 다른 스크립트의 Update(T·R 키, 타기)나 코루틴(크래쉬 복귀), FixedUpdate에서
    // 일어나는데, 이 모든 것보다 뒤이면서 Cloth가 시뮬레이션하기(LateUpdate 다음) 전에 봐야 같은 프레임 안에 지울 수 있다.
    private void LateUpdate()
    {
        // 탄 바이크. 이 컴포넌트는 캐릭터 모델에 붙고, 바이크에 붙는(부모가 바뀌는) 것은 그 위의 탑승 컨트롤러라서 자기 부모로는
        // 알 수 없다. 아직 못 찾았거나 그 바이크에서 내렸으면 다시 찾는다(걷는 동안 한 오브젝트의 부모 검색이라 비용은 작다).
        TractionBikeController previousBike = bike;   // 추가 생성(16일차)
        if (bike == null || !transform.IsChildOf(bike.transform))
        {
            bike = GetComponentInParent<TractionBikeController>();
            bikeBody = bike != null ? bike.GetComponent<Rigidbody>() : null;   // 추가 생성(16일차)
        }

        // 추가 생성(16일차): 타거나 내린 프레임(바이크가 바뀜)은 캐릭터가 안장으로·땅으로 옮겨지므로 그 자체로 순간이동이다.
        bool teleported = bike != previousBike || DetectTeleport();

        // 바이크에 탔을 때만, 앞으로 가는 속도에 비례해서.
        // 수정(21일차): 다시 보기 중에는 물리가 멈춰 바이크 속도가 0이므로 기록에서 계산한 속도를 쓴다.
        float speed = TractionReplay.Playing ? Mathf.Max(0f, TractionReplay.BikeForwardSpeed) : bike != null ? Mathf.Max(0f, bike.ForwardSpeed) : 0f;
        float ratio = speed / 27.8f;
        phase += (waveBaseHz + waveHzAt100 * ratio) * Time.deltaTime;

        Vector3 gust = Vector3.zero;
        if (bike != null && ratio > 0.01f)
        {
            // 수정(16일차): 위아래 잡음 돌풍 → 일정한 맞바람 + 좌우 사인 물결(파일 머리 주석).
            Transform frame = bike.transform;
            float strength = Mathf.Min(ratio, 1.5f);
            Vector3 steady = (-frame.forward * headwindAt100 + frame.up * liftAt100) * strength;
            // 사인파로 규칙적인 S자 흔들림을 만들고, PerlinNoise(0~1)로 세기만 60~100% 사이에서 천천히 바꿔 기계적으로 보이지 않게 한다.
            float side = Mathf.Sin(phase * 2f * Mathf.PI) * Mathf.Lerp(0.6f, 1f, Mathf.PerlinNoise(phase * 0.3f, seed));
            gust = steady + frame.right * (side * waveAt100 * strength);
        }

        foreach (Cloth cloth in cloths)
        {
            if (cloth == null) continue;
            cloth.externalAcceleration = gust;
            // 추가 생성(16일차): 유니티 내장 — 이번 프레임의 이동을 관성으로 넣지 않는다(파일 머리 주석).
            if (teleported) cloth.ClearTransformMotion();
        }

#if UNITY_EDITOR
        RecordTrace(gust);   // 추가 생성(16일차): 진단 기록(아래)
#endif

        // 추가 생성(16일차): 다음 프레임 비교용.
        lastPosition = transform.position;
        lastRotation = transform.rotation;
        hasLastPose = true;
    }

    // 추가 생성(16일차): 지난 프레임 이후 캐릭터가 움직인 것 중 물리로 설명되지 않는 부분이 크면 순간이동으로 본다.
    // 바이크에 타고 있으면 "물리로 설명되는 이동"은 캐릭터 자리의 바이크 속도 × 프레임 시간이다. GetPointVelocity(유니티 내장)는
    // 바이크의 직진 속도에 기울며 도는 회전(각속도 × 무게중심까지 거리)까지 더해 준다 — 좌우로 눕힐 때 머리 높이의 라이더는
    // 바이크 무게중심보다 훨씬 빨리 움직이기 때문이다. 리스폰·세우기는 속도를 0으로 만든 뒤 옮기므로 이동 전체가 설명되지 않는 부분이 된다.
    // 걸어 다닐 때는 바이크가 없어 기대 이동이 0이지만, 걷는 속도로는 한 프레임에 1 m를 못 가므로 기준을 넘지 않는다.
    // 잘못 잡혀도(사고로 갑자기 멈추는 프레임 등) 한 프레임 관성이 빠질 뿐이라 눈에 띄지 않는다 — 놓치는 쪽이 더 나쁘다.
    private bool DetectTeleport()
    {
        if (!hasLastPose) return false;

        float dt = Time.deltaTime;
        Vector3 expectedMove = Vector3.zero;
        float expectedTurn = 0f;
        if (bikeBody != null)
        {
            expectedMove = bikeBody.GetPointVelocity(transform.position) * dt;
            expectedTurn = bikeBody.angularVelocity.magnitude * Mathf.Rad2Deg * dt;
        }

        Vector3 moved = transform.position - lastPosition;
        if ((moved - expectedMove).magnitude > teleportDistance) return true;

        // 회전은 각속도로 잰 값의 두 배까지 여유를 둔다 — 넘어지며 구를 때 프레임마다 각속도가 크게 바뀌어도 잘못 잡지 않게.
        return Quaternion.Angle(lastRotation, transform.rotation) > teleportAngle + expectedTurn * 2f;
    }

#if UNITY_EDITOR
    // 추가 생성(16일차): 진단 — 평지 주행 중 머리카락이 "통통" 튀는 원인 찾기. 바이크 위 머리 위치는 8 mm 안으로 거의 안 움직였으므로
    // (Report Rider Fit 프레임 기록) 튀는 건 Cloth 자체다. 후보는 이 컴포넌트의 위아래 돌풍(verticalShare)과 바이크의 잔진동
    // (Cloth의 worldAccelerationScale이 받는다). 매 프레임 늘어진 가닥 정점들의 평균 위치(Cloth 정점 좌표계 = 머리 본 기준)와 돌풍의
    // 좌우·위아래 값, 바이크의 위아래 가속도를 남기고, Play를 끌 때 Logs/HairTrace.csv로 쓴다. 분석(상관·주기)은 밖에서 한다.
    // cloth.vertices가 매번 새 배열을 만들어서(정점 355개 ≈ 4 KB/프레임) 에디터에서만, 끌 수 있게 둔다.
    [Tooltip("진단: 늘어진 가닥 움직임을 기록해 Play를 끌 때 Logs/HairTrace.csv로 쓴다(에디터 전용).")]
    [SerializeField] private bool recordTrace = true;

    private const int TraceFrames = 1500;
    private readonly float[,] trace = new float[TraceFrames, 9];
    private int traceCount;
    private int[] hangingIndices;
    private Vector3 lastBikeVelocity;

    private void RecordTrace(Vector3 gust)
    {
        if (!recordTrace || cloths.Length == 0 || cloths[0] == null) return;
        Cloth cloth = cloths[0];
        if (hangingIndices == null)
        {
            // 많이 움직여도 되는(허용 거리 10 cm 넘는) 정점 = 머리 아래로 늘어진 가닥.
            System.Collections.Generic.List<int> list = new System.Collections.Generic.List<int>();
            ClothSkinningCoefficient[] c = cloth.coefficients;
            for (int i = 0; i < c.Length; i++) if (c[i].maxDistance > 0.1f) list.Add(i);
            hangingIndices = list.ToArray();
        }
        if (hangingIndices.Length == 0) return;

        Vector3[] v = cloth.vertices;
        Vector3 mean = Vector3.zero;
        foreach (int i in hangingIndices) if (i < v.Length) mean += v[i];
        mean /= hangingIndices.Length;

        float accelUp = 0f;
        if (bikeBody != null && Time.deltaTime > 0f)
        {
            Vector3 velocity = TractionReplay.Playing ? TractionReplay.BikeVelocity : bikeBody.linearVelocity;   // 수정(21일차): 위와 같은 이유
            accelUp = Vector3.Dot(velocity - lastBikeVelocity, bike.transform.up) / Time.deltaTime;
            lastBikeVelocity = velocity;
        }
        Vector3 side = bike != null ? bike.transform.right : Vector3.right;
        Vector3 up = bike != null ? bike.transform.up : Vector3.up;

        int row = traceCount % TraceFrames;
        trace[row, 0] = Time.time;
        trace[row, 1] = Time.deltaTime;
        trace[row, 2] = bike != null ? bike.ForwardSpeed : 0f;
        trace[row, 3] = Vector3.Dot(gust, side);
        trace[row, 4] = Vector3.Dot(gust, up);
        trace[row, 5] = accelUp;
        trace[row, 6] = mean.x;
        trace[row, 7] = mean.y;
        trace[row, 8] = mean.z;
        traceCount++;
    }

    private void OnDestroy()
    {
        if (!recordTrace || traceCount == 0) return;
        System.Text.StringBuilder csv = new System.Text.StringBuilder("t,dt,speed,gustSide,gustUp,bikeAccelUp,hair_x,hair_y,hair_z\n");
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        int start = Mathf.Max(0, traceCount - TraceFrames);
        for (int n = start; n < traceCount; n++)
        {
            int row = n % TraceFrames;
            for (int k = 0; k < 9; k++) csv.Append(k == 0 ? "" : ",").Append(trace[row, k].ToString("0.#####", inv));
            csv.Append('\n');
        }
        string path = System.IO.Path.Combine(Application.dataPath, "..", "Logs", "HairTrace.csv");
        System.IO.File.WriteAllText(path, csv.ToString());
        Debug.Log($"[Traction] 머리카락 기록 {traceCount - start}프레임 → {path}");
    }
#endif
}
