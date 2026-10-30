using UnityEngine;

// 추가 생성: 트랙 위의 "물리 시연 구간" 하나. 중심선 거리(m)로 위치를 지정한다.
//
// 왜 컨트롤 포인트 Y가 아니라 따로 두는가: 컨트롤 포인트는 약 47m 간격이고 그 사이를 스플라인이
// 부드럽게 잇기 때문에, 점프대 립(lip)이나 8m 간격 요철 같은 짧은 지형은 표현할 수 없다.
// 피처는 Build Track이 이동평균을 낸 "뒤에" 노면 높이에 더하므로 1m 단위 형상이 그대로 남는다.
//
// 왜 거리로 지정하는가: 랩·체크포인트·리스폰이 전부 "중심선 위 몇 m"로 동작한다(TractionRaceDirector).
// 피처도 같은 좌표를 쓰면 자동 측정(TractionPhysicsProbe)이 "피처 시작 80m 앞"에 바이크를 정확히
// 세울 수 있다.
public enum TractionFeatureKind
{
    Crest,    // 볼록한 언덕. 꼭대기 곡률반경 r에서 v > √(g·r)이면 바퀴가 뜬다.
    Dip,      // 오목한 골. 바닥에서 하중이 1 + v²/(g·r)배가 된다(컴프레션).
    Tabletop, // 램프 → 평평한 테이블 → 착지 경사. 포물선 비행.
    Whoops,   // 일정 간격 요철. 서스펜션이 노면을 따라가는지 본다.
    Hill,     // 큰 언덕. 노면이 아니라 지형 자체를 올린다(노면만 올리면 양옆이 둑이 된다).
}

[System.Serializable]
public struct TractionTrackFeature
{
    public TractionFeatureKind kind;
    [Tooltip("중심선 위 시작 지점(m). 스타트 라인이 0.")]
    public float startDistance;
    [Tooltip("구간 길이(m).")]
    public float length;
    [Tooltip("높이(m). Crest/Tabletop/Hill은 위로, Dip은 아래로 파이는 깊이, Whoops는 요철 하나의 높이.")]
    public float height;

    public TractionTrackFeature(TractionFeatureKind kind, float startDistance, float length, float height)
    {
        this.kind = kind;
        this.startDistance = startDistance;
        this.length = length;
        this.height = height;
    }

    public float EndDistance => startDistance + length;
}

// 피처의 높이 형상과, 그 형상에서 나오는 물리 예측값.
// Build Track(예측을 콘솔에 출력)과 TractionPhysicsProbe(예측 vs 측정 비교)가 같은 식을 읽는다.
public static class TractionTrackProfile
{
    public const float Gravity = 9.81f;
    // 점프 램프 각도. 108 km/h에서 비행거리 약 37m — 화면 한 컷에 다 들어오는 크기.
    public const float RampAngle = 12f;
    // 테이블탑 전체 길이 중 착지 경사가 차지하는 비율. 길게 둬야 빠르게 날아도 경사 위에 내린다.
    public const float LandingFraction = 0.45f;
    // 요철 간격(m). 하이트맵 해상도(약 1m)의 8배라 모양이 뭉개지지 않는다.
    public const float WhoopSpacing = 8f;
    // 추가 생성: 측정 프로브가 하중을 평균 내는 피처 구간(길이 비율). 피처 한가운데만 본다.
    // 프로브(측정)와 PredictAt(예측)이 같은 구간을 써야 둘을 그대로 비교할 수 있어서 여기 둔다.
    public const float MidWindowStart = 0.35f;
    public const float MidWindowEnd = 0.65f;

