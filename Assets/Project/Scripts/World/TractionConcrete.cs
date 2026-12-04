using System.Collections.Generic;
using UnityEngine;

// 추가 생성(21일차): 콘크리트 텍스처 — ComfyUI(SDXL + 둘레 패딩 노드 TractionSeamless)로 뽑은 이음매 없는 그림(사용자가 고른 conc_a_00001:
//   매끈한 타설 콘크리트에 작은 기포 구멍과 은은한 얼룩)과, 그 밝기에서 큰 얼룩을 뺀 결로 계산한 노멀 맵(평균 기울기 약 5°, 기포가 오목).
//   - 색: 원본 색은 버리고 밝기 비율(무늬)만 남겨, 햇빛 받는 바닥에서 화면 sRGB 155 무채색이 나오게 구웠다(아스팔트 셋째에서 구한 빛 기준).
//     노란 햇빛에 맞춰 그림 자체는 살짝 푸른 회색(sRGB 0.41·0.45·0.47)이다.
//   - 쓰는 곳: 끊긴 길 벽 타기(TractionGapTest — 바닥·곡면·벽·받침 기둥), 무너지는 길(TractionBridgeTest — 판·기둥).
//   - UV는 미터 단위로 넣고 재질 배율(1 / TileMeters)로 그림 크기를 정한다. 코드로 만든 면은 실제 길이(m)를 UV로 넣고,
//     상자(Cube)는 BoxUV가 면마다 크기에 맞춘다 — 크기가 달라도 무늬 크기가 같고 늘어나지 않는다.
public static class TractionConcrete
{
    public const float TileMeters = 4f;   // 그림 한 장 넓이(m)
    private static Texture2D baseMap, normalMap;
    // 크기별 상자 메시(같은 크기는 같은 메시를 쓴다 — 판을 다시 세울 때마다 메시가 새로 쌓이지 않게)
    private static readonly Dictionary<Vector3Int, Mesh> boxMeshes = new Dictionary<Vector3Int, Mesh>();

    // 콘크리트 재질. tint는 그림에 곱한다(흰색 = 그대로). 그림을 못 찾으면 fallback 단색(예전 색).
    public static Material Make(Color tint, Color fallback, float smoothness = 0.05f)
    {
        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Concrete" };
        material.SetFloat("_Smoothness", smoothness);
        if (baseMap == null) baseMap = Resources.Load<Texture2D>("Concrete");
        if (normalMap == null) normalMap = Resources.Load<Texture2D>("Concrete_Normal");
        if (baseMap == null)
        {
            material.SetColor("_BaseColor", fallback);
            return material;
        }
        material.SetColor("_BaseColor", tint);
        material.SetTexture("_BaseMap", baseMap);
        material.SetTextureScale("_BaseMap", Vector2.one / TileMeters);   // UV(m) → 그림 장 수. URP Lit은 노멀 맵도 같은 배율을 쓴다.
        if (normalMap != null)
        {
            material.SetTexture("_BumpMap", normalMap);
            material.SetFloat("_BumpScale", 1f);
            material.EnableKeyword("_NORMALMAP");
        }
        return material;
    }

    // 유니티 기본 Cube(한 변 1 m, 면마다 정점 4개)의 UV를 면 크기(m)로 다시 넣는다. 기본 Cube의 UV는 면마다 0~1이라
    //   길쭉한 판·기둥에 그림이 늘어나 보인다. 공유 메시는 건드리지 않고 크기별 복사본을 쓴다(노멀 맵용 접선도 다시 계산).
    public static void BoxUV(GameObject box)
    {
        MeshFilter filter = box.GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null) return;
        Vector3 size = box.transform.lossyScale;
        Vector3Int key = Vector3Int.RoundToInt(size * 100f);   // cm 단위로 같은 크기를 묶는다
        if (!boxMeshes.TryGetValue(key, out Mesh mesh) || mesh == null)
        {
            mesh = Object.Instantiate(filter.sharedMesh);
            mesh.name = "ConcreteBox";
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            Vector2[] uvs = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 p = Vector3.Scale(vertices[i], size);   // 상자 가운데 기준 실제 위치(m)
                Vector3 n = normals[i];
                // 면의 법선 축을 뺀 나머지 두 축(m)이 그 면의 UV
                if (Mathf.Abs(n.x) > 0.5f) uvs[i] = new Vector2(p.z, p.y);
                else if (Mathf.Abs(n.y) > 0.5f) uvs[i] = new Vector2(p.x, p.z);
                else uvs[i] = new Vector2(p.x, p.y);
            }
            mesh.uv = uvs;
            mesh.RecalculateTangents();
            boxMeshes[key] = mesh;
        }
        filter.sharedMesh = mesh;
    }
}
