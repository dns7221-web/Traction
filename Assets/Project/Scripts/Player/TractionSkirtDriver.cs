using System.Collections.Generic;
using UnityEngine;

// Swings the skirt panels out of the legs' way.
//
// Same cause as the open hands, from the other side. Humanoid retargeting writes the bones the avatar
// maps and nothing else, and this character's 34 skirt bones are not mapped at all — so they hold
// their bind pose forever, a standing cone, while the legs fold forward into it. On foot that never
// showed, because walking keeps the thighs inside the cone; sitting on a bike puts them straight
// through it.
//
// No pose is authored and no angles are typed in. Each panel is told where it hangs and where the
// nearest thigh went, and it follows that thigh by however much it faces it. That keeps working when
// the legs move — walking, mounting, the seated pose — instead of fixing one frame of one clip, and
// it survives a change of character because everything it needs is measured off the rig.
//
// Runs in LateUpdate, after the Animator. Anything earlier is overwritten and looks like a no-op.
// Every bone is returned to its rest rotation first, so a frame's result never depends on the last
// one — nothing here accumulates.
[RequireComponent(typeof(Animator))]
public class TractionSkirtDriver : MonoBehaviour
{
    // Bones are found by name. There is no other handle on them: they are outside the Humanoid
    // avatar, so the Animator cannot name them and no component references them. One substring
    // catches all three families this character ships — Skirt_*, OuterSkirt_*, BackSkirt_*.
    private const string NameMarker = "Skirt";

    [SerializeField, Range(0f, 1f)] private float weight = 1f;
    // How far a panel goes toward lying along the thigh. 1 puts it flat on the leg, which reads as
    // shrink-wrapped; a little short of that leaves the cloth looking draped over it.
    [SerializeField, Range(0f, 1f)] private float follow = 0.8f;
    // How narrowly a panel has to face a thigh before it reacts. Higher keeps the back panels still
    // while the front ones lift, which is what a skirt does when you sit.
    //
    // 1, not the 2 this started at. Squaring was chosen with a standing pose in mind, where the thighs
    // point straight ahead and only the front panels are in the way. Sitting on the bike splays them
    // sideways as well — the measured knee bearing is (0, ±0.47, 0.88) — so the legs come out through
    // the SIDE panels, and those face the thigh at about 0.55. Squaring cut them to 0.30 and left the
    // panels that were actually being penetrated as the ones that barely moved.
    [SerializeField] private float facingSharpness = 1f;

    [Header("진단")]
    // 0보다 크면 방위 판정을 건너뛰고 모든 자락을 이 비율만큼 다리 쪽으로 눕힌다.
    //
    // Follow를 아무리 바꿔도 화면이 그대로일 때, 원인이 "본을 돌리는 배선이 안 돈다"인지
    // "방위 계산이 전부 0을 낸다"인지 갈라내는 스위치다. 이걸 올려서 치마가 움직이면 배선은
    // 정상이고 방위 계산이 범인이다.
    [SerializeField, Range(0f, 1f)] private float debugFollowAll;

    // 추가 생성(14일차): 바이크 차체 밀어내기.
    // 다리만 피하던 자락이 바이크에 앉으면 차체(안장 옆, 탱크, 프레임)를 뚫고 들어갔다. 자락은 다리를 따라 앞·옆으로
    // 벌어지는데, 그 자리에 차체가 있기 때문이다. 옷 시뮬레이션에서 흔히 쓰는 "충돌체 밖으로 밀어내기"를 한다.
    // 충돌체를 손으로 배치하지 않고, 바이크 메시에서 "앞뒤·높이 칸마다 차체가 좌우로 얼마나 넓은지"(폭 지도)를 한 번 재
    // 둔다. 자락 끝이 그 폭 안으로 들어가면 바깥쪽으로 돌려 폭 + 여유만큼 밖에 놓는다.
    [Header("바이크 차체 밀어내기")]
    [SerializeField] private bool avoidBike = true;
    [Tooltip("차체 표면에서 자락을 띄우는 거리(m). 옷 두께만큼 둔다.")]
    [SerializeField] private float bikeClearance = 0.03f;
    [Tooltip("폭 지도의 칸 크기(m). 작을수록 차체 모양을 잘 따르지만 처음 잴 때 오래 걸린다.")]
    [SerializeField] private float bikeCell = 0.03f;
    [Tooltip("한 자락을 차체 밖으로 돌리는 최대 각도(도). 지도가 틀렸을 때 자락이 뒤집히는 것을 막는다.")]
    [SerializeField] private float maxBikePush = 70f;

