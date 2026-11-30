using UnityEngine;

// 추가 생성: 린(기울기)이 실제 선회로 이어지게 만드는 컴포넌트.
//
// WheelCollider는 자동차용이라 캠버 스러스트(camber thrust)를 모델링하지 않는다. 바이크가 아무리
// 눕어도 타이어에서 코너 안쪽으로 향하는 힘이 생기지 않고, 선회는 오직 앞바퀴 조향각에서만 나온다.
// 그런데 이 프로젝트는 조향각을 린 한계로 묶어두기 때문에(TractionBikeController의
// SteerLimitAtCurrentSpeed) 100km/h에서 쓸 수 있는 조향각이 1도 남짓이다. 두 사실이 겹치면
// "몸은 눕는데 안 도는" 상태가 된다 — 린이 요구하는 선회와 실제 선회의 차이가 전부 옆미끄러짐으로
// 빠져나간다. 20번 녹화에서 린 17도 / 목표 40도처럼 20도씩 벌어진 채로 코너를 미끄러져 나가던 게 이거였다.
//
// 실제 바이크의 정상 선회는 린 각도 하나로 결정된다.
//   tan(lean) = v^2 / (g * r),  요레이트 w = v / r
//   => w = g * tan(lean) / v
// 그래서 현재 린 각도로부터 "이 자세라면 나와야 하는 요레이트"를 계산하고, 실제 요레이트가
// 거기에 맞도록 요 축 토크를 준다. 조향각이 이미 만들어낸 선회분은 오차 항에 자동으로 반영되므로
// 이중으로 더해지지 않는다 — 목표값 추종이지 힘의 덧셈이 아니다.
//
// 별도 컴포넌트로 뺀 이유: TractionBikeBalance는 롤(넘어짐) 축, 이쪽은 요(선회) 축이라 축이 다르고,
// 끄고 켜서 "린이 선회를 만들기 전/후"를 바로 비교할 수 있어야 튜닝이 가능하다.
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(TractionBikeController))]
[RequireComponent(typeof(TractionBikeBalance))]
public class TractionBikeCornering : MonoBehaviour
{
    [Header("선회 응답")]
    [Tooltip("목표 요레이트를 얼마나 빠르게 따라갈지(1/s). 높이면 코너 진입이 즉각적이고, 너무 높으면 앞바퀴가 노면을 긁는 것처럼 요가 떨린다.")]
    [SerializeField] private float yawResponse = 4f;

    [Tooltip("요 축 각가속도 상한(rad/s^2). 30m/s에서 필요한 요레이트가 0.3 rad/s 수준이라 4면 이미 충분히 과하다. 크게 잡으면 착지 순간처럼 오차가 튈 때 차체가 홱 돌아간다.")]
    [SerializeField] private float maxYawAcceleration = 4f;

    [Tooltip("이 속도(m/s) 미만에서는 선회 보정을 하지 않는다. w = g*tan(lean)/v 는 v가 0에 가까우면 발산하고, 저속 조향은 어차피 조향각만으로 충분하다.")]
    [SerializeField] private float minSpeed = 5f;

    [Tooltip("탄젠트 발산을 막기 위한 린 각도 상한(도). 물리적으로 이 이상 눕는 것은 이미 넘어지는 중이다.")]
    [SerializeField] private float leanClamp = 70f;

    [Tooltip("목표 요레이트 상한(rad/s). 30 m/s에서 45도 린이 요구하는 값이 0.33 rad/s라 1.2면 저속 선회까지 충분히 덮으면서 발산만 막는다.")]
    [SerializeField] private float maxTargetYawRate = 1.2f;

    [Header("측면 그립")]
    [Tooltip("코너에서 바깥으로 밀려나는 옆미끄러짐을 잡는 감쇠(1/s). 기본값 0 = 꺼짐. 위의 선회 보정만으로 미끄러짐이 잡히는지 먼저 보고, 그래도 남으면 3~6 정도부터 올린다. 이걸 처음부터 켜면 미끄러짐이 줄어든 게 선회 보정 덕인지 이 감쇠 덕인지 구분이 안 된다.")]
    [SerializeField] private float lateralGrip = 0f;

