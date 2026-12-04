using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(20일차): 소리 녹음기(진단 도구) — Play 중 F8로 켜고 끈다(수정: 처음엔 F8이었는데 윈도우에서 F8은 메뉴 막대를 여는 키라 에디터가 거의 멈췄다).
//
// 무엇을 남기나(프로젝트 Logs/ 폴더):
//   - AudioRec_시각.wav: 듣는 쪽(AudioListener)이 스피커로 내보내는 최종 소리 그대로(믹서·3D 감쇠·슬라이더가 다 걸린 뒤).
//   - AudioRec_시각.csv: 0.1초마다 장면 이름·속도와, 믹서 그룹(Bike·Sfx·Music)별로 지금 울리는 소리원의 추정 크기 합,
//     산사태 굉음 크기, 충돌음 동시 음 수와 그 사이에 새로 난 수. WAV와 같은 시계(dspTime)로 맞춰 둬서 "몇 초에 무엇이 컸나"를 짚을 수 있다.
//
// 왜 이렇게 짰는가:
//   - 소리 균형을 사람 귀 대신 숫자로 보려고 만들었다(사용자가 "뭔가 아쉽다"고 한 판을 그대로 녹음해 분석).
//   - 최종 소리는 AudioListener와 같은 오브젝트에 붙인 OnAudioFilterRead로 받는다(유니티가 마지막 믹스를 이 함수에 넘긴다).
//     AudioRenderer(오프라인 녹음)는 녹음하는 동안 스피커로 소리가 안 나와서, 사람이 들으며 타는 판에는 못 쓴다.
//   - OnAudioFilterRead는 오디오 스레드에서 불리므로 그 안에서는 할당하지 않는다. 최대 길이만큼 short 배열을 미리 잡아 두고 복사만 한다.
//   - 씬을 건드리지 않게 RuntimeInitializeOnLoadMethod로 Play마다 스스로 생긴다(소리 설정 창과 같은 방식).
public class TractionAudioRecorder : MonoBehaviour
{
    private const float MaxSeconds = 180f;
    private const float RowInterval = 0.1f;
    private static readonly string[] Groups = { "Bike", "Sfx", "Music", "Direct" };

    private static TractionAudioRecorder instance;

    // 오디오 스레드(녹음 탭)와 메인 스레드가 같이 보는 녹음 버퍼. lock으로 Count를 맞춘다.
    // 수정(21일차): 다시 보기(TractionReplay)가 같은 탭으로 그 판 소리를 받으려고 private → internal.
    internal sealed class Capture
    {
        public short[] Samples;
        public int Count;
        public int Channels = 2;
        public int Clipped;
    }

    // AudioListener 오브젝트에 붙어 최종 소리를 받는 탭.
    internal sealed class Tap : MonoBehaviour
    {
        public Capture Target;

        private void OnAudioFilterRead(float[] data, int channels)
        {
            Capture capture = Target;
            if (capture == null) return;
            lock (capture)
            {
                capture.Channels = channels;
                int room = capture.Samples.Length - capture.Count;
                int n = Math.Min(room, data.Length);
                for (int i = 0; i < n; i++)
                {
                    float x = data[i];
                    if (x > 1f || x < -1f) capture.Clipped++;
                    capture.Samples[capture.Count + i] = (short)(Mathf.Clamp(x, -1f, 1f) * 32767f);
                }
                capture.Count += n;
            }
        }
    }