    // 추가 생성(18일차): 치마 흔들림(본 스프링).
    // 지금까지 치마는 다리를 피하고 차체 밖으로 밀리기만 해서, 시속 100 km로 달려도 가만히 서 있었다. 머리카락처럼 내장 Cloth를
    // 걸지 않고 본마다 스프링을 직접 계산하는 이유는 두 가지다.
    //   1) 치마 안팎 두 겹(Skirt·Skirt_Inside)이 같은 본 18개를, 뒷자락 두 겹(BackSkirt_Tile·BackSkirt_Inside)과 상의 아랫단
    //      (ClothOuter)이 같은 본 16개를 같이 쓴다. Cloth는 메시마다 따로 시뮬레이션해서 겹끼리 벌어지거나 서로 뚫는다.
    //      본을 흔들면 그 본에 물린 메시가 전부 같이 움직인다.
    //   2) 차체 밀어내기(폭 지도)는 흔든 "뒤에" 걸어야 흔들림이 탱크를 뚫지 않는다. Cloth 충돌체는 구·캡슐뿐이라 폭 지도를 못 옮긴다.
    // 유니티에는 내장 스프링 본이 없고, Animation Rigging의 Damped Transform은 애니메이션 단계에서 돌아서 이 컴포넌트가
    // LateUpdate에서 본을 되돌릴 때 지워진다. 계산은 VRM 스프링 본처럼 "자락 끝 한 점"을 시뮬레이션하고 본을 그쪽으로 돌린다.
    // 수정(18일차, 사용자 주행 뒤): 처음 값(1.5 Hz, 감쇠 0.25, 35°, 맞바람 8, 물결 3)은 두 가지로 이상했다.
    //   1) 출발할 때 양쪽 자락이 클래커 장난감처럼 부딪히고 튕기기를 계속했다. 감쇠 0.25는 반 번 흔들릴 때마다 44%만 남기고, 자락이
    //      위·아래 두 마디라 아래 마디가 위 마디에 끌려 채찍처럼 휘둘린다(마디마다 35°라 밑단은 70°까지). 게다가 달릴 때 좌우 물결
    //      진동수(약 1.26 Hz)가 고유 진동수 1.5 Hz 가까이라 감쇠 0.25에서는 공진으로 두 배쯤 커졌다.
    //   2) 달리면 뒷자락이 날개처럼 옆으로 벌어졌다. 맞바람 8 m/s²가 뒷자락을 뒤로 35°까지 밀면 안장 꼬리 안으로 들어가고, 차체
    //      밀어내기는 옆으로만 밀어 내서 양옆으로 벌어졌다.
    // 그래서 감쇠를 0.7로(한 번 살짝 넘어갔다 멈춤, 공진 없음), 진동수를 1.2 Hz로(크고 느리게), 최대 각도를 20°로, 맞바람을 2.5로,
    // 물결을 1.5로 낮췄다. 씬에는 이 값들이 저장된 적이 없어서(새 필드) 기본값을 바꾸면 바로 적용된다.
    // 수정(19일차): 최대 각도 20° → 6°. 코너에서 뒷자락이 날개처럼 벌어지는 원인을 Play에서 한 프레임씩 껐다 켜며 나눠 보니 차체 밀어내기가
    // 아니라 흔들림이었다(흔들림만 끄면 얌전히 붙고, 밀어내기만 끄면 그대로 벌어짐). 6°로 낮추면 벌어지지 않고 뒤로 흐른다.
    // 1.2 Hz 스프링은 8 m/s²에 약 14 cm(a/ω²) 밀려서, 20°에서는 코너 내내 한계에 붙어 있었을 것으로 본다(계산).
    // 바로 위 설명의 "위·아래 두 마디"는 긴 뒷자락(OuterSkirt_Back)에만 맞다. 나머지는 관절이 하나이고, 끝 본은 자식이 없어 구동되지 않는다.
    [Header("흔들림(본 스프링)")]
    [SerializeField] private bool sway = true;
    [Tooltip("자락이 제자리(다리·차체 처리 뒤 자세)로 돌아오는 진동수(Hz). 낮을수록 크고 느리게 흔들린다.")]
    [SerializeField] private float swayHz = 1.2f;
    [Tooltip("감쇠비. 0에 가까울수록 오래 출렁이고, 1이면 출렁임 없이 돌아온다.")]
    [SerializeField, Range(0f, 1f)] private float swayDamping = 0.7f;
    [Tooltip("자락이 제자리에서 벗어날 수 있는 최대 각도(도). 다리에 얹힌 자락은 얹힌 만큼 줄어든다. 관절마다 따로 받으므로 관절이 둘인 긴 뒷자락은 두 배까지 간다(짧은 치마는 관절이 하나).")]
    [SerializeField] private float maxSwayAngle = 6f;
    [Tooltip("시속 100 km에서 자락 끝을 뒤로 미는 맞바람 가속도(m/s²). 속도에 비례하고 시속 150 km에서 묶는다. 크면 뒷자락이 안장 꼬리로 밀려 날개처럼 벌어진다.")]
    [SerializeField] private float swayHeadwindAt100 = 2.5f;
    [Tooltip("시속 100 km에서 좌우 물결 가속도(m/s²). 자락마다 몸 둘레 방위만큼 위상이 밀려 치마를 따라 물결이 돈다.")]
    [SerializeField] private float swayWaveAt100 = 1.5f;
    [Tooltip("서 있을 때 좌우 물결 진동수(Hz).")]
    [SerializeField] private float swayWaveBaseHz = 0.5f;
    [Tooltip("시속 100 km에서 더해지는 좌우 물결 진동수(Hz).")]
    [SerializeField] private float swayWaveHzAt100 = 0.7f;
    [Tooltip("바이크 속도로 설명되지 않는 이동이 한 프레임에 이만큼(m)을 넘으면 순간이동으로 보고 흔들림을 지운다.")]
    [SerializeField] private float swayTeleportDistance = 1f;

