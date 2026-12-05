using System.Collections.Generic;
using UnityEngine;

// 추가 생성(21일차): 아스팔트 텍스처 — ComfyUI(SDXL + 둘레 패딩 노드 TractionSeamless)로 만든 이음매 없는 그림(사용자가 고른 d_1)과
//   그 밝기를 높이로 보고 계산한 노멀 맵을 길 재질(URP Lit)에 입힌다.
//   - 그림 평균 밝기(sRGB 0.20)가 예전 단색(0.20, 0.20, 0.22)과 같아서 기본 색은 흰색으로 둔다 — 길 밝기가 그대로라 흙길과의 구분도 그대로다.
//   - 길 메시는 코드로 만든 띠라 UV가 없다. 월드 X·Z를 그대로 UV로 쓴다(위에서 내려다본 투영, 흙길 조각과 같은 방식).
//     아스팔트는 방향이 없는 무늬라 길이 꺾여도 티가 안 나고, 조각 사이 이음매도 월드 좌표라 저절로 맞는다.
//   - 노멀 맵은 메시에 접선(tangent)이 있어야 제대로 보이므로 UV를 넣은 뒤 RecalculateTangents를 부른다.
//   - 수정(21일차): 그림 한 장을 4 m에 깔았더니 덩어리가 10~16 cm로 커져 자갈·카펫처럼 보였다(사용자 녹화). 같은 그림을 두 겹으로 나눴다 —
//     큰 얼룩(크게 흐린 것만, 살짝 푸른 짙은 회색, 12 m에 한 장)은 기본 그림(_BaseMap), 고운 입자(흐린 것을 뺀 결, 1 m에 한 장)는
//     URP Lit의 디테일 맵(_DetailAlbedoMap ×2, _DetailNormalMap)으로. 디테일은 밉맵으로 멀어질수록 0.5(=그대로)로 흐려져
//     멀리서는 매끈한 아스팔트, 가까이서만 결이 보인다. 반복도 12 m·1 m 두 주기가 겹쳐 눈에 덜 띈다. 무채색이 햇빛에 갈색으로 보여 푸른 기를 넣었다.
//   - 수정(21일차, 셋째): 그래도 아스팔트로 안 보였다(사용자 스크린샷). 재 보니 노면 평균 sRGB 82·75·77 — 푸른 기가 노란 햇빛과 섞여 붉은 보라,
//     가까운 곳 밝기 차이 1% — 1 m 입자는 추격 카메라 거리(픽셀당 약 1 cm)에서 밉맵이 다 뭉개 안 보이고 큰 구름 얼룩만 남았다.
//     유니티 없이 같은 각도로 그려 본 후보 넷 중 사용자가 ④를 골랐다(Logs/TexCandidates/asphalt_v3_preview.jpg):
//     · 고운 입자 → 지름 1~3.5 cm 골재 알갱이 그림(코드로 생성, 2 m에 한 장) — 가까이서는 알갱이, 멀리서는 고른 회색
//     · 큰 얼룩 ±8% → ±3%, 20 m에 한 장
//     · 색: 스크린샷에서 빛 색(선형 R:G:B ≈ 1.2:1:0.89)을 거꾸로 구해, 화면에서 살짝 푸른 무채색(72·74·78)이 나오게 sRGB 0.18·0.21·0.23
//     · 차선(Markings): 가장자리 흰 실선, 가운데 점선(3 m 칠하고 5 m 비움) — 아스팔트로 읽히게 하는 데는 결보다 차선이 훨씬 크고, 영상에서 점선이 지나가며 속도감이 난다.
public static class TractionAsphalt
{
    public const float TileMeters = 4f;   // UV 1이 몇 m인가(PlanarUV)
    private const float MacroMeters = 20f;   // 큰 얼룩 한 장 넓이(m) — 수정(셋째): 12 → 20
    private const float GrainMeters = 2f;    // 골재 알갱이 한 장 넓이(m) — 수정(셋째): 1 → 2

    private static Texture2D baseMap, detailMap, normalMap;

    // 재질에 아스팔트 큰 얼룩(기본 그림)·고운 입자(디테일 그림·노멀)를 넣는다. 그림을 못 찾으면 예전 단색 그대로 둔다.
    // uvMeters = 메시 UV 1이 몇 m인가. 길 띠(PlanarUV)는 TileMeters, 추가 생성(21일차): TractionTexture.BoxUV 상자(출렁다리 길 발판)는 1.
    public static void Apply(Material material, float uvMeters = TileMeters)
    {
        if (baseMap == null) baseMap = Resources.Load<Texture2D>("Asphalt");
        if (detailMap == null) detailMap = Resources.Load<Texture2D>("Asphalt_Detail");
        if (normalMap == null) normalMap = Resources.Load<Texture2D>("Asphalt_Normal");
        if (baseMap == null) return;
        material.SetColor("_BaseColor", Color.white);
        material.SetTexture("_BaseMap", baseMap);
        material.SetTextureScale("_BaseMap", Vector2.one * (uvMeters / MacroMeters));
        if (detailMap == null) return;
        // 디테일 UV = 기본 그림 UV × 이 배율(URP Lit) → 20 m ÷ 2 m.
        material.SetTexture("_DetailAlbedoMap", detailMap);
        material.SetTextureScale("_DetailAlbedoMap", Vector2.one * (MacroMeters / GrainMeters));
        material.EnableKeyword("_DETAIL_MULX2");
        if (normalMap == null) return;
        // 디테일 노멀은 _NORMALMAP이 켜져야 쓰인다. 기본 노멀(_BumpMap)은 비워 두면 평평한 기본값이다.
        material.SetTexture("_DetailNormalMap", normalMap);
        material.SetFloat("_DetailNormalMapScale", 1f);
        material.EnableKeyword("_NORMALMAP");
    }

