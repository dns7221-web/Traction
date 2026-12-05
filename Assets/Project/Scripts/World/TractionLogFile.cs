using System.IO;
using System.Threading.Tasks;
using UnityEngine;

// 추가 생성(21일차): 시험 기록 파일(Logs/*.txt)에 한 줄 덧붙이기를 메인 스레드 밖에서 한다.
//   물체 돌파·출렁다리·벽 타기 시험은 결과 한 줄을 File.AppendAllText로 바로 쓰고 있었다 — 다운힐에 끼워 탈 때 드럼통·상자·통나무를
//   지날 때마다(물리 스텝 안) 파일을 열고 쓰고 닫는다. 저장소가 USB 외장 디스크(E:)라 이게 수~수십 ms씩 걸려 부딪히는 순간 화면이
//   끊길 수 있다(사용자: 물체에 부딪힐 때 렉). 다운힐·점프 시험은 이미 Task.Run으로 따로 쓰고 있었는데, 그 방식을 한 곳에 모으면서
//   작업을 앞 작업 뒤에 이어 붙여(ContinueWith) 줄 순서가 지켜지고 같은 파일을 두 작업이 동시에 열다 실패하지 않게 했다.
//   배치 모드(화면 없는 자동 시험)는 프로그램이 끝나기 전에 다 써야 하므로 그 자리에서 바로 쓴다.
public static class TractionLogFile
{
    private static readonly object gate = new object();
    private static Task last = Task.CompletedTask;

    // fileName(예: "ObstacleTest.txt")에 "월-일 시:분:초 line" 한 줄을 덧붙인다. 에디터에서만 쓴다(빌드에는 Logs 폴더가 없다).
    public static void Append(string fileName, string line)
    {
#if UNITY_EDITOR
        // 경로·시각은 메인 스레드에서 정한다(Application.dataPath는 메인 스레드에서만 읽을 수 있다).
        string folder = Path.Combine(Application.dataPath, "..", "Logs");
        string path = Path.Combine(folder, fileName);
        string text = $"{System.DateTime.Now:MM-dd HH:mm:ss} {line}\n";
        if (Application.isBatchMode)
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(path, text);
            return;
        }
        lock (gate)
        {
            last = last.ContinueWith(_ =>
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    File.AppendAllText(path, text);
                }
                catch (IOException e)
                {
                    Debug.LogWarning($"[Log] {fileName}에 못 씀: {e.Message}");   // Debug.Log는 다른 스레드에서 불러도 된다
                }
            }, TaskScheduler.Default);
        }
#endif
    }
}