    // 추가 생성(18일차): 흔들림 상태 — 자락마다 끝 점의 위치·속도(월드)와 지난 프레임의 "제자리" 끝 위치.
    private Vector3[] swayTip;
    private Vector3[] swayVelocity;
    private Vector3[] swayLastPosed;
    private bool swayReady;
    private float swayWavePhase;
    private TractionBikeController swayBike;
    private Rigidbody swayBody;

    private Transform hips;
    private Transform[] thighs;
    private Transform[] knees;
    private Panel[] panels;
    // The body's up axis, in hips-local space. Measured from the spine rather than assumed to be the
    // hips' local Y, which differs per rig.
    private Vector3 bodyUp = Vector3.up;

    private struct Panel
    {
        public Transform Bone;
        public Quaternion RestLocalRotation;
        // Bone -> child, in hips space. Where the panel hangs when nothing disturbs it.
        public Vector3 RestDirection;
        // Which way round the body this panel sits, horizontal only. Taken from the bone's position
        // rather than its direction: a panel hangs straight down, so its direction says nothing about
        // whether it is the front panel or the back one.
        public Vector3 Facing;
    }

    private void Awake()
    {
        Animator animator = GetComponent<Animator>();
        hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        Transform spine = animator.GetBoneTransform(HumanBodyBones.Spine);

        Transform thighL = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        Transform thighR = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        Transform kneeL = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        Transform kneeR = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);

        if (hips == null || thighL == null || thighR == null || kneeL == null || kneeR == null)
        {
            Debug.LogWarning("[Traction] 치마 구동에 필요한 골반·다리 본을 찾지 못했다. 비활성화한다.");
            enabled = false;
            return;
        }

        thighs = new[] { thighL, thighR };
        knees = new[] { kneeL, kneeR };

        if (spine != null)
        {
            Vector3 up = hips.InverseTransformDirection(spine.position - hips.position);
            if (up.sqrMagnitude > 1e-8f) bodyUp = up.normalized;
        }

        panels = CollectPanels();
        if (panels.Length == 0)
        {
            Debug.LogWarning("[Traction] 치마 본을 찾지 못했다(이름에 'Skirt'가 들어가고 자식이 있는 것). " +
                             "비활성화한다.");
            enabled = false;
            return;
        }

        ReportSkinning();

