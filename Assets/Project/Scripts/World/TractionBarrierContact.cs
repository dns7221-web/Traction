using UnityEngine;

// 추가 생성(14일차): 차체가 울타리(TrackBarrier 레이어)에 닿은 것을 물리 스텝 단위로 모으는 측정용 컴포넌트.
//
// 직접 탈 때 "울타리에 붙어서 안 떨어진다"가 매번 일어나는데, 지금까지의 기록은 중심선에서의 거리로만 벽 근처를 추정했다.
// 그래서 실제로 닿았는지, 닿은 채 벽 쪽으로 계속 파고드는지, 차체의 어느 부분이 닿았는지를 알 수 없었다.
// 충돌은 유니티 내장 OnCollisionEnter/Stay로 받는다 — 접촉점·법선·충격량을 물리 엔진이 이미 계산해 주므로 직접 레이를 쏠 필요가 없다.
//
// 바이크(Rigidbody가 달린 오브젝트)에 붙어야 한다. 유니티는 자식 콜라이더의 충돌도 Rigidbody 쪽 OnCollision으로 알려 준다.
// 기록(TractionRideTrace)은 바이크 밖의 측정 오브젝트에서 돌아 충돌 콜백을 직접 받을 수 없어서, 여기서 모았다가 스텝마다
// Consume으로 넘긴다. 측정 도구(완주 테스트·직접 주행 기록기)가 실행 중에 붙이므로 씬에 넣어 둘 필요는 없다.
//
// 바퀴(BikeWheel 레이어)는 12일차에 울타리와의 충돌을 껐으므로 여기 잡히는 것은 차체·라이더 쪽 콜라이더다.
public class TractionBarrierContact : MonoBehaviour
{
    // 물리 스텝 하나 동안의 울타리 접촉 요약.
    public struct Step
    {
        public bool touching;
        // 바이크 쪽에서 닿은 콜라이더 이름(여러 개면 충격량이 가장 큰 것).
        public string part;
        // 접촉 법선의 Y 크기(0 = 세워진 벽면에 옆으로 닿음, 1 = 위에 올라탐). 법선 방향 규약을 따지지 않으려고 크기만 남긴다.
        public float normalY;
        // 이번 스텝의 충격량 합(N·s). 스치면 작고, 부딪치면 크다.
        public float impulse;
        // 차체가 벽면에 수직으로(벽 쪽으로) 움직이는 수평 속도(m/s). + = 벽으로 파고드는 중, − = 벽에서 멀어지는 중.
        // 벽을 따라 달리는 속도는 들어가지 않는다(Collect의 수정 주석).
        public float pushSpeed;
    }

    private Rigidbody body;
    private int barrierLayer = -1;
    private Step current;
    // 이번 스텝에서 가장 큰 충격량. part를 고를 때 쓴다.
    private float strongest;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        barrierLayer = LayerMask.NameToLayer(TractionBikeController.BarrierLayerName);
        if (barrierLayer < 0)
        {
            Debug.LogWarning($"[Traction] '{TractionBikeController.BarrierLayerName}' 레이어가 없어 울타리 접촉을 기록하지 못한다 — " +
                             "Tools → Traction → 트랙·지형 → Apply Barrier Layers를 먼저 실행할 것.");
        }
    }

    private void OnCollisionEnter(Collision collision) => Collect(collision);

    private void OnCollisionStay(Collision collision) => Collect(collision);

    // 한 스텝에 울타리 조각 여러 개와 닿으면 콜백이 여러 번 온다. 충격량은 더하고, 나머지는 가장 세게 닿은 쪽 값을 쓴다.
    private void Collect(Collision collision)
    {
        if (barrierLayer < 0 || body == null || collision.collider.gameObject.layer != barrierLayer) return;
        if (collision.contactCount == 0) return;

        float impulse = collision.impulse.magnitude;
        current.touching = true;
        current.impulse += impulse;
        if (impulse < strongest && current.part != null) return;
        strongest = impulse;

        ContactPoint contact = collision.GetContact(0);
        current.part = contact.thisCollider != null ? contact.thisCollider.name : "";
        current.normalY = Mathf.Abs(contact.normal.y);
        // 수정(14일차): 처음에는 "무게중심에서 접촉점으로 가는 방향"을 벽 쪽으로 삼았는데, 차체 앞뒤 끝이 닿으면 그 방향에
        // 진행 방향이 섞여 달리는 속도가 그대로 찍혔다(첫 기록에서 ±28 m/s). 이제 접촉 법선의 수평 성분을 쓰고,
        // 부호만 "벽에서 바이크 쪽"이 되도록 무게중심 위치로 맞춘다 — 법선의 부호 규약에 기대지 않기 위해서다.
        Vector3 fromWall = Vector3.ProjectOnPlane(contact.normal, Vector3.up);
        if (fromWall.sqrMagnitude > 0.0001f)
        {
            fromWall.Normalize();
            if (Vector3.Dot(fromWall, body.worldCenterOfMass - contact.point) < 0f) fromWall = -fromWall;
            current.pushSpeed = -Vector3.Dot(body.linearVelocity, fromWall);
        }
        else
        {
            current.pushSpeed = 0f;
        }
    }

    // 지난 물리 스텝 동안 모은 접촉을 넘기고 비운다. 측정 도구가 WaitForFixedUpdate 뒤(그 스텝의 충돌 콜백이 다 온 뒤)에 부른다.
    public Step Consume()
    {
        Step step = current;
        current = default;
        strongest = 0f;
        return step;
    }
}