    // 피처 시작점에서 x(m) 떨어진 곳의 노면 높이 변화(m). Hill은 지형에서 처리하므로 0.
    public static float HeightAt(TractionTrackFeature f, float x)
    {
        if (x < 0f || x > f.length || f.length <= 0f) return 0f;

        switch (f.kind)
        {
            case TractionFeatureKind.Crest:
                // 코사인 범프: 양 끝 기울기가 0이라 진입부에 턱이 없다. 포물선을 쓰면 시작점에 14도 꺾임이 생겨
                // 그 자체가 점프대가 된다.
                return f.height * 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * x / f.length));
            case TractionFeatureKind.Dip:
                return -f.height * 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * x / f.length));
            case TractionFeatureKind.Tabletop:
                return TabletopHeight(f, x);
            case TractionFeatureKind.Whoops:
                // 마지막에 반쪽짜리 요철이 남지 않도록 온전한 개수만 만든다.
                int count = Mathf.FloorToInt(f.length / WhoopSpacing);
                if (x > count * WhoopSpacing) return 0f;
                float s = Mathf.Sin(Mathf.PI * x / WhoopSpacing);
                return f.height * s * s;
            default:
                return 0f;
        }
    }

    // 램프 길이: 높이와 램프 각도에서 나온다.
    public static float RampLength(TractionTrackFeature f) => f.height / Mathf.Tan(RampAngle * Mathf.Deg2Rad);
    public static float LandingLength(TractionTrackFeature f) => f.length * LandingFraction;
    public static float TableLength(TractionTrackFeature f) => Mathf.Max(0f, f.length - RampLength(f) - LandingLength(f));

    private static float TabletopHeight(TractionTrackFeature f, float x)
    {
        float ramp = RampLength(f);
        float table = TableLength(f);
        if (x < ramp) return f.height * x / ramp;
        if (x < ramp + table) return f.height;
        return f.height * (1f - (x - ramp - table) / Mathf.Max(0.01f, LandingLength(f)));
    }

    // 코사인 범프 꼭대기(또는 골 바닥)의 곡률반경. y = h/2·(1 − cos(2πx/L))의 y''= h·2π²/L².
    public static float BumpRadius(TractionTrackFeature f) => f.length * f.length / (2f * Mathf.PI * Mathf.PI * Mathf.Max(0.01f, f.height));

    // 크레스트에서 바퀴가 뜨기 시작하는 속도(m/s). 구심가속도 v²/r가 중력과 같아지는 지점이다.
    public static float LiftoffSpeed(TractionTrackFeature f) => Mathf.Sqrt(Gravity * BumpRadius(f));

    // 골 바닥에서 바퀴가 받는 하중 배수(g).
    public static float DipLoadFactor(TractionTrackFeature f, float speed) => 1f + speed * speed / (Gravity * BumpRadius(f));

    // 테이블을 넘기는 최소 속도(m/s): 램프 각도로 발사했을 때 같은 높이까지의 비행거리 = 테이블 길이.
    public static float TabletopClearSpeed(TractionTrackFeature f)
    {
        float sin2 = Mathf.Sin(2f * RampAngle * Mathf.Deg2Rad);
        return Mathf.Sqrt(Gravity * TableLength(f) / sin2);
    }

    // 같은 높이까지의 포물선 비행거리(m)와 체공 시간(s).
    public static float JumpRange(float speed) => speed * speed * Mathf.Sin(2f * RampAngle * Mathf.Deg2Rad) / Gravity;
    public static float JumpAirtime(float speed) => 2f * speed * Mathf.Sin(RampAngle * Mathf.Deg2Rad) / Gravity;

    // 손실이 없을 때 높이 h를 탄력만으로 올랐을 때의 속도: v² = v0² − 2gh. 0이면 못 올라간다.
    public static float CoastSpeedAtTop(float entrySpeed, float height) => Mathf.Sqrt(Mathf.Max(0f, entrySpeed * entrySpeed - 2f * Gravity * height));

    // 추가 생성: 코사인 범프의 곡률을 MidWindow 구간에서 평균 낸 값이 꼭대기(골 바닥) 곡률의 몇 배인지.
    // 곡률은 꼭대기에서 가장 크고 양옆으로 갈수록 줄어서, 35~65% 평균은 꼭대기 값의 약 0.86배다.
    // 이걸 빼고 꼭대기 값(1 + v²/gr)과 비교하면 골 측정이 6~7% 모자라 보인다 — 10일차 측정이 실제로 그랬고,
    // 이 배율을 곱하자 1% 안으로 맞았다.
    // y'' ∝ −cos(2πx/L)을 [a, b] 구간에서 평균: −(sin 2πb − sin 2πa) / (2π(b − a)).
    public static float MidWindowCurvatureFactor()
    {
        float a = 2f * Mathf.PI * MidWindowStart;
        float b = 2f * Mathf.PI * MidWindowEnd;
        return -(Mathf.Sin(b) - Mathf.Sin(a)) / (b - a);
    }

    // 추가 생성: 실제 진입 속도 speed(m/s)에서의 예측 한 줄. Describe는 피처당 한 줄(108 km/h 기준)이라
    // 80·95 km/h 회차는 측정값을 무엇과 비교해야 할지 손으로 다시 계산해야 했다. 프로브가 회마다 같이 찍는다.
    public static string PredictAt(TractionTrackFeature f, float speed)
    {
        float k = MidWindowCurvatureFactor();
        switch (f.kind)
        {
            case TractionFeatureKind.Crest:
            {
                // n = v²/(g·r). 1을 넘으면 꼭대기에서 노면이 바이크보다 빨리 떨어져 바퀴가 뜬다.
                // 하중은 음수가 될 수 없으므로(노면이 당기지 못한다) 0에서 자른다.
                float n = speed * speed / (Gravity * BumpRadius(f));
                return $"v²/gr {n:0.00} → {(n >= 1f ? "이륙" : "붙어감")}, 구간평균 {Mathf.Max(0f, 1f - k * n):0.00}g";
            }
            case TractionFeatureKind.Dip:
            {
                float n = speed * speed / (Gravity * BumpRadius(f));
                return $"구간평균 {1f + k * n:0.00}g (바닥 {1f + n:0.00}g)";
            }
            case TractionFeatureKind.Tabletop:
                return $"{JumpRange(speed):0.0}m · {JumpAirtime(speed):0.00}s, " +
                       (speed >= TabletopClearSpeed(f) ? "테이블 넘김" : "테이블 위 착지");
            case TractionFeatureKind.Whoops:
                return $"노면 입력 {speed / WhoopSpacing:0.0} Hz";
            case TractionFeatureKind.Hill:
            {
                // 손실 없이 오를 수 있는 높이 v0²/2g. 언덕보다 낮으면 정상에 못 가고 도중에 선다.
                float reach = speed * speed / (2f * Gravity);
                return reach >= f.height
                    ? $"무손실 최대 {reach:0.0}m → 정상 {CoastSpeedAtTop(speed, f.height) * 3.6f:0} km/h"
                    : $"무손실 최대 {reach:0.0}m → 정상(+{f.height:0}m) 못 감";
            }
            default:
                return "";
        }
    }

    // 콘솔과 측정 결과에 같이 찍는 한 줄 예측. 단위는 사람이 읽기 쉽게 km/h.
    public static string Describe(TractionTrackFeature f)
    {
        const float Top = 30f; // 평지 최고속 108 km/h
        switch (f.kind)
        {
            case TractionFeatureKind.Crest:
                return $"크레스트 r={BumpRadius(f):0}m → {LiftoffSpeed(f) * 3.6f:0} km/h 이상이면 이륙";
            case TractionFeatureKind.Dip:
                return $"골 r={BumpRadius(f):0}m → 108 km/h에서 {DipLoadFactor(f, Top):0.00}g, 120 km/h에서 {DipLoadFactor(f, 33.3f):0.00}g";
            case TractionFeatureKind.Tabletop:
                return $"테이블 {TableLength(f):0}m → {TabletopClearSpeed(f) * 3.6f:0} km/h 이상이면 넘김, " +
                       $"108 km/h면 {JumpRange(Top):0}m 비행·{JumpAirtime(Top):0.0}s 체공";
            case TractionFeatureKind.Whoops:
                return $"요철 {Mathf.FloorToInt(f.length / WhoopSpacing)}개 → 108 km/h에서 {Top / WhoopSpacing:0.0} Hz로 노면 입력";
            case TractionFeatureKind.Hill:
                return $"언덕 +{f.height:0}m → 108 km/h로 진입해 탄력만으로 오르면 정상 {CoastSpeedAtTop(Top, f.height) * 3.6f:0} km/h(손실 없을 때)";
            default:
                return "";
        }
    }
}
