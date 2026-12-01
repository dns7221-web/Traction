using UnityEngine;

// 추가 생성(19일차): 굴러다니는 물체(드럼통·상자·통나무)를 들이받을 때의 바이크 쪽 처리.
//
// 왜 필요한가: 차체 충돌체는 바닥에서 약 45 cm 위에 있고 앞바퀴보다 짧은 상자다. 그대로 두면 낮은 물체는 차체에 닿지 않고 앞바퀴
// 밑으로 들어가서, 바퀴(아래로 쏘는 레이)가 물체 윗면을 땅으로 읽고 바이크를 쏘아 올린다.
//   1) 바퀴는 물체 레이어를 땅으로 보지 않는다.
//   2) 앞바퀴를 덮는 쐐기(V) 모양 범퍼만 물체와 부딪힌다. 쐐기라서 물체가 앞에 쌓이지 않고 양옆으로 갈라진다. 원래 차체 상자는 물체와
//      부딪히지 않게 한다 — 첫 시험에서 밀려 들어온 드럼통·통나무를 차체 바닥이 올라타고 고꾸라졌다(피치 90°).
//   3) 부딪힌 순간 생긴 회전 중 "더 넘어지는 쪽" 롤, 방향을 트는 요, 앞뒤로 도는 피치와, 옆·위로 튕기는 속도를 줄인다. 울타리
//      스치기(TractionBarrierScrape)와 같은 생각이다. 앞으로 가는 속도를 잃는 것은 손대지 않는다 — 그게 보여 줄 물리(운동량)다.
//
// 범퍼는 실행할 때 붙인다. 콜라이더를 더하면 관성 텐서와 무게중심이 자동으로 다시 계산돼 주행이 달라지므로, 붙이기 전 값을 고정해 둔다.
public class TractionDebrisImpact : MonoBehaviour
{
    // 이름 없는 사용자 레이어. 프로젝트 설정(TagManager)을 바꾸지 않으려고 번호로만 쓴다.
    public const int DebrisLayer = 10;

    [Tooltip("물체에서 떨어진 뒤에도 이 시간(초) 동안 넘어지는 회전을 막는다.")]
    [SerializeField] private float guardSeconds = 0.35f;
    [Tooltip("충돌이 만든 요 회전 중 지우는 비율.")]
    [SerializeField, Range(0f, 1f)] private float yawGuard = 0.95f;
    [Tooltip("충돌이 만든 앞뒤(피치) 회전 중 지우는 비율.")]
    [SerializeField, Range(0f, 1f)] private float pitchGuard = 0.9f;
    [Tooltip("앞뒤로 이 각도(도)보다 기울었으면 수평으로 돌아오는 회전은 지우지 않는다.")]
    [SerializeField] private float levelPitch = 3f;
    [Tooltip("충돌이 만든 옆·위 방향 속도 중 지우는 비율. 앞뒤 방향은 지우지 않는다.")]
    [SerializeField, Range(0f, 1f)] private float sideGuard = 0.8f;
    [Tooltip("쐐기 범퍼가 중심선에서 벌어진 각도(도). 작을수록 뾰족해서 물체가 옆으로 잘 갈라진다.")]
    [SerializeField] private float wedgeAngle = 40f;

    private Rigidbody body;
    private TractionBikeBalance balance;
    private WheelCollider frontWheel;
    private Vector3 preAngular;
    private Vector3 preVelocity;
    private bool hasPre;
    private float lastTouchTime = float.NegativeInfinity;

    // 지금까지 물체가 받은 충격량의 합(N·s). 시험에서 구간마다 읽고 0으로 되돌린다.
    public float ImpulseSum { get; set; }

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        balance = GetComponent<TractionBikeBalance>();
        TractionBikeController controller = GetComponent<TractionBikeController>();

        frontWheel = controller.FrontWheel;

        int mask = 1 << DebrisLayer;
        controller.FrontWheel.excludeLayers |= mask;
        controller.RearWheel.excludeLayers |= mask;

        foreach (Collider own in GetComponents<Collider>()) own.excludeLayers |= mask;

        Vector3 centerOfMass = body.centerOfMass, tensor = body.inertiaTensor;
        Quaternion tensorRotation = body.inertiaTensorRotation;

