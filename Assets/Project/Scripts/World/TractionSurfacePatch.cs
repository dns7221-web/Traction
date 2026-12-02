using UnityEngine;

// 추가 생성(20일차): 지형이 아닌 길 조각(다운힐의 공중 길 등)에 "이 면은 무엇인지"를 붙인다.
//
// TractionSurfaceGrip은 지형·노면 메시가 아닌 콜라이더를 모두 아스팔트로 본다(점프대·다리 같은 단단한 면). 흙길 조각은 이걸 붙여
// 그립 배율과 구름저항을 직접 정한다. 바퀴 마찰 곡선의 stiffness가 2라서 배율 0.43이면 실제 μ 약 0.86 — 린 한계(μ 1.0 기준) 근처에서
// 뒷바퀴가 미끄러진다. 아스팔트와 다른 맵은 바뀌지 않는다.
public class TractionSurfacePatch : MonoBehaviour
{
    [Range(0.1f, 1.5f)] public float Grip = 0.43f;
    public float RollingResistance = 0.06f;
    public TractionSurfaceWeights Weights = new TractionSurfaceWeights { Dirt = 1f };
}
