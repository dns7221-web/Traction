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
public class TractionClothWind : MonoBehaviour
{
    [Tooltip("시속 100 km(27.8 m/s)일 때 돌풍 세기(m/s²). 중력이 9.8이니 이 정도면 머리카락이 옆으로 크게 출렁인다.")]
    [SerializeField] private float gustAt100 = 8f;
    [Tooltip("서 있을 때 출렁이는 빈도(Hz). 속도가 붙으면 아래 값만큼 더 잦아진다.")]
    [SerializeField] private float baseFrequency = 0.8f;
    [Tooltip("시속 100 km에서 더해지는 빈도(Hz).")]
    [SerializeField] private float frequencyAt100 = 1.8f;
    [Tooltip("위아래 출렁임의 비율(좌우 대비). 머리카락은 좌우로 더 많이 흔들린다.")]
    [SerializeField, Range(0f, 1f)] private float verticalShare = 0.5f;

    private Cloth[] cloths;
    private TractionBikeController bike;
    private float phase;             // 잡음을 읽는 시간축. 빈도가 바뀌어도 끊기지 않게 적분한다.
    private float seed;

    private void Awake()
    {
        cloths = GetComponentsInChildren<Cloth>(true);
        seed = Random.value * 100f;   // 잡음을 읽는 자리를 매번 다르게(같은 장면이 매번 똑같이 출렁이지 않게)
    }

    private void Update()
    {
        // 탄 바이크. 이 컴포넌트는 캐릭터 모델에 붙고, 바이크에 붙는(부모가 바뀌는) 것은 그 위의 탑승 컨트롤러라서 자기 부모로는
        // 알 수 없다. 아직 못 찾았거나 그 바이크에서 내렸으면 다시 찾는다(걷는 동안 한 오브젝트의 부모 검색이라 비용은 작다).
        if (bike == null || !transform.IsChildOf(bike.transform)) bike = GetComponentInParent<TractionBikeController>();

        // 바이크에 탔을 때만, 앞으로 가는 속도에 비례해서.
        float speed = bike != null ? Mathf.Max(0f, bike.ForwardSpeed) : 0f;
        float ratio = speed / 27.8f;
        phase += (baseFrequency + frequencyAt100 * ratio) * Time.deltaTime;

        Vector3 gust = Vector3.zero;
        if (bike != null && ratio > 0.01f)
        {
            // PerlinNoise는 0~1 → −1~1로. 좌우와 위아래는 잡음의 다른 줄을 읽어 서로 따로 움직이게 한다.
            float side = Mathf.PerlinNoise(phase, seed) * 2f - 1f;
            float lift = Mathf.PerlinNoise(seed, phase) * 2f - 1f;
            Transform frame = bike.transform;
            gust = (frame.right * side + frame.up * lift * verticalShare) * (gustAt100 * ratio);
        }

        foreach (Cloth cloth in cloths)
        {
            if (cloth != null) cloth.externalAcceleration = gust;
        }
    }
}