        // 앞바퀴 앞면에서 차체까지, 바퀴 아래쪽에서 헤드라이트 높이까지. 치수는 앞바퀴 위치와 반지름에서 잡는다.
        Vector3 wheel = transform.InverseTransformPoint(controller.FrontWheel.transform.position);
        float radius = controller.FrontWheel.radius;
        // 수정(20일차): 아래끝을 바닥 밑까지 내린다(물체하고만 부딪히므로 바닥에는 걸리지 않는다). 바닥에서 10 cm 떠 있었더니 앞이 조금만 들려도
        // 통나무가 날 밑으로 들어와 차체를 떠받쳤다.
        float bottom = wheel.y - radius - 0.25f, top = wheel.y + radius + 0.45f;
        float front = wheel.z + radius + 0.08f;
        const float halfWidth = 0.36f, thickness = 0.1f;
        float sideLength = halfWidth / Mathf.Sin(wedgeAngle * Mathf.Deg2Rad);
        for (int side = -1; side <= 1; side += 2)
        {
            GameObject blade = new GameObject("DebrisBumper");
            blade.layer = gameObject.layer;
            blade.transform.SetParent(transform, false);
            // 날의 길이 방향(로컬 z)이 뾰족한 앞끝에서 옆·뒤로 벌어진다.
            blade.transform.localRotation = Quaternion.Euler(0f, 180f - side * wedgeAngle, 0f);
            Vector3 along = blade.transform.localRotation * Vector3.forward;
            blade.transform.localPosition = new Vector3(0f, (bottom + top) * 0.5f, front) + along * (sideLength * 0.5f);
            BoxCollider box = blade.AddComponent<BoxCollider>();
            box.size = new Vector3(thickness, top - bottom, sideLength);
            box.excludeLayers = ~mask;
        }

        body.automaticCenterOfMass = false;
        body.automaticInertiaTensor = false;
        body.centerOfMass = centerOfMass;
        body.inertiaTensor = tensor;
        body.inertiaTensorRotation = tensorRotation;
    }

    private void FixedUpdate()
    {
        if (hasPre && Time.fixedTime - lastTouchTime <= guardSeconds) Guard();
        preAngular = body.angularVelocity;
        preVelocity = body.linearVelocity;
        hasPre = true;
    }

    // 지난 물리 스텝의 회전 변화에서 롤은 목표 린에서 멀어지는 쪽만, 요·피치는 비율만큼 지운다.
    private void Guard()
    {
        Vector3 angular = body.angularVelocity;
        Vector3 delta = angular - preAngular;

        Vector3 forward = transform.forward;
        float roll = Vector3.Dot(delta, forward);
        float deviation = balance != null ? balance.LeanAngle - balance.TargetLeanAngle : 0f;
        if (roll * deviation >= 0f) angular -= forward * roll;

        Vector3 up = balance != null ? balance.SurfaceUp : Vector3.up;
        angular -= up * (Vector3.Dot(delta, up) * yawGuard);
        Vector3 right = Vector3.Cross(up, forward).normalized;
        // 수정(20일차): 들리거나 숙은 차체가 수평으로 돌아오는 회전은 지우지 않는다. 물체를 밀고 가는 동안 계속 이 보호가 걸려서, 통나무에
        // 앞이 들리면 앞을 내리는 중력까지 90%를 지워 앞바퀴가 내려오지 않았다(8번 중 4번, 최대 64° → 고친 뒤 21°).
        float pitchDelta = Vector3.Dot(delta, right);
        float pitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(forward, up), -1f, 1f)) * Mathf.Rad2Deg; // +면 앞이 들림
        bool returning = Mathf.Abs(pitch) > levelPitch && pitchDelta * pitch > 0f;
        if (!returning) angular -= right * (pitchDelta * pitchGuard);
        // 앞바퀴가 이미 떴으면 더 들리는 회전 자체를 없앤다. 남은 회전에 뒷바퀴 구동이 더해져 들린 채로 시소까지 갔다.
        float pitchRate = Vector3.Dot(angular, right);
        if (pitch > levelPitch && pitchRate < 0f && !frontWheel.isGrounded) angular -= right * pitchRate;
        body.angularVelocity = angular;

        // 옆으로 밀리거나 위로 튀는 속도 변화만 줄인다. 앞뒤(진행 방향) 변화는 운동량 그대로 남긴다.
        Vector3 change = body.linearVelocity - preVelocity;
        Vector3 sideways = right * Vector3.Dot(change, right);
        Vector3 upward = up * Mathf.Max(0f, Vector3.Dot(change, up));
        body.linearVelocity -= (sideways + upward) * sideGuard;
    }

    private void OnCollisionEnter(Collision collision) => Touch(collision);

    private void OnCollisionStay(Collision collision) => Touch(collision);

    private void Touch(Collision collision)
    {
        if (collision.collider.gameObject.layer != DebrisLayer) return;
        lastTouchTime = Time.fixedTime;
        ImpulseSum += collision.impulse.magnitude;
    }
}