    [Tooltip("Shift 드리프트 중에 측면 그립에 곱하는 배율. 1보다 작을수록 뒤가 잘 흘러서 드리프트가 드리프트처럼 보인다.")]
    [SerializeField, Range(0f, 1f)] private float driftLateralGripScale = 0.35f;

    private Rigidbody body;
    private TractionBikeController controller;
    private TractionBikeBalance balance;

    // 디버그 오버레이용. 목표 요레이트와 실제 요레이트를 나란히 봐야 "안 도는" 원인이 린 부족인지
    // 응답 부족인지 구분된다.
    public float TargetYawRate { get; private set; }
    public float ActualYawRate { get; private set; }

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        controller = GetComponent<TractionBikeController>();
        balance = GetComponent<TractionBikeBalance>();
    }

    private void FixedUpdate()
    {
        ActualYawRate = MeasureYawRate();

        // 공중에서는 반작용할 노면이 없다. 여기서 요 토크를 주면 실제 선회가 아니라 차체만 제자리에서
        // 도는 그림이 나온다 — TractionBikeBalance가 공중에서 손을 떼는 것과 같은 이유다.
        //
        // 추가 생성: 밸런스가 이미 포기한 상태(넘어짐)에서도 손을 뗀다. 넘어지는 중에는 린 각도가
        // 90도를 넘나드는데, 그 값을 그대로 목표 요레이트 공식에 넣으면 tan이 폭주해서 넘어진 바이크를
        // 팽이처럼 돌린다. 21번 녹화에서 fallen 상태의 린이 -114도까지 갔던 것을 보면 이 구간은
        // 공식이 의미를 갖는 범위 밖이다.
        if (!controller.IsGrounded || balance.HasGivenUp)
        {
            TargetYawRate = 0f;
            return;
        }

        float speed = controller.ForwardSpeed;

        // 전진 중에만 적용한다. 후진에서는 조향과 선회의 관계가 뒤집혀서 같은 식을 쓰면 부호가 반대가 된다.
        if (speed > minSpeed)
        {
            ApplyCorneringYaw(speed);
        }
        else
        {
            TargetYawRate = 0f;
        }

        ApplyLateralGrip();
    }

    // 요레이트 = 진행 방향(헤딩)이 바뀌는 속도이고, 이것은 언제나 "월드 수직" 축 성분이다.
    //
    // 추가 생성 / 수정: 처음에는 transform.up(바이크 자신의 위쪽)을 축으로 썼는데, 이건 바이크가
    // 서 있을 때만 월드 수직과 일치한다. 40도 누우면 transform.up은 월드 기준으로 거의 수평이 되고,
    // 그 축에 건 토크는 선회가 아니라 앞뒤로 넘기는 피치가 된다. 게다가 깊이 누울수록 피치 성분이
    // 커지는 양의 되먹임이라, 코너 깊숙이 들어갈수록 더 세게 공중제비를 돌았다 — 21번 녹화에서
    // 린 -114도, 양쪽 바퀴 airborne, 속도 -23 m/s로 뒤로 날아가던 것이 이 한 줄 때문이다.
    // 앞바퀴 하중이 12 N에서 2244 N까지 널뛴 것도 같은 피치 토크의 흔적이다.
    private float MeasureYawRate()
    {
        // 수정(19일차): 옆으로 기운 면에서는 노면 법선 축. SurfaceUp은 평지에서 월드 위 그대로다.
        return Vector3.Dot(body.angularVelocity, balance.SurfaceUp);
    }

    // 현재 린 각도가 요구하는 정상 선회 요레이트를 만들어내는 요 토크.
    private void ApplyCorneringYaw(float speed)
    {
        float lean = Mathf.Clamp(balance.LeanAngle, -leanClamp, leanClamp);

        // 부호: TractionBikeBalance의 규약대로 양수 린 = 왼쪽으로 눕는 것이고, 유니티에서 +Y 축
        // 회전은 위에서 봤을 때 시계 방향(= 우회전)이다. 왼쪽으로 눕으면 좌회전해야 하므로 음수.
        // 이 부호를 뒤집으면 "눕는 반대쪽으로 도는" 바이크가 되는데, 조향각이 1도밖에 안 되는
        // 고속에서는 그게 조향 자체가 반대로 걸린 것처럼 보인다.
        // 추가 생성 / 수정: 목표 요레이트에 상한을 건다. w = g*tan(lean)/v 는 저속 + 깊은 린에서
        // 발산한다 — 22번 녹화의 7.6 m/s, 린 70도 지점에서 3.55 rad/s(초당 203도)를 요구했다.
        // 넘어지는 중인 바이크를 그 속도로 돌리라는 뜻이고, 그게 회복을 방해해서 넘어짐을
        // 확정시킨다. 실제 바이크가 정상 선회에서 내는 요레이트는 1 rad/s 안쪽이다.
        float raw = -Physics.gravity.magnitude * Mathf.Tan(lean * Mathf.Deg2Rad) / speed;
        // 추가 생성(19일차): 옆으로 기운 면에서는 노면에서 잰 린이 만드는 옆 가속도(겉보기 하중 × tan + 중력의 옆 성분)로 돈다.
        // 수직 벽에서 균형 잡힌 린이면 이 값이 0이 된다 — 핸들을 곧게 두고 벽을 따라가는 상태다.
        if (balance.SurfaceWeight > 0f)
        {
            float beta = Mathf.Clamp(balance.SurfaceLean, -leanClamp, leanClamp);
            raw = -(balance.NormalAcceleration * Mathf.Tan(beta * Mathf.Deg2Rad) + balance.SideGravity) / speed;
        }
        TargetYawRate = Mathf.Clamp(raw, -maxTargetYawRate, maxTargetYawRate);

        float accel = yawResponse * (TargetYawRate - ActualYawRate);
        accel = Mathf.Clamp(accel, -maxYawAcceleration, maxYawAcceleration);

        // 토크 축도 월드 수직이어야 한다. 측정은 월드 수직으로 하고 토크만 차체 축에 걸면
        // 측정하지 않은 축(피치)에 힘이 새어 나가고, 그 성분은 이 제어기가 볼 수 없으므로
        // 오차로도 잡히지 않는다 — 되먹임이 없는 힘이 되어 그대로 발산한다.
        //
        // ForceMode.Acceleration은 관성 텐서를 무시한다. 덕분에 위 응답값이 바이크 질량을 나중에
        // 바꿔도 그대로 의미를 유지한다 — 밸런스 쪽과 같은 이유로 같은 모드를 쓴다.
        // 수정(19일차): 옆으로 기운 면에서는 노면 법선 축(측정과 같은 축). 평지에서는 월드 위.
        body.AddTorque(balance.SurfaceUp * accel, ForceMode.Acceleration);
    }

    // 차체가 옆으로 흘러가는 성분만 골라서 감쇠한다.
    // 전진/후진 성분은 건드리지 않으므로 가속도 감속도 영향을 받지 않는다.
    private void ApplyLateralGrip()
    {
        if (lateralGrip <= 0f) return;

        // 추가 생성 / 수정: 옆 방향도 수평면에 투영해서 쓴다. 누운 상태의 transform.right는 위아래로
        // 기울어져 있어서, 그대로 쓰면 옆미끄러짐을 잡으려던 힘의 일부가 차체를 노면에 짓누르거나
        // 들어올리는 수직 성분으로 들어간다. 요 축에서 저지른 것과 같은 종류의 실수다.
        Vector3 lateralAxis = Vector3.ProjectOnPlane(transform.right, Vector3.up);
        if (lateralAxis.sqrMagnitude < 0.0001f) return;
        lateralAxis.Normalize();

        float grip = controller.DriftAssistActive ? lateralGrip * driftLateralGripScale : lateralGrip;
        float lateralSpeed = Vector3.Dot(body.linearVelocity, lateralAxis);
        body.AddForce(lateralAxis * (-lateralSpeed * grip), ForceMode.Acceleration);
    }
}
