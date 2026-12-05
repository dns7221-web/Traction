using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Asset Store 캐릭터는 Built-in RP 셰이더(Standard 등)로 저장되어 있어 URP에서 마젠타로 렌더링된다.
// 이 변환기는 그 머티리얼을 Unity Toon Shader로 옮기면서 BaseMap/NormalMap/색상을 이어 붙인다.
public static class TractionToonMaterialConverter
{
    private const string ToonShaderName = "Toon/Toon";
    // 선택한 항목이 없을 때 훑을 기본 경로.
    private const string DefaultRoot = "Assets/SapphiArt";

    // 아래에서 Use_BaseAs1st/Use_1stAs2nd를 켜기 때문에 1st/2nd 셰이드 컬러는 BaseMap에 곱해지는 "틴트"가 된다.
    // 패키지 기본값(회색 0.5 / 검정)은 텍스처를 뭉개버려서, 애니 톤에 맞는 옅은 값으로 대체한다.
    private static readonly Color FirstShadeTint = new Color(0.82f, 0.80f, 0.86f, 1f);
    private static readonly Color SecondShadeTint = new Color(0.66f, 0.63f, 0.75f, 1f);

    [MenuItem("Tools/Traction/옛 도구/Convert Materials to Toon", false, 61)]
    public static void ConvertMaterials()
    {
        Shader toon = Shader.Find(ToonShaderName);
        if (toon == null)
        {
            Debug.LogError($"[Traction] '{ToonShaderName}' 셰이더를 찾을 수 없다. Unity Toon Shader 패키지가 임포트됐는지 확인.");
            return;
        }

        List<string> paths = GetTargetMaterialPaths(out string scopeLabel);
        if (paths.Count == 0)
        {
            Debug.LogWarning($"[Traction] {scopeLabel} 아래에 머티리얼이 없다.");
            return;
        }

        int converted = 0;
        int skipped = 0;

        foreach (string path in paths)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                continue;
            }

            if (mat.shader == toon)
            {
                skipped++;
                continue;
            }

            // 셰이더를 바꾸면 이름이 겹치지 않는 프로퍼티는 버려지므로, 먼저 읽어둔다.
            Texture baseMap = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
            Texture normalMap = mat.HasProperty("_BumpMap") ? mat.GetTexture("_BumpMap") : null;
            Color tint = mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.white;

            Undo.RecordObject(mat, "Convert Material to Toon");
            mat.shader = toon;

            mat.SetTexture("_MainTex", baseMap);
            mat.SetColor("_BaseColor", tint);

            // 1st/2nd 셰이드 맵을 따로 만들지 않고 BaseMap을 재사용한다. 이걸 켜지 않으면
            // 셰이드 영역이 흰색 기본 텍스처로 칠해져 그림자 부분만 색이 날아간다.
            mat.SetFloat("_Use_BaseAs1st", 1f);
            mat.SetFloat("_Use_1stAs2nd", 1f);
            mat.SetColor("_1st_ShadeColor", FirstShadeTint);
            mat.SetColor("_2nd_ShadeColor", SecondShadeTint);

            if (normalMap != null)
            {
                mat.SetTexture("_NormalMap", normalMap);
                mat.SetFloat("_Is_NormalMapToBase", 1f);
            }

            EditorUtility.SetDirty(mat);
            converted++;
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"[Traction] Toon 변환 완료: {converted}개 변환, {skipped}개는 이미 Toon이라 건너뜀. (대상: {scopeLabel})");
    }

    // 프로젝트 창에서 폴더나 머티리얼을 골라뒀으면 그 범위만, 아니면 DefaultRoot 전체를 훑는다.
    private static List<string> GetTargetMaterialPaths(out string scopeLabel)
    {
        List<string> folders = new List<string>();
        List<string> paths = new List<string>();

        foreach (Object obj in Selection.GetFiltered<Object>(SelectionMode.Assets))
        {
            string path = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            if (AssetDatabase.IsValidFolder(path))
            {
                folders.Add(path);
            }
            else if (obj is Material && !paths.Contains(path))
            {
                paths.Add(path);
            }
        }

        bool hasSelection = folders.Count > 0 || paths.Count > 0;
        if (!hasSelection)
        {
            folders.Add(DefaultRoot);
        }

        if (folders.Count > 0)
        {
            // FindAssets의 searchInFolders는 폴더 경로만 받는다 — 머티리얼 경로를 넘기면 경고가 뜬다.
            foreach (string guid in AssetDatabase.FindAssets("t:Material", folders.ToArray()))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!paths.Contains(path))
                {
                    paths.Add(path);
                }
            }
        }

        scopeLabel = hasSelection ? "선택 항목" : DefaultRoot;
        return paths;
    }
}
