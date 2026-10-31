using UnityEditor;

// 추가 생성: 자동 완주 테스트(TractionLapTest) 실행 메뉴. 누르면 Play에 들어가고, 테스트가 스스로 붙어서 달린 뒤
// 결과를 Logs/LapTest.txt에 남기고 Play를 끈다. 씬에 테스트 오브젝트를 넣어두지 않는 이유: 평소 Play에서
// 실수로 자동 주행이 켜지면 안 되고, 씬 파일에 테스트용 변경이 섞이지도 않는다.
public static class TractionLapTestMenu
{
    [MenuItem("Tools/Traction/Run Lap Test")]
    public static void Run()
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Lap Test", "Play를 끈 상태에서 실행할 것.", "확인");
            return;
        }
        TractionLapTest.RequestRun();
    }
}
