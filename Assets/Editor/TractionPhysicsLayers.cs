using UnityEditor;
using UnityEngine;

// 추가 생성(12일차): 바퀴가 울타리를 땅으로 읽지 않게 하는 레이어 설정.
//
// 완주 테스트 상세 기록에서 바퀴가 울타리(TrackBarrier)를 밟는 장면이 찍혔다. 접촉 법선 Y가 0.17(거의 세워진 벽면)인데도
// 하중이 최대 7000 N 걸렸고, 6랩에서는 그 힘에 차체가 위로 7 m/s 튀어서 울타리를 넘어갔다. WheelCollider는 바퀴 중심에서
// 차체 아래 방향으로 레이를 쏴 땅을 찾는다. 바이크가 누운 채 벽에 붙으면 그 레이가 옆의 벽면에 닿고, 서스펜션이 벽을 땅으로
// 알고 차체를 밀어낸다. 10일차에 울타리를 2.5 m로 높인 것은 넘어가는 높이만 올렸을 뿐 이 힘 자체는 그대로였다.
//
// 바퀴만 울타리를 무시하고 차체(루트의 BoxCollider)는 그대로 막히게 하려고, 바퀴와 울타리를 각자의 레이어에 두고 그 둘의
// 충돌만 끈다. 유니티 문서가 WheelCollider의 서스펜션 판정이 레이어 충돌 매트릭스와 콜라이더별 excludeLayers 중 무엇을
// 따르는지 밝히지 않아서 둘 다 건다. 효과는 완주 테스트 기록의 front/rear_collider 칸에서 TrackBarrier가 사라지는지로 확인한다.
//
// 실행: Tools → Traction → 트랙·지형 → Apply Barrier Layers 한 번 → 씬 저장. 울타리(Build Barriers)나 바퀴(Build Bike Physics Rig)를
// 다시 만들 때는 각 생성 코드가 같은 설정을 걸어서 다시 누를 필요가 없다.
public static class TractionPhysicsLayers
{
    [MenuItem("Tools/Traction/트랙·지형/Apply Barrier Layers", false, 59)]
    public static void Apply()
    {
        if (!EnsureLayers(out int wheelLayer, out int barrierLayer)) return;

        int wheels = 0;
        foreach (WheelCollider wheel in Object.FindObjectsByType<WheelCollider>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            ApplyToWheel(wheel, wheelLayer, barrierLayer);
            wheels++;
        }

        // 울타리는 이름으로 찾는다. 생성 코드(TractionTrackBarrier)가 항상 같은 이름으로 만들고, 다시 만들 때도 그 이름으로 찾아 재사용한다.
        int barriers = 0;
        foreach (MeshCollider collider in Object.FindObjectsByType<MeshCollider>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (collider.gameObject.name != TractionTrackBarrier.ObjectName) continue;
            ApplyToBarrier(collider.gameObject, barrierLayer);
            barriers++;
        }

        // 레이어 이름(TagManager)과 충돌 매트릭스(DynamicsManager)는 프로젝트 설정이라 씬과 따로 저장된다.
        AssetDatabase.SaveAssets();

        bool ignored = Physics.GetIgnoreLayerCollision(wheelLayer, barrierLayer);
        Debug.Log($"[Traction] 울타리 레이어 적용 — 바퀴 {wheels}개를 '{TractionBikeController.WheelLayerName}'({wheelLayer})에, " +
                  $"울타리 {barriers}개를 '{TractionBikeController.BarrierLayerName}'({barrierLayer})에 두었다. " +
                  $"둘의 충돌: {(ignored ? "꺼짐" : "켜짐 — 매트릭스 적용 실패")}. 씬을 저장할 것.");
        if (barriers == 0) Debug.LogWarning("[Traction] 씬에 울타리(TrackBarrier)가 없다 — Build Barriers를 먼저 실행할 것.");
    }

    // 레이어 두 개를 만들고(이미 있으면 그대로 쓴다) 둘 사이의 충돌을 끈다. 빈 사용자 레이어가 없으면 false.
    // 이 조합 하나만 끈다. 바퀴 레이어와 지형(Default)의 충돌은 그대로라 노면 판정에는 영향이 없다.
    internal static bool EnsureLayers(out int wheelLayer, out int barrierLayer)
    {
        wheelLayer = EnsureLayer(TractionBikeController.WheelLayerName);
        barrierLayer = EnsureLayer(TractionBikeController.BarrierLayerName);
        if (wheelLayer < 0 || barrierLayer < 0) return false;

        Physics.IgnoreLayerCollision(wheelLayer, barrierLayer, true);
        return true;
    }

    // 바퀴 하나를 바퀴 레이어에 두고, 울타리 레이어를 콜라이더별 제외 목록에 넣는다.
    internal static void ApplyToWheel(WheelCollider wheel, int wheelLayer, int barrierLayer)
    {
        Undo.RecordObject(wheel.gameObject, "Apply Barrier Layers");
        Undo.RecordObject(wheel, "Apply Barrier Layers");
        wheel.gameObject.layer = wheelLayer;
        wheel.excludeLayers = wheel.excludeLayers | (1 << barrierLayer);
        EditorUtility.SetDirty(wheel);
    }

    internal static void ApplyToBarrier(GameObject barrier, int barrierLayer)
    {
        Undo.RecordObject(barrier, "Apply Barrier Layers");
        barrier.layer = barrierLayer;
        EditorUtility.SetDirty(barrier);
    }

    // 이름으로 레이어를 찾고, 없으면 비어 있는 사용자 레이어(8~31) 중 첫 칸에 이름을 붙여 만든다.
    // 레이어 목록은 ProjectSettings/TagManager.asset에 있는데 추가하는 공개 API가 없어서 SerializedObject로 고친다.
    // 0~7은 유니티 내장 레이어 자리라 건드리지 않는다.
    private static int EnsureLayer(string name)
    {
        int existing = LayerMask.NameToLayer(name);
        if (existing >= 0) return existing;

        Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
        if (assets == null || assets.Length == 0)
        {
            Debug.LogError("[Traction] TagManager를 읽지 못해 레이어를 만들 수 없다.");
            return -1;
        }

        SerializedObject tagManager = new SerializedObject(assets[0]);
        SerializedProperty layers = tagManager.FindProperty("layers");
        for (int i = 8; i < layers.arraySize; i++)
        {
            SerializedProperty slot = layers.GetArrayElementAtIndex(i);
            if (!string.IsNullOrEmpty(slot.stringValue)) continue;

            slot.stringValue = name;
            tagManager.ApplyModifiedProperties();
            return i;
        }

        Debug.LogError($"[Traction] 빈 사용자 레이어가 없어 '{name}' 레이어를 만들 수 없다.");
        return -1;
    }
}