    private Capture capture;
    private Tap tap;
    private AudioListener listener;
    private StringBuilder rows;
    private double startDsp;
    private float nextRow;
    private int lastPlayed;
    // 추가 생성(21일차): 착지 쿵을 따로 센다(충돌음 전체 수로는 착지가 났는지 가릴 수 없었다).
    private int lastLanded;
    // 추가 생성(21일차): 판 무너지는 소리도 따로 센다.
    private int lastSlab;
    private string stamp;
    private string notice;
    private float noticeUntil;
    private GUIStyle style;
    private readonly float[] groupGain = new float[Groups.Length];
    private readonly int[] groupCount = new int[Groups.Length];

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateOnPlay()
    {
        if (instance != null) return;
        GameObject go = new GameObject("AudioRecorder");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<TractionAudioRecorder>();
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.f8Key.wasPressedThisFrame)
        {
            if (capture == null) Begin();
            else End();
        }
        if (capture != null && Time.unscaledTime >= nextRow)
        {
            nextRow = Time.unscaledTime + RowInterval;
            Row();
        }
    }

    // Play를 끝내면 녹음 중이던 것을 그대로 저장한다.
    private void OnDestroy()
    {
        if (capture != null) End();
        if (instance == this) instance = null;
    }

    private void Begin()
    {
        listener = FindAnyObjectByType<AudioListener>();
        if (listener == null)
        {
            Show("AudioListener를 찾지 못해 녹음하지 못했다.");
            return;
        }
        capture = new Capture { Samples = new short[(int)(AudioSettings.outputSampleRate * 2 * MaxSeconds)] };
        tap = listener.gameObject.AddComponent<Tap>();
        tap.Target = capture;
        startDsp = AudioSettings.dspTime;
        stamp = DateTime.Now.ToString("MMdd_HHmmss");
        lastPlayed = TractionImpactAudio.Played;
        lastLanded = TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Land);
        lastSlab = TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Slab);
        rows = new StringBuilder();
        rows.AppendLine("# 슬라이더(전체·오토바이·효과음·배경음악) " + string.Join(" ", Sliders()));
        // 수정(21일차): 끝에 바람·타이어 끼익·흙길 쓸림 크기(0~1)와 새 착지 쿵 수, 트랙션 컨트롤이 토크를 자르는 중인지(tc 0/1)를 더했다.
        rows.AppendLine("t,section,kmh,timescale,bike_gain,bike_n,sfx_gain,sfx_n,music_gain,music_n,direct_gain,direct_n,rumble_gain,rumble_dist,impact_voices,impact_new,wind,skid,dirt,land_new,tc,slab_new");
        nextRow = 0f;
        Show("● 소리 녹음 중 — F8으로 끝");
    }

    // 녹음을 멈추고 WAV·CSV를 쓴다. 쓰는 동안 한 번 멈칫하지만 녹음이 끝난 뒤라 상관없다.
    private void End()
    {
        if (tap != null) tap.Target = null;
        if (tap != null) Destroy(tap);
        tap = null;
        Capture done = capture;
        capture = null;
        string folder = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Logs");
        Directory.CreateDirectory(folder);
        string stem = Path.Combine(folder, "AudioRec_" + stamp);
        int count, channels, clipped;
        lock (done)
        {
            count = done.Count;
            channels = done.Channels;
            clipped = done.Clipped;
        }
        WriteWav(stem + ".wav", done.Samples, count, channels, AudioSettings.outputSampleRate);
        float seconds = count / (float)(channels * AudioSettings.outputSampleRate);
        rows.Insert(0, $"# 길이 {seconds:0.0}초, 채널 {channels}, {AudioSettings.outputSampleRate} Hz, 1을 넘은(찢어진) 샘플 {clipped}개\n");
        File.WriteAllText(stem + ".csv", rows.ToString(), new UTF8Encoding(true));
        Show($"저장됨: Logs/AudioRec_{stamp}.wav ({seconds:0}초)");
        Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", $"[AudioRec] {stem}.wav ({seconds:0.0}초, 찢어진 샘플 {clipped})");
    }

    // 0.1초마다 한 줄. 소리원 크기는 "볼륨 × 3D 거리 감쇠"로 어림한다(파일 자체의 크기는 빠짐 — 그건 WAV로 본다).
    private void Row()
    {
        Vector3 ear = listener != null ? listener.transform.position : Vector3.zero;
        Array.Clear(groupGain, 0, groupGain.Length);
        Array.Clear(groupCount, 0, groupCount.Length);
        float rumbleGain = 0f, rumbleDistance = -1f;
        foreach (AudioSource source in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
        {
            if (!source.isPlaying) continue;
            float gain = Gain(source, ear);
            string groupName = source.outputAudioMixerGroup != null ? source.outputAudioMixerGroup.name : "Direct";
            int g = Array.IndexOf(Groups, groupName);
            if (g < 0) g = Groups.Length - 1;
            groupGain[g] += gain;
            groupCount[g]++;
            if (source.gameObject.name == "RockslideRumble")
            {
                rumbleGain = gain;
                rumbleDistance = Vector3.Distance(ear, source.transform.position);
            }
        }
        TractionDownhillRun run = FindAnyObjectByType<TractionDownhillRun>();
        TractionBikeController bike = FindAnyObjectByType<TractionBikeController>();
        int played = TractionImpactAudio.Played;
        double t = AudioSettings.dspTime - startDsp;
        rows.Append($"{t:0.00},{(run != null ? run.SectionName : "")},{(bike != null ? bike.ForwardSpeed * 3.6f : 0f):0},{Time.timeScale:0.00}");
        for (int g = 0; g < Groups.Length; g++) rows.Append($",{groupGain[g]:0.000},{groupCount[g]}");
        rows.Append($",{rumbleGain:0.000},{rumbleDistance:0},{TractionImpactAudio.ActiveVoices},{played - lastPlayed}");
        lastPlayed = played;
        // 추가 생성(21일차): 바람·타이어 반복 소리 크기와 새 착지 쿵 수.
        int landed = TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Land);
        rows.Append($",{TractionBikeRideAudio.WindLevel:0.000},{TractionBikeRideAudio.SkidLevel:0.000},{TractionBikeRideAudio.DirtLevel:0.000},{landed - lastLanded},{(bike != null && bike.TractionLimiting ? 1 : 0)}");
        lastLanded = landed;
        // 추가 생성(21일차): 끝에 판 무너지는 소리 수(slab_new)를 쓰고 줄을 끝낸다.
        int slabbed = TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Slab);
        rows.AppendLine($",{slabbed - lastSlab}");
        lastSlab = slabbed;
    }

    private static float Gain(AudioSource source, Vector3 ear)
    {
        float gain = source.volume;
        if (source.spatialBlend <= 0f) return gain;
        float d = Vector3.Distance(ear, source.transform.position);
        float attenuation = 1f;
        if (source.rolloffMode == AudioRolloffMode.Logarithmic) attenuation = d <= source.minDistance ? 1f : source.minDistance / d;
        else if (source.rolloffMode == AudioRolloffMode.Linear)
            attenuation = Mathf.Clamp01(1f - (d - source.minDistance) / Mathf.Max(0.01f, source.maxDistance - source.minDistance));
        return gain * Mathf.Lerp(1f, attenuation, source.spatialBlend);
    }

    private static IEnumerable<string> Sliders()
    {
        foreach (string channel in new[] { "Master", "Bike", "Sfx", "Music" })
            yield return PlayerPrefs.GetFloat("Traction.Volume." + channel, -1f).ToString("0.00");
    }

    // 16비트 PCM WAV(머리 44바이트 + 샘플).
    private static void WriteWav(string path, short[] samples, int count, int channels, int rate)
    {
        using (BinaryWriter w = new BinaryWriter(File.Create(path)))
        {
            int bytes = count * 2;
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + bytes);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);
            w.Write((short)1);
            w.Write((short)channels);
            w.Write(rate);
            w.Write(rate * channels * 2);
            w.Write((short)(channels * 2));
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(bytes);
            for (int i = 0; i < count; i++) w.Write(samples[i]);
        }
    }

    private void Show(string text)
    {
        notice = text;
        noticeUntil = capture != null ? float.PositiveInfinity : Time.unscaledTime + 4f;
    }

    // 녹음 중이면 왼쪽 위에 빨간 글씨로 알린다.
    private void OnGUI()
    {
        if (capture == null && Time.unscaledTime > noticeUntil) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
        style.normal.textColor = capture != null ? new Color(1f, 0.3f, 0.3f) : Color.white;
        GUI.Label(new Rect(20f, 60f, 700f, 30f), notice, style);
    }
}
