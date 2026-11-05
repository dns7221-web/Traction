using UnityEngine;

// 추가 생성(15일차): 바이크 윗면 높이 지도 — 안장·탱크 위로 라이더가 어디까지 내려앉을 수 있는지.
//
// 라이더는 탈 때 엉덩이 본을 안장 앵커에 맞춰 붙는다(TractionRideController.SeatHipsOnAnchor). 그런데 앵커는 TractionBikeSetup이
// 차체 높이의 72%라는 비례로 찍은 점이지 안장 면을 잰 것이 아니다. 게다가 엉덩이 본은 골반 한가운데라 그 아래로 엉덩이 살이
// 몇 cm 더 있다. 그래서 본을 앵커에 맞추는 것만으로는 엉덩이가 안장 속에 묻히는지 뜨는지 알 수 없고, 당겨 앉기
// (TractionRiderReach)가 안장 앞의 탱크 안까지 들어가도 막을 것이 없었다(사용자 확인 — 몸통이 차체를 뚫고 앉음).
//
// 바이크 콜라이더는 박스 하나라 안장 모양을 모른다. 그래서 바이크 메시에서 바로 잰다: 좌우·앞뒤 칸마다 차체의 가장 높은 점.
// 안장·탱크 윗면은 그 위에 아무것도 없으므로 칸의 최고점이 곧 앉을 수 있는 면이다. 핸들·계기판처럼 높이 떠 있는 부품은
// 높이 상한(maxRise)으로 뺀다.
// 정점만 쓰지 않고 삼각형을 칸보다 촘촘히 찍는다 — 안장처럼 넓고 완만한 면은 정점이 테두리에만 있어서 가운데 칸이 빈다
// (TractionSkirtDriver의 폭 지도와 같은 이유).
//
// 모든 좌표는 바이크 로컬(오른쪽 x, 위 y, 앞 z)이다. 바이크가 기울어도 안장과 라이더는 같이 기우므로 로컬에서 재면 된다.
// 탈 때 한 번만 만든다. 그 뒤 매 프레임 비용은 칸 하나를 읽는 것뿐이다.
public class TractionSeatSurface
{
    private readonly float cell;
    private readonly float originX, originZ;   // 칸 (0, 0)의 바이크 로컬 x, z 시작점
    private readonly float[,] top;             // [x칸, z칸] = 그 칸에서 차체의 최고점 y. 음의 무한대면 차체 없음.

    // 안장 앵커(바이크 로컬). 지도의 범위와 보고서의 기준점이다.
    public Vector3 Seat { get; }
    public float Cell => cell;

    private TractionSeatSurface(Vector3 seat, float cell, float originX, float originZ, int nx, int nz)
    {
        Seat = seat;
        this.cell = cell;
        this.originX = originX;
        this.originZ = originZ;
        top = new float[nx, nz];
        for (int i = 0; i < nx; i++)
        {
            for (int j = 0; j < nz; j++) top[i, j] = float.NegativeInfinity;
        }
    }

    // 바이크 메시(exclude 아래 = 탄 라이더 자신은 뺀다)로 안장 앞뒤의 윗면 지도를 만든다.
    // 범위: 좌우 ±halfWidth, 안장 뒤 back ~ 앞 ahead, 높이는 안장 앵커 + maxRise까지만.
    // 읽을 수 없는 메시(Read/Write 꺼짐)는 건너뛴다. 하나도 못 읽으면 null.
    public static TractionSeatSurface Build(TractionBikeController bike, Transform exclude,
        float cell = 0.02f, float halfWidth = 0.3f, float back = 0.6f, float ahead = 0.8f, float maxRise = 0.45f)
    {
        if (bike == null || bike.SeatAnchor == null) return null;

        Transform frame = bike.transform;
        Vector3 seat = frame.InverseTransformPoint(bike.SeatAnchor.position);
        int nx = Mathf.CeilToInt(2f * halfWidth / cell), nz = Mathf.CeilToInt((back + ahead) / cell);
        TractionSeatSurface map = new TractionSeatSurface(seat, cell, -halfWidth, seat.z - back, nx, nz);
        float maxX = halfWidth, minZ = seat.z - back, maxZ = seat.z + ahead, maxY = seat.y + maxRise;

        int meshes = 0;
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>())
        {
            if (exclude != null && filter.transform.IsChildOf(exclude)) continue;
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable) continue;
            meshes++;

            Matrix4x4 toBike = frame.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Vector3[] v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = toBike.MultiplyPoint3x4(v[i]);
            int[] t = mesh.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                // 범위 밖 삼각형은 통째로 건너뛴다(바퀴 앞쪽, 핸들 위 등).
                if (Mathf.Max(a.x, b.x, c.x) < -maxX || Mathf.Min(a.x, b.x, c.x) > maxX) continue;
                if (Mathf.Max(a.z, b.z, c.z) < minZ || Mathf.Min(a.z, b.z, c.z) > maxZ) continue;
                if (Mathf.Min(a.y, b.y, c.y) > maxY) continue;

