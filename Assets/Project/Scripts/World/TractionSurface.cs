using UnityEngine;

// 추가 생성: 트랙 노면 재질을 "중심선까지의 거리" 하나로 정의한다.
//
// 바깥으로 갈수록 아스팔트 → 갓길(다져진 흙) → 런오프(자갈 트랩) → 원래 지형 순서다.
// 실제 서킷이 코스와 벽 사이에 자갈을 까는 것과 같은 구조로, 코너를 넓게 나간 바이크가
// 자갈에서 그립을 잃고 감속한 뒤에야 울타리에 닿는다.
//
// 왜 한 곳에 모으는가: 지형 페인터(눈에 보이는 재질)와 TractionSurfaceGrip(물리가 느끼는 재질)이
// 경계값을 각자 들고 있으면, 언젠가 둘이 어긋나서 "화면엔 자갈인데 아스팔트처럼 붙는" 구간이
// 생긴다. 영상에서는 그게 곧 "물리가 틀렸다"로 읽힌다. 둘 다 이 함수 하나를 부르게 해서
// 보이는 것과 느끼는 것이 구조적으로 어긋날 수 없게 했다.
//
// 왜 런타임에 지형 알파맵을 직접 읽지 않는가: TerrainData.GetAlphamaps는 호출마다 3차원 배열을
// 새로 할당해서 물리 스텝마다 부르면 GC가 쌓인다. 알파맵 자체가 이 함수로 칠한 결과이므로
// 원본 함수를 다시 계산하면 같은 답이 할당 없이 나온다.
public struct TractionSurfaceWeights
{
    // 네 값의 합은 항상 1이다. 경계에서는 두 재질이 섞인 비율로 나온다.
    public float Asphalt;
    public float Dirt;    // 갓길: 다져진 흙
    public float Gravel;  // 런오프: 자갈 트랩
    public float Offroad; // 그 바깥: 원래 지형(풀·흙). 울타리 너머라 정상 주행에서는 닿지 않는다.

    // 가장 비중이 큰 재질 이름. 오버레이 표시용이라 상수 문자열만 돌려준다(매 프레임 할당 없음).
    public string DominantName
    {
        get
        {
            float best = Asphalt;
            string name = "Asphalt";
            if (Dirt > best) { best = Dirt; name = "Dirt"; }
            if (Gravel > best) { best = Gravel; name = "Gravel"; }
            if (Offroad > best) { name = "Offroad"; }
            return name;
        }
    }
}

public static class TractionSurface
{
    // 재질 경계를 부드럽게 만드는 페더 폭(m). 알파맵 픽셀이 약 2m라 이보다 좁게 잡으면
    // 계단이 그대로 보인다. TractionTerrainPainter에 있던 값을 그대로 옮겨왔다.
    public const float AsphaltFeather = 2f;
    public const float ShoulderFeather = 3.5f;
    public const float RunoffFeather = 3.5f;

    // 중심선에서 distance(m)만큼 떨어진 지점의 재질 비율.
    // distance가 무한대(지형 페인터의 거리장에서 트랙 영향 반경 밖)면 원래 지형으로 본다.
    public static TractionSurfaceWeights Evaluate(TractionTrackPath track, float distance)
    {
        TractionSurfaceWeights w = new TractionSurfaceWeights();
        if (track == null || float.IsPositiveInfinity(distance))
        {
            w.Offroad = 1f;
            return w;
        }

        float roadEdge = track.RoadHalfWidth;
        float shoulderEdge = roadEdge + track.ShoulderWidth;
        float runoffEdge = track.RunoffEdge;

        // 안쪽 재질부터 자기 몫을 가져가고, 남은 몫을 바깥 재질이 나눠 갖는다.
        // 이렇게 해야 페더 구간이 겹쳐도 합이 1을 넘지 않는다.
        w.Asphalt = 1f - Smooth(distance, roadEdge, roadEdge + AsphaltFeather);
        float rest = 1f - w.Asphalt;

        w.Dirt = rest * (1f - Smooth(distance, shoulderEdge, shoulderEdge + ShoulderFeather));
        rest -= w.Dirt;

        w.Gravel = rest * (1f - Smooth(distance, runoffEdge, runoffEdge + RunoffFeather));
        w.Offroad = rest - w.Gravel;
        return w;
    }

    // start에서 0, full에서 1인 부드러운 계단. 페인터의 Smooth와 같은 식이어야 경계가 일치한다.
    public static float Smooth(float value, float start, float full)
    {
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, full, value));
    }
}