    // 추가 생성(21일차, 셋째): 차선 — 길 가운데 점들과 옆 방향을 받아 흰 띠 세 줄(가장자리 둘, 가운데 점선)을 한 메시로 만들어 길 아래에 붙인다.
    //   텍스처에 그리지 않은 까닭: 길 UV는 월드 X·Z 투영이라 길 방향을 모른다. 띠 메시는 길 점을 그대로 따라가 굽은 길에서도 선이 따라 휜다.
    //   충돌체는 없고(바퀴는 길 면만 밟는다) 그림자도 드리우지 않는다. 길 면과 같은 높이면 깜빡이므로(z-fighting) 2 cm 띄운다.
    private const float LineWidth = 0.16f;   // 선 폭(m)
    private const float EdgeInset = 0.4f;    // 가장자리 선이 길 끝에서 안쪽으로 들어온 거리(m)
    private const float DashOn = 3f;         // 점선 칠하는 길이(m)
    private const float DashCycle = 8f;      // 점선 한 주기(칠하기 + 비우기, m)
    private const float Lift = 0.02f;        // 길 면 위로 띄우는 높이(m)
    private static Material markingMaterial;

    public static void Markings(Transform road, IList<Vector3> centers, IList<Vector3> sides, float half)
    {
        if (road == null || centers.Count < 2) return;
        List<Vector3> vertices = new List<Vector3>();
        List<int> triangles = new List<int>();
        Strip(vertices, triangles, centers, sides, -(half - EdgeInset), false);
        Strip(vertices, triangles, centers, sides, half - EdgeInset, false);
        Strip(vertices, triangles, centers, sides, 0f, true);
        Mesh mesh = new Mesh { name = "RoadMarkings" };
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        if (markingMaterial == null)
        {
            markingMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "RoadMarkings" };
            markingMaterial.SetColor("_BaseColor", new Color(0.74f, 0.74f, 0.71f)); // 도로 페인트(햇빛에 하얗게 날아가지 않을 만큼)
            markingMaterial.SetFloat("_Smoothness", 0.15f);
        }
        GameObject go = new GameObject("RoadMarkings");
        go.layer = road.gameObject.layer;
        go.transform.SetParent(road, false);   // 길과 같은 좌표계(길 정점과 같은 기준)
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = markingMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // 길 가운데에서 옆으로 across(m) 떨어진 선 하나. 길 점 사이(약 1 m)마다 사각형 하나 — 점선은 그 칸의 가운데 거리가 주기 앞 3 m 안일 때만.
    private static void Strip(List<Vector3> vertices, List<int> triangles, IList<Vector3> centers, IList<Vector3> sides, float across, bool dashed)
    {
        float distance = 0f;
        for (int i = 1; i < centers.Count; i++)
        {
            float step = Vector3.Distance(centers[i - 1], centers[i]);
            float middle = distance + step * 0.5f;
            distance += step;
            if (dashed && Mathf.Repeat(middle, DashCycle) >= DashOn) continue;
            int b = vertices.Count;
            for (int k = i - 1; k <= i; k++)
            {
                Vector3 c = centers[k] + sides[k] * across + Vector3.up * Lift;
                vertices.Add(c - sides[k] * (LineWidth * 0.5f));
                vertices.Add(c + sides[k] * (LineWidth * 0.5f));
            }
            // 길 메시와 같은 감기 순서(위를 보는 면)
            triangles.Add(b); triangles.Add(b + 2); triangles.Add(b + 3);
            triangles.Add(b); triangles.Add(b + 3); triangles.Add(b + 1);
        }
    }

    // 메시 정점의 월드 X·Z ÷ TileMeters를 UV로. owner는 메시가 붙을(또는 붙은) 오브젝트의 부모 기준 — 정점이 그 좌표계에 있다.
    public static void PlanarUV(Mesh mesh, Transform owner)
    {
        Vector3[] vertices = mesh.vertices;
        Vector2[] uvs = new Vector2[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 world = owner != null ? owner.TransformPoint(vertices[i]) : vertices[i];
            uvs[i] = new Vector2(world.x / TileMeters, world.z / TileMeters);
        }
        mesh.uv = uvs;
        mesh.RecalculateTangents();
    }
}