        // 추가 생성(18일차): 흔들림 상태 배열. 첫 LateUpdate에서 제자리로 채운다(swayReady).
        swayTip = new Vector3[panels.Length];
        swayVelocity = new Vector3[panels.Length];
        swayLastPosed = new Vector3[panels.Length];
    }

    // 찾은 본이 실제로 메시를 움직이는지 확인한다.
    //
    // 이름이 본처럼 생겼다고 스킨 웨이트를 받는 건 아니다. 치마가 골반 본에만 물려 있고 Skirt_*는
    // 껍데기로만 남아 있는 리그도 흔한데, 그러면 이 컴포넌트는 정상 동작하면서 화면은 하나도 안
    // 바뀐다 — "돌긴 도는데 아무 일도 안 일어나는" 실패 방식이고, 원인을 로직에서 찾게 만든다.
    //
    // SkinnedMeshRenderer.bones가 곧 답이다. 거기 없는 본은 무슨 짓을 해도 메시에 안 닿는다.
    private void ReportSkinning()
    {
        HashSet<Transform> skinned = new HashSet<Transform>();
        foreach (SkinnedMeshRenderer renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            foreach (Transform bone in renderer.bones)
            {
                if (bone != null) skinned.Add(bone);
            }
        }

        int driven = 0;
        foreach (Panel panel in panels)
        {
            if (skinned.Contains(panel.Bone)) driven++;
        }

        string sample = panels.Length > 0 ? panels[0].Bone.name : "-";
        if (driven == 0)
        {
            Debug.LogWarning($"[Traction] 치마 본 {panels.Length}개를 찾았지만 " +
                             "그중 메시에 물린 것이 하나도 없다. 이 본들은 돌려도 옷이 안 움직인다 — " +
                             "치마가 골반 본에만 스킨돼 있다는 뜻이고, 본을 돌리는 방식으로는 못 고친다.");
            enabled = false;
            return;
        }

        Debug.Log($"[Traction] 치마 본 {panels.Length}개 (메시에 물린 것 {driven}개). 예: '{sample}'. " +
                  $"몸 위쪽 축 {bodyUp}");
    }

    // Rest data is read here, before anything has animated: skirt bones are untouched by the
    // retarget, so their local rotations at Awake are the bind pose by definition.
    private Panel[] CollectPanels()
    {
        List<Panel> found = new List<Panel>();

        foreach (Transform bone in GetComponentsInChildren<Transform>(true))
        {
            if (!bone.name.Contains(NameMarker)) continue;
            // Tips have nothing to point, and mesh nodes that happen to be named after the skirt
            // have no children either — this drops both.
            if (bone.childCount == 0) continue;

            Vector3 direction = hips.InverseTransformDirection(bone.GetChild(0).position - bone.position);
            if (direction.sqrMagnitude < 1e-8f) continue;

            Vector3 offset = hips.InverseTransformPoint(bone.position);
            Vector3 facing = Horizontal(offset);
            // A panel sitting on the body's centre line has no side to face. It still hangs, so it
            // stays in the list with the facing of its own hang direction as a fallback.
            if (facing.sqrMagnitude < 1e-6f) facing = Horizontal(direction);
            if (facing.sqrMagnitude < 1e-6f) continue;

            found.Add(new Panel
            {
                Bone = bone,
                RestLocalRotation = bone.localRotation,
                RestDirection = direction.normalized,
                Facing = facing.normalized,
            });
        }

        return found.ToArray();
    }

    private void LateUpdate()
    {
        // Reset first, always. These bones are ours alone — nothing else writes them — so last
        // frame's result is still sitting there, and applying on top of it would wind the skirt up
        // a little more every frame.
        for (int i = 0; i < panels.Length; i++)
        {
            panels[i].Bone.localRotation = panels[i].RestLocalRotation;
        }

        if (weight <= 0.001f) return;

        // Where each leg went, and which way round the body it points now. The knee gives both: its
        // direction from the hip is the thigh, and its horizontal offset is the side it swung to,
        // which is what separates the left-front panels from the right-front ones.
        Vector3[] legDirections = new Vector3[thighs.Length];
        Vector3[] legFacings = new Vector3[thighs.Length];
        for (int i = 0; i < thighs.Length; i++)
        {
            Vector3 direction = hips.InverseTransformDirection(knees[i].position - thighs[i].position);
            legDirections[i] = direction.sqrMagnitude > 1e-8f ? direction.normalized : Vector3.zero;

            Vector3 facing = Horizontal(hips.InverseTransformPoint(knees[i].position));
            legFacings[i] = facing.sqrMagnitude > 1e-6f ? facing.normalized : Vector3.zero;
        }

        foreach (Panel panel in panels)
        {
            ApplyPanel(panel, legDirections, legFacings);
        }

        // 추가 생성(18일차): 탄 바이크(걸을 때는 null). 흔들림과 차체 밀어내기가 같이 쓴다.
        TractionBikeController bike = GetComponentInParent<TractionBikeController>();

        // 추가 생성(18일차): 다리를 따라 벌린 자세를 제자리로 삼아 흔든다. 차체 밀어내기보다 먼저 해야 흔들림이 탱크를 뚫지 않는다.
        if (sway) Sway(bike, legDirections, legFacings);

        // 추가 생성(14일차): 다리를 따라 벌린 다음 차체 밖으로 민다. 순서가 반대면 다리 따라가기가 밀어낸 자락을 다시 차체로 넣는다.
        if (avoidBike) PushOutOfBike(bike); // 수정(18일차): 바이크를 LateUpdate에서 한 번 찾아 넘긴다.
    }

    // 추가 생성(18일차): 자락 끝 한 점을 질량-스프링-댐퍼로 움직이고, 본을 그 점 쪽으로 돌린다(필드 머리 주석).
    // 목표는 "다리·차체 처리 뒤 자세"의 끝 위치다. 그 자세가 움직인 속도와 자락 끝 속도의 차이에 감쇠를 걸어서, 바이크가 시속
    // 100 km로 달려도 그 자체로는 아무 힘이 안 생기고 속도가 "바뀔 때"(제동·가속·코너·덜컹임)만 자락이 뒤처지거나 앞서 나간다 — 관성이다.
    // 바람(뒤로 미는 맞바람 + 좌우 물결)은 머리카락(TractionClothWind)과 같은 생각으로, 실제 항력이 아니라 화면에서 읽히는 바람이다.
    // 패널은 부모부터 들어 있어서(CollectPanels) 위쪽 자락을 돌린 뒤 아래쪽 자락은 이미 옮겨진 자리에서 계산한다.
    private void Sway(TractionBikeController bike, Vector3[] legDirections, Vector3[] legFacings)
    {
        float dt = Time.deltaTime;
        if (dt <= 0f) return; // 일시정지: 흔들림 없이 다리·차체 처리 자세 그대로 둔다.

        // 탄 바이크가 바뀌면 Rigidbody를 다시 찾는다(매 프레임 GetComponent를 부르지 않게).
        if (bike != swayBike)
        {
            swayBike = bike;
            swayBody = bike != null ? bike.GetComponent<Rigidbody>() : null;
        }

        // 바람은 탄 바이크 기준이다. 걸을 때는 0이고 관성만 남는다.
        Vector3 bodyVelocity = swayBody != null ? swayBody.linearVelocity : Vector3.zero;
        float speedFactor = swayBody != null ? Mathf.Min(bodyVelocity.magnitude / (100f / 3.6f), 1.5f) : 0f;
        Vector3 back = bike != null ? -bike.transform.forward : Vector3.zero;
        Vector3 side = bike != null ? bike.transform.right : Vector3.zero;

        // 위상을 누적한다 — 속도에 따라 진동수가 바뀌어도 sin(2π·f·t)처럼 위상이 튀지 않는다.
        swayWavePhase = Mathf.Repeat(swayWavePhase + 2f * Mathf.PI * (swayWaveBaseHz + swayWaveHzAt100 * speedFactor) * dt,
                                     2f * Mathf.PI);
        // 물결 세기는 유니티 내장 PerlinNoise로 0.6~1배 사이를 천천히 오간다 — 늘 같은 크기면 기계처럼 보인다.
        float waveAmount = 0.6f + 0.4f * Mathf.PerlinNoise(Time.time * 0.3f, 0.5f);

        float omega = 2f * Mathf.PI * swayHz;
        float stiffness = omega * omega;
        float damping = 2f * swayDamping * omega;

        // 추가 생성(18일차, 사용자 주행 뒤): 몸 기준 "아래"에서 벗어난 중력 = 중력 + g·(몸 위쪽). 제자리 자세는 몸이 서 있을 때
        // 중력이 몸 아래로 당기는 모양이라 그 몫은 이미 들어 있고, 몸이 기울었을 때 생기는 차이만 더한다. 이게 없으면 코너에서
        // 바깥쪽 관성(제자리가 안쪽으로 가속하는 것)만 남아, 린 40° 코너에서 횡가속도 약 8 m/s²가 전부 자락을 바깥으로 던졌다
        // (뒷자락이 날개처럼 펼쳐짐). 실제로는 기울어 도는 바이크에서 원심력과 중력의 합이 몸 아래를 향해 둘이 지워진다 —
        // 바이크가 기우는 이유와 같다. 선 채로 기울면(넘어지는 중, 세워 둔 바이크) 자락이 땅 쪽으로 처지는 것도 이 항이 한다.
        // 수정(18일차, 사용자 주행 뒤 두 번째): 위 식(중력 + g·몸 위쪽)은 앞뒤 성분까지 넣어서 틀렸다. 탄 자세는 골반이 앞으로 숙여져
        // 있어 몸 기준 "아래"와 실제 아래의 차이가 앞쪽으로 g·sin(숙인 각도), 약 6 m/s²였다 — 뒷자락을 늘 엉덩이 쪽으로 밀어서
        // 엉덩이가 치마 밖으로 비져나왔다. 제자리 자세가 이미 앉은 모양을 갖고 있으니, 지울 것은 코너의 좌우 성분뿐이다. 그래서 탄
        // 바이크의 좌우 축으로 본 중력만 쓴다(바이크가 서 있으면 0, 기울면 안쪽으로 g·sin 린). 걸을 때는 쓰지 않는다.
        Vector3 gravityOffBody = bike != null
            ? Vector3.Dot(Physics.gravity, bike.transform.right) * bike.transform.right
            : Vector3.zero;
        // 프레임이 크게 끊기면(0.1초 넘게, 메뉴를 여는 순간 등) 적분이 불안정해지므로 순간이동처럼 지운다.
        bool reset = !swayReady || dt > 0.1f;

        for (int i = 0; i < panels.Length; i++)
        {
            Transform bone = panels[i].Bone;
            Vector3 root = bone.position;
            Vector3 posed = bone.GetChild(0).position;
            Vector3 posedDirection = posed - root;
            float length = posedDirection.magnitude;
            if (length < 1e-4f) continue;

            // 순간이동: 바이크 속도로 설명되지 않는 이동(리스폰·재시작·세우기·타기)은 관성으로 읽지 않고 제자리에서 다시 시작한다.
            Vector3 unexplained = posed - swayLastPosed[i] - bodyVelocity * dt;
            if (reset || unexplained.sqrMagnitude > swayTeleportDistance * swayTeleportDistance)
            {
                swayTip[i] = posed;
                swayVelocity[i] = bodyVelocity;
                swayLastPosed[i] = posed;
                continue;
            }

            Vector3 posedVelocity = (posed - swayLastPosed[i]) / dt;
            swayLastPosed[i] = posed;

            // 다리에 얹힌 자락일수록 덜 흔든다. 앞자락은 앉으면 허벅지 위에 얹히고 맞바람에 눌려 있어야 맞다 — 그대로 흔들면
            // 다리를 뚫는다(다리와는 충돌을 따로 계산하지 않는다).
            TryGetInfluence(panels[i], legDirections, legFacings, out float onLeg, out _);
            float freedom = 1f - onLeg * follow * weight;

            // 몸 둘레 방위(골반 기준 수평)를 위상으로 써서, 물결이 치마를 따라 돈다.
            float panelPhase = Mathf.Atan2(panels[i].Facing.x, panels[i].Facing.z);
            Vector3 wind = (back * swayHeadwindAt100
                            + side * (swayWaveAt100 * waveAmount * Mathf.Sin(swayWavePhase + panelPhase))) * (speedFactor * freedom);

            // 반암시적 오일러(속도 먼저, 위치 나중). 감쇠는 "제자리가 움직이는 속도"에 대한 상대 속도에만 건다.
            // 수정(18일차): 몸 기준에서 벗어난 중력(gravityOffBody, 바이크 좌우 성분만)을 더한다(위 주석).
            Vector3 acceleration = stiffness * (posed - swayTip[i]) - damping * (swayVelocity[i] - posedVelocity) + wind + gravityOffBody;
            Vector3 predicted = swayTip[i] + (swayVelocity[i] + acceleration * dt) * dt;

            // 길이는 본 길이 그대로, 방향은 제자리에서 최대 각도 안으로 묶는다.
            Vector3 direction = predicted - root;
            if (direction.sqrMagnitude < 1e-8f) direction = posedDirection;
            float limit = maxSwayAngle * freedom;
            float angle = Vector3.Angle(posedDirection, direction);
            if (angle > limit && angle > 1e-3f)
            {
                direction = Vector3.Slerp(posedDirection.normalized, direction.normalized, limit / angle);
            }
            Vector3 next = root + direction.normalized * length;

            // 추가 생성(18일차, 사용자 주행 뒤 두 번째): 몸 안쪽으로는 제자리보다 들어가지 않는다. 몸(엉덩이·허벅지)과 충돌은 따로
            // 계산하지 않아서, 제동 때 관성으로 뒷자락이 앞으로 쏠리면 엉덩이가 치마를 뚫고 나왔다. 제자리 모양(다리·차체 처리 뒤)을
            // 몸 쪽 한계로 쓴다 — 자락이 몸 둘레에서 바깥을 향하는 방향(Facing)으로 본 이동이 음수면 그만큼 되돌린다. 바깥·옆으로는 그대로 흔들린다.
            Vector3 outward = hips.TransformDirection(panels[i].Facing).normalized;
            float inward = Vector3.Dot(next - posed, outward);
            if (inward < 0f)
            {
                next -= inward * outward;
                next = root + (next - root).normalized * length;
            }

            // 묶은 뒤의 실제 이동으로 속도를 다시 잡는다(위치 기반 제약에서 흔히 쓰는 방식). 묶인 방향으로 쌓인 속도가 남지 않는다.
            swayVelocity[i] = (next - swayTip[i]) / dt;
            swayTip[i] = next;

            bone.rotation = Quaternion.FromToRotation(posedDirection, next - root) * bone.rotation;
        }

        swayReady = true;
    }

    // 추가 생성(14일차): 탄 바이크의 폭 지도. 라이더는 탈 때 바이크의 안장 소켓 아래로 붙으므로 부모에서 찾는다.
    // 바이크가 바뀌면(다른 바이크에 타면) 새로 잰다.
    private TractionBikeController widthBike;
    private float[,] widthMap;     // [앞뒤 칸, 높이 칸] = 그 칸에서 차체의 |x| 최댓값(바이크 로컬, m). 0이면 차체 없음.
    private Vector3 widthOrigin;   // 지도 (0, 0) 칸의 바이크 로컬 (z, y) 시작점. x는 쓰지 않는다.

    // 수정(18일차): 탄 바이크를 LateUpdate에서 찾아 넘겨받는다(흔들림과 같이 쓴다). 예전에는 여기서 GetComponentInParent를 불렀다.
    private void PushOutOfBike(TractionBikeController bike)
    {
        if (bike == null) return;   // 걷는 중
        if (bike != widthBike)
        {
            widthBike = bike;
            BuildWidthMap(bike);
        }
        if (widthMap == null) return;

        Transform frame = bike.transform;
        // 패널은 부모부터 들어 있다(GetComponentsInChildren 순서). 부모를 돌린 뒤 자식을 보므로 자식은 이미 옮겨진 자리에서 판단한다.
        foreach (Panel panel in panels)
        {
            Transform bone = panel.Bone;
            Vector3 tip = bone.GetChild(0).position;
            Vector3 local = frame.InverseTransformPoint(tip);
            float width = WidthAt(local.z, local.y);
            if (width <= 0f) continue;
            float limit = width + bikeClearance;
            if (Mathf.Abs(local.x) >= limit) continue;

            // 어느 쪽으로 밀지는 자락 뿌리가 바이크 중심선의 어느 쪽에 매달려 있는지로 정한다(끝은 이미 반대쪽으로 넘어갔을 수 있다).
            float side = Mathf.Sign(frame.InverseTransformPoint(bone.position).x);
            if (side == 0f) side = Mathf.Sign(local.x);
            if (side == 0f) continue;

            Vector3 wanted = frame.TransformPoint(new Vector3(side * limit, local.y, local.z));
            Vector3 from = tip - bone.position, to = wanted - bone.position;
            if (from.sqrMagnitude < 1e-8f || to.sqrMagnitude < 1e-8f) continue;
            Quaternion push = Quaternion.FromToRotation(from, to);
            push.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > maxBikePush) push = Quaternion.AngleAxis(maxBikePush, axis);
            bone.rotation = push * bone.rotation;
        }
    }

    private float WidthAt(float z, float y)
    {
        int iz = Mathf.FloorToInt((z - widthOrigin.z) / bikeCell);
        int iy = Mathf.FloorToInt((y - widthOrigin.y) / bikeCell);
        if (iz < 0 || iy < 0 || iz >= widthMap.GetLength(0) || iy >= widthMap.GetLength(1)) return 0f;
        return widthMap[iz, iy];
    }

    // 바이크 메시(라이더 제외)의 삼각형을 칸 크기보다 촘촘히 찍어, 칸마다 좌우로 가장 바깥인 |x|를 남긴다.
    // 정점만 쓰지 않는 이유: 탱크 옆면 같은 넓은 면은 정점이 테두리에만 있어서, 가운데 칸이 "차체 없음"으로 비면 자락이 그
    // 구멍으로 들어간다. 범위는 안장 앞뒤 0.8 m, 아래 0.8 m ~ 위 0.3 m — 자락이 닿을 수 있는 곳만 잰다.
    // 탈 때 한 번만 하므로(바이크가 바뀔 때만) 매 프레임 비용은 칸 하나를 읽는 것뿐이다.
    private void BuildWidthMap(TractionBikeController bike)
    {
        Transform frame = bike.transform;
        Vector3 seat = frame.InverseTransformPoint(bike.SeatAnchor.position);
        widthOrigin = new Vector3(0f, seat.y - 0.8f, seat.z - 0.8f);
        int nz = Mathf.CeilToInt(1.6f / bikeCell), ny = Mathf.CeilToInt(1.1f / bikeCell);
        widthMap = new float[nz, ny];
        float maxZ = widthOrigin.z + nz * bikeCell, maxY = widthOrigin.y + ny * bikeCell;

        int triangles = 0;
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>())
        {
            if (filter.transform.IsChildOf(transform)) continue;   // 탄 라이더 자신
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable) continue;

            Matrix4x4 toBike = frame.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Vector3[] v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = toBike.MultiplyPoint3x4(v[i]);
            int[] t = mesh.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                // 범위 밖 삼각형은 건너뛴다(바퀴 앞쪽, 핸들 위 등).
                if (Mathf.Max(a.z, b.z, c.z) < widthOrigin.z || Mathf.Min(a.z, b.z, c.z) > maxZ) continue;
                if (Mathf.Max(a.y, b.y, c.y) < widthOrigin.y || Mathf.Min(a.y, b.y, c.y) > maxY) continue;
                triangles++;
                float edge = Mathf.Max(Vector3.Distance(a, b), Vector3.Distance(b, c), Vector3.Distance(c, a));
                int n = Mathf.Clamp(Mathf.CeilToInt(edge / (bikeCell * 0.5f)), 1, 64);
                for (int p = 0; p <= n; p++)
                {
                    for (int q = 0; q <= n - p; q++)
                    {
                        Vector3 point = a + (b - a) * ((float)p / n) + (c - a) * ((float)q / n);
                        int iz = Mathf.FloorToInt((point.z - widthOrigin.z) / bikeCell);
                        int iy = Mathf.FloorToInt((point.y - widthOrigin.y) / bikeCell);
                        if (iz < 0 || iy < 0 || iz >= nz || iy >= ny) continue;
                        float x = Mathf.Abs(point.x);
                        if (x > widthMap[iz, iy]) widthMap[iz, iy] = x;
                    }
                }
            }
        }
        Debug.Log($"[Traction] 치마 밀어내기용 바이크 폭 지도 — '{bike.name}', 삼각형 {triangles}개, 칸 {nz}×{ny}({bikeCell * 100f:0} cm)");
    }

    // 이 자락이 어느 다리를, 얼마나 따라가야 하는지.
    //
    // 둘을 섞지 않고 가장 강한 쪽 하나를 쓴다. 앞 중앙 자락이 양쪽에서 반반씩 당겨지면 결국
    // 아래로 되돌아가서, 정작 제일 관통이 심한 자락이 안 움직인다.
    private bool TryGetInfluence(Panel panel, Vector3[] legDirections, Vector3[] legFacings,
        out float best, out Vector3 target)
    {
        best = 0f;
        target = Vector3.zero;

        for (int i = 0; i < legDirections.Length; i++)
        {
            if (legFacings[i] == Vector3.zero || legDirections[i] == Vector3.zero) continue;

            float facing = Vector3.Dot(panel.Facing, legFacings[i]);
            // 진단 모드에서는 방위 판정을 건너뛴다. 자락이 어느 쪽을 보든 무조건 따라가게 해서,
            // "배선이 안 도는 것"과 "방위 계산이 0을 내는 것"을 갈라낸다.
            float influence = debugFollowAll > 0f
                ? debugFollowAll
                : (facing <= 0f ? 0f : Mathf.Pow(facing, facingSharpness));

            if (influence > best)
            {
                best = influence;
                target = legDirections[i];
            }
        }

        return best > 0.001f && target != Vector3.zero;
    }

    private void ApplyPanel(Panel panel, Vector3[] legDirections, Vector3[] legFacings)
    {
        if (!TryGetInfluence(panel, legDirections, legFacings, out float best, out Vector3 target)) return;

        // Toward the thigh, never past it. Slerp because these are directions — lerping shortens the
        // vector as the two diverge, which would make the panel visibly retract toward the hip.
        Vector3 wanted = Vector3.Slerp(panel.RestDirection, target, best * follow * weight);

        // Applied as the rotation from where the panel currently points to where it should. The bone
        // is already at rest, so "currently" is the rest direction.
        Quaternion turn = Quaternion.FromToRotation(
            hips.TransformDirection(panel.RestDirection),
            hips.TransformDirection(wanted));
        panel.Bone.rotation = turn * panel.Bone.rotation;
    }

    private Vector3 Horizontal(Vector3 v) => v - bodyUp * Vector3.Dot(v, bodyUp);

    // 자락별 방위 정렬을 그대로 찍는다. Play 중 컴포넌트 헤더를 우클릭해서 실행한다.
    //
    // 화면만 보고 "안 움직인다"에서 원인으로 가는 길이 없어서 넣었다. 여기 찍히는 dot 값이
    // 전부 0 근처면 자락과 다리의 방위가 같은 평면에서 비교되고 있지 않다는 뜻이고, 그건
    // 수평면을 정하는 bodyUp이 틀렸다는 신호다.
    [ContextMenu("Log Panel Influences")]
    private void LogInfluences()
    {
        if (panels == null || panels.Length == 0)
        {
            Debug.Log("[Traction] 치마 자락이 없다. Play 중에 실행할 것.");
            return;
        }

        Vector3 kneeFacingL = Horizontal(hips.InverseTransformPoint(knees[0].position));
        Vector3 kneeFacingR = Horizontal(hips.InverseTransformPoint(knees[1].position));
        string report = $"[Traction] 치마 방위 진단 — bodyUp {bodyUp}, " +
                        $"왼무릎 방위 {kneeFacingL.normalized} (크기 {kneeFacingL.magnitude:F3}), " +
                        $"오른무릎 방위 {kneeFacingR.normalized} (크기 {kneeFacingR.magnitude:F3})";

        foreach (Panel panel in panels)
        {
            float dotL = Vector3.Dot(panel.Facing, kneeFacingL.normalized);
            float dotR = Vector3.Dot(panel.Facing, kneeFacingR.normalized);
            report += $"\n  {panel.Bone.name,-26} 방위 {panel.Facing} " +
                      $"dot 좌 {dotL:F2} 우 {dotR:F2}";
        }

        Debug.Log(report);
    }
}