                // 칸 크기의 절반 간격으로 삼각형 위를 찍는다. 높이 상한을 넘는 점만 버린다 — 탱크 뒤 끝처럼 상한에 걸친
                // 삼각형도 아래쪽 부분은 윗면이다.
                float edge = Mathf.Max(Vector3.Distance(a, b), Vector3.Distance(b, c), Vector3.Distance(c, a));
                int n = Mathf.Clamp(Mathf.CeilToInt(edge / (cell * 0.5f)), 1, 64);
                for (int p = 0; p <= n; p++)
                {
                    for (int q = 0; q <= n - p; q++)
                    {
                        Vector3 point = a + (b - a) * ((float)p / n) + (c - a) * ((float)q / n);
                        if (point.y > maxY) continue;
                        if (!map.TryGetCell(point.x, point.z, out int ix, out int iz)) continue;
                        if (point.y > map.top[ix, iz]) map.top[ix, iz] = point.y;
                    }
                }
            }
        }
        return meshes > 0 ? map : null;
    }

    // 추가 생성(15일차): 바이크 로컬 상자 box 안의 바이크 표면 점들. 손잡이 봉의 축을 맞추거나(TractionRiderReach 그립) 발판 위
    // 신발 바닥이 닿는 높이를 찾는 데 쓴다. 높이 지도(칸마다 최고점 하나)로는 안 되는 곳이다 — 발판 위로 엔진 케이스가 덮여 있으면
    // 칸의 최고점은 발판이 아니라 케이스가 된다. 그래서 점을 그대로 내놓고, 쓰는 쪽이 "어떤 높이 아래에서 가장 높은 점"처럼 고른다.
    // 삼각형을 spacing 간격으로 찍는다(정점만 쓰면 넓은 면 가운데가 빈다 — Build와 같은 이유). 탈 때 한 번만 부른다.
    public static System.Collections.Generic.List<Vector3> SamplePoints(TractionBikeController bike, Transform exclude,
        Bounds box, float spacing)
    {
        System.Collections.Generic.List<Vector3> points = new System.Collections.Generic.List<Vector3>();
        if (bike == null) return points;

        Transform frame = bike.transform;
        Vector3 min = box.min, max = box.max;
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>())
        {
            if (exclude != null && filter.transform.IsChildOf(exclude)) continue;
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable) continue;

            Matrix4x4 toBike = frame.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Vector3[] v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = toBike.MultiplyPoint3x4(v[i]);
            int[] t = mesh.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
                if (hi.x < min.x || lo.x > max.x || hi.y < min.y || lo.y > max.y || hi.z < min.z || lo.z > max.z) continue;

                float edge = Mathf.Max(Vector3.Distance(a, b), Vector3.Distance(b, c), Vector3.Distance(c, a));
                int n = Mathf.Clamp(Mathf.CeilToInt(edge / spacing), 1, 128);
                for (int p = 0; p <= n; p++)
                {
                    for (int q = 0; q <= n - p; q++)
                    {
                        Vector3 point = a + (b - a) * ((float)p / n) + (c - a) * ((float)q / n);
                        if (box.Contains(point)) points.Add(point);
                    }
                }
            }
        }
        return points;
    }

    private bool TryGetCell(float x, float z, out int ix, out int iz)
    {
        ix = Mathf.FloorToInt((x - originX) / cell);
        iz = Mathf.FloorToInt((z - originZ) / cell);
        return ix >= 0 && iz >= 0 && ix < top.GetLength(0) && iz < top.GetLength(1);
    }

    // (x, z) 칸의 차체 최고점. 차체가 없거나 지도 밖이면 false.
    public bool TryGetTop(float x, float z, out float y)
    {
        y = float.NegativeInfinity;
        if (!TryGetCell(x, z, out int ix, out int iz)) return false;
        y = top[ix, iz];
        return !float.IsNegativeInfinity(y);
    }

    // 추가 생성(16일차): (x, z)의 윗면 높이를 둘레 네 칸의 중심값에서 이중 선형 보간으로 읽는다.
    // TryGetTop은 점이 든 칸 하나의 값을 그대로 돌려줘서, 점이 칸 경계(2 cm)를 넘는 순간 높이가 계단처럼 뛴다. 라이더가 당겨
    // 앉으며 엉덩이가 앞뒤로 천천히 움직이면 이 계단이 약 0.6초마다 엉덩이(→ 머리)를 한 프레임에 2 mm씩 들썩였고, 머리카락
    // Cloth가 그 한 프레임을 큰 가속도로 받아 "움찔"했다(16일차 Report Rider Fit 프레임 기록, 108 km/h 직진). 노면 높이장의
    // 계단(TractionTrackPath.BuildField)과 같은 원인·같은 고침이다 — 값을 띄엄띄엄 읽지 말고 사이를 이어서 읽는다.
    // 네 칸 중 하나라도 차체가 없으면(안장 가장자리) 보간할 수 없으므로 칸 하나 읽기(TryGetTop)로 돌아간다.
    public bool TrySampleTop(float x, float z, out float y)
    {
        // 칸 값은 칸 중심의 높이로 본다 — 그래서 0.5칸 빼고 아래 칸 번호와 그 안의 비율(0~1)로 나눈다.
        float fx = (x - originX) / cell - 0.5f;
        float fz = (z - originZ) / cell - 0.5f;
        int ix = Mathf.FloorToInt(fx), iz = Mathf.FloorToInt(fz);
        if (ix >= 0 && iz >= 0 && ix + 1 < top.GetLength(0) && iz + 1 < top.GetLength(1))
        {
            float a = top[ix, iz], b = top[ix + 1, iz], c = top[ix, iz + 1], d = top[ix + 1, iz + 1];
            if (!float.IsNegativeInfinity(a) && !float.IsNegativeInfinity(b) &&
                !float.IsNegativeInfinity(c) && !float.IsNegativeInfinity(d))
            {
                float tx = fx - ix, tz = fz - iz;
                y = Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
                return true;
            }
        }
        return TryGetTop(x, z, out y);
    }

    // 앞뒤 위치 z에서 중심선 좌우 halfWidth 안의 최고점. 안장·탱크의 옆모습(프로필)을 읽을 때 쓴다. 없으면 음의 무한대.
    public float CenterTop(float z, float halfWidth)
    {
        float best = float.NegativeInfinity;
        for (float x = -halfWidth; x <= halfWidth + 1e-4f; x += cell)
        {
            if (TryGetTop(x, z, out float y) && y > best) best = y;
        }
        return best;
    }
}
