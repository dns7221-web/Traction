using System.IO;
using UnityEditor;
using UnityEditor.Recorder;
using UnityEditor.Recorder.Encoder;
using UnityEditor.Recorder.Input;
using UnityEngine;

// 추가 생성(21일차): 다시 보기를 영상 파일로 — Shift+F9로 다시 보기를 시작하면 유니티 리코더(com.unity.recorder)를 코드로 켜서
//   게임 화면을 1920×1080, 60 fps MP4로 뽑는다(프로젝트 폴더/Recordings).
//   - 고정 프레임(Constant): 리코더가 게임 시간을 매 프레임 1/60초씩 민다. 컴퓨터가 느려 실제로는 30 fps가 나와도 영상은 60 fps로 매끄럽다.
//     다시 보기(TractionReplay)는 Time.deltaTime ÷ timeScale을 한 프레임으로 쓰므로 이 시간에 그대로 맞춰 흐른다.
//   - 소리도 담긴다: 리코더가 유니티 오디오를 프레임에 맞춰 렌더링한다(그 판 소리를 틀고 있는 다시 보기 소리원 포함).
//   - 리코더는 편집기 전용이라 런타임 쪽은 이벤트(VideoRequested·PlaybackStopped)만 내고, 이 편집기 스크립트가 받아서 켜고 끈다.
//     리코더 창에서 손으로 설정하지 않아도 되게 했다.
[InitializeOnLoad]
public static class TractionReplayVideo
{
    private static RecorderController controller;
    private static string file;

    static TractionReplayVideo()
    {
        TractionReplay.VideoRequested -= Begin;
        TractionReplay.VideoRequested += Begin;
        TractionReplay.PlaybackStopped -= End;
        TractionReplay.PlaybackStopped += End;
    }

    private static void Begin(string name)
    {
        End();
        RecorderControllerSettings settings = ScriptableObject.CreateInstance<RecorderControllerSettings>();
        MovieRecorderSettings movie = ScriptableObject.CreateInstance<MovieRecorderSettings>();
        movie.name = "TractionReplay";
        movie.Enabled = true;
        movie.EncoderSettings = new CoreEncoderSettings
        {
            Codec = CoreEncoderSettings.OutputCodec.MP4,
            EncodingQuality = CoreEncoderSettings.VideoEncodingQuality.High
        };
        movie.ImageInputSettings = new GameViewInputSettings { OutputWidth = 1920, OutputHeight = 1080 };
        movie.AudioInputSettings.PreserveAudio = true;
        string folder = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Recordings");
        Directory.CreateDirectory(folder);
        file = Path.Combine(folder, name);
        movie.OutputFile = file;   // 확장자(.mp4)는 리코더가 붙인다

        settings.AddRecorderSettings(movie);
        settings.SetRecordModeToManual();
        settings.FrameRatePlayback = FrameRatePlayback.Constant;
        settings.FrameRate = 60f;
        settings.CapFrameRate = true;

        controller = new RecorderController(settings);
        controller.PrepareRecording();
        if (controller.StartRecording()) return;
        controller = null;
        Debug.LogWarning("[Replay] 리코더를 켜지 못했다 — Project Settings > Audio > Default Speaker Mode가 Stereo인지 확인.");
        TractionReplay.Notify("영상 녹화를 시작하지 못했다(콘솔 참고)");
    }

    private static void End()
    {
        if (controller == null) return;
        bool wasRecording = controller.IsRecording();
        if (wasRecording) controller.StopRecording();
        controller = null;
        if (!wasRecording) return;
        Debug.Log($"[Replay] 영상 저장: {file}.mp4");
        TractionReplay.Notify($"영상 저장: Recordings/{Path.GetFileName(file)}.mp4");
    }
}
