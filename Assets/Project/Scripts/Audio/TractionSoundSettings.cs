using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.InputSystem;

// 추가 생성(20일차): 소리 설정 창 — Play 중 Esc로 여닫고 전체·오토바이·효과음·배경음악 크기를 슬라이더로 조절한다.
//
// 왜 이렇게 짰는가:
//   - 크기 조절은 유니티 내장 AudioMixer로 한다(Resources/TractionMixer.mixer). 그룹마다 볼륨을 노출 파라미터(MasterVolume 등)로 열어 두고
//     슬라이더 값을 데시벨로 바꿔 건다. 소리원은 Route()로 해당 그룹에 꽂기만 하면 되므로, 나중에 ComfyUI로 만들 효과음·배경음악도
//     코드 한 줄로 이 슬라이더를 따른다.
//   - 씬을 건드리지 않는다. RuntimeInitializeOnLoadMethod로 Play가 시작되면 스스로 오브젝트를 만든다(씬 커밋에 사용자 변경이 섞여 있어서).
//   - 화면은 유니티 기본 OnGUI(IMGUI)다. 지금 HUD(Bike physics 창·장면 이름)와 같은 방식이라 에셋 없이 코드만으로 되고 빌드에서도 돈다.
//     보기 좋게 꾸밀 때 UI Toolkit으로 바꾼다.
//   - 값은 PlayerPrefs에 저장해 다음 실행에도 남는다.
//   - 수정(20일차): 창이 열린 동안 게임을 멈춘다(사용자 결정, Time.timeScale 0). 소리(AudioSource)는 timeScale과 상관없이 계속 나므로
//     멈춘 순간의 엔진 소리를 들으며 맞출 수 있다.
public class TractionSoundSettings : MonoBehaviour
{
    // 믹서 그룹 이름과 같아야 한다(노출 파라미터 이름 = 그룹 이름 + "Volume").
    public enum Channel { Master, Bike, Sfx, Music }

    private const string MixerPath = "TractionMixer";
    private const string PrefsPrefix = "Traction.Volume.";
    private static readonly string[] Labels = { "전체", "오토바이", "효과음", "배경음악" };
    private static readonly float[] Defaults = { 1f, 1f, 1f, 0.8f };
    // 이 아래는 무음(-80 dB)으로 본다. log10(0)은 음의 무한대라 따로 막는다.
    private const float SilentLevel = 0.0001f;
    private const float SilentDb = -80f;

    // 화면 크기와 상관없이 같은 비율로 보이도록 1920×1080 기준 좌표로 그리고 GUI.matrix로 늘린다.
    private const float ReferenceHeight = 1080f;

    private static TractionSoundSettings instance;
    private static AudioMixer mixer;

    private readonly float[] volumes = new float[Labels.Length];
    private bool open;
    // 추가 생성: 창을 열기 직전의 배속(낙석·점프 느린 화면 중에 열 수도 있다). 닫을 때 되돌린다.
    private float resumeScale = 1f;
    private GUIStyle titleStyle, labelStyle, valueStyle, buttonStyle;

    // 다른 스크립트(CursorLocker)가 Esc·클릭을 이 창에 맡길지 정할 때 쓴다.
    public static bool Active => instance != null;
    public static bool IsOpen => instance != null && instance.open;

    // Play가 시작되고 첫 씬이 뜬 뒤 한 번 — 씬에 따로 놓지 않아도 늘 하나 있게 한다.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateOnPlay()
    {
        if (instance != null) return;
        GameObject go = new GameObject("SoundSettings");
        DontDestroyOnLoad(go);
        go.AddComponent<TractionSoundSettings>();
    }

    // 소리원을 해당 채널의 믹서 그룹으로 보낸다. 믹서를 못 찾으면 그대로 둔다(예전처럼 바로 출력).
    public static void Route(AudioSource source, Channel channel)
    {
        if (source == null) return;
        AudioMixerGroup group = GroupOf(channel);
        if (group != null) source.outputAudioMixerGroup = group;
    }

    // FindMatchingGroups는 경로에 글자가 들어 있으면 다 돌려주므로("Master"는 모든 그룹 경로에 들어 있다) 이름이 정확히 같은 것을 고른다.
    public static AudioMixerGroup GroupOf(Channel channel)
    {
        AudioMixer loaded = LoadMixer();
        if (loaded == null) return null;
        string groupName = channel.ToString();
        foreach (AudioMixerGroup group in loaded.FindMatchingGroups(groupName))
        {
            if (group.name == groupName) return group;
        }
        return null;
    }

    private static AudioMixer LoadMixer()
    {
        if (mixer == null) mixer = Resources.Load<AudioMixer>(MixerPath);
        return mixer;
    }

    private void Awake()
    {
        instance = this;
        for (int i = 0; i < volumes.Length; i++) volumes[i] = PlayerPrefs.GetFloat(PrefsPrefix + (Channel)i, Defaults[i]);
        if (LoadMixer() == null) Debug.LogWarning($"[Sound] Resources/{MixerPath}.mixer를 찾지 못해 소리 설정이 적용되지 않습니다.");
    }

    // AudioMixer.SetFloat는 Awake에서 걸면 믹서가 아직 준비 전이라 무시될 때가 있어 Start에서 처음 건다.
    private void Start()
    {
        for (int i = 0; i < volumes.Length; i++) Apply(i);
    }

    private void OnDestroy()
    {
        if (open) Time.timeScale = resumeScale;
        if (instance == this) instance = null;
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) SetOpen(!open);
    }

    // 추가 생성: 낙석·점프·크래시 연출이 Update에서 배속을 되돌리므로, 창이 열린 동안은 그 뒤(LateUpdate)에서 다시 0으로 누른다.
    private void LateUpdate()
    {
        if (open) Time.timeScale = 0f;
        UpdateSlowFilter(); // 추가 생성(20일차)
    }

    // 추가 생성(20일차): 느린 화면 소리 — 배속이 느려지면(낙석·점프·크래시 연출) 듣는 쪽(AudioListener)에 유니티 내장
    //   AudioLowPassFilter를 걸어 높은 소리를 깎는다(먹먹하게). 녹음 분석에서 0.3·0.45배속 동안 소리가 평소와 같았다.
    //   이 창을 열어 멈춘 동안(배속 0)은 열기 전 배속으로 본다 — 소리를 들으며 크기를 맞추는데 먹먹해지면 안 된다.
    //   차단 주파수는 로그로 옮긴다(귀는 주파수를 비율로 느낀다): 0.95배속 이상 22 kHz(꺼진 것과 같음) ~ 0.3배속 900 Hz.
    private AudioLowPassFilter slowFilter;
    private const float SlowCutoff = 900f;
    private const float OpenCutoff = 22000f;

    private void UpdateSlowFilter()
    {
        if (slowFilter == null)
        {
            AudioListener listener = FindAnyObjectByType<AudioListener>();
            if (listener == null) return;
            slowFilter = listener.GetComponent<AudioLowPassFilter>();
            if (slowFilter == null) slowFilter = listener.gameObject.AddComponent<AudioLowPassFilter>();
            slowFilter.cutoffFrequency = OpenCutoff;
        }
        float scale = open ? resumeScale : Time.timeScale;
        float t = Mathf.InverseLerp(0.3f, 0.95f, scale);
        float target = Mathf.Exp(Mathf.Lerp(Mathf.Log(SlowCutoff), Mathf.Log(OpenCutoff), t));
        // 배속은 한 프레임에 바뀌므로 0.1초쯤에 걸쳐 따라가게 해 "뚝" 바뀌는 소리를 막는다(실제 시간 기준).
        slowFilter.cutoffFrequency = Mathf.Lerp(slowFilter.cutoffFrequency, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 10f));
    }

    // 창을 열면 커서를 풀어 슬라이더를 끌 수 있게 하고, 닫으면 다시 잠가 마우스로 카메라를 돌리게 한다.
    private void SetOpen(bool value)
    {
        if (value == open) return;
        // 수정(20일차): 열면 멈추고 닫으면 열기 전 배속으로 되돌린다.
        if (value) resumeScale = Time.timeScale;
        Time.timeScale = value ? 0f : resumeScale;
        open = value;
        CursorLocker.SetLocked(!open);
        if (!open) PlayerPrefs.Save();
    }

    // 슬라이더 0~1을 데시벨로 바꿔 믹서에 건다. 귀는 소리 크기를 로그로 느끼므로 20·log10을 써야 슬라이더 가운데(0.5)가
    // "절반쯤 작게"(-6 dB) 들린다. 그냥 선형으로 걸면 오른쪽 끝 근처에서만 크기가 바뀌는 것처럼 들린다.
    private void Apply(int index)
    {
        AudioMixer loaded = LoadMixer();
        if (loaded == null) return;
        float level = volumes[index];
        float db = level > SilentLevel ? 20f * Mathf.Log10(level) : SilentDb;
        loaded.SetFloat((Channel)index + "Volume", db);
    }

    private void SetVolume(int index, float level)
    {
        if (Mathf.Approximately(volumes[index], level)) return;
        volumes[index] = level;
        Apply(index);
        PlayerPrefs.SetFloat(PrefsPrefix + (Channel)index, level);
    }

    private void OnGUI()
    {
        if (!open) return;
        EnsureStyles();

        float scale = Screen.height / ReferenceHeight;
        Matrix4x4 previous = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float width = Screen.width / scale;

        const float boxWidth = 560f, rowHeight = 56f;
        float boxHeight = 120f + rowHeight * Labels.Length + 70f;
        Rect box = new Rect((width - boxWidth) * 0.5f, (ReferenceHeight - boxHeight) * 0.5f, boxWidth, boxHeight);
        GUI.Box(box, GUIContent.none);
        GUI.Box(box, GUIContent.none); // 두 번 그려 배경을 더 진하게(기본 스킨 상자는 반투명이라 뒤 화면이 비친다).

        GUI.Label(new Rect(box.x, box.y + 20f, box.width, 40f), "소리 설정", titleStyle);
        GUI.Label(new Rect(box.x, box.y + 62f, box.width, 30f), "Esc — 닫기 (게임 일시 정지)", valueStyle);

        float y = box.y + 110f;
        for (int i = 0; i < Labels.Length; i++)
        {
            GUI.Label(new Rect(box.x + 30f, y, 120f, 34f), Labels[i], labelStyle);
            float level = GUI.HorizontalSlider(new Rect(box.x + 160f, y + 12f, 280f, 20f), volumes[i], 0f, 1f);
            SetVolume(i, level);
            GUI.Label(new Rect(box.x + 450f, y, 80f, 34f), $"{Mathf.RoundToInt(volumes[i] * 100f)}%", labelStyle);
            y += rowHeight;
        }

        y += 10f;
        if (GUI.Button(new Rect(box.x + 30f, y, 240f, 46f), "기본값으로", buttonStyle))
        {
            for (int i = 0; i < Labels.Length; i++) SetVolume(i, Defaults[i]);
        }
        if (GUI.Button(new Rect(box.x + boxWidth - 270f, y, 240f, 46f), "닫기", buttonStyle)) SetOpen(false);

        GUI.matrix = previous;
    }

    // GUI.skin은 OnGUI 안에서만 읽을 수 있어서 처음 그릴 때 만든다.
    private void EnsureStyles()
    {
        if (titleStyle != null) return;
        titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.MiddleLeft };
        valueStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, alignment = TextAnchor.MiddleCenter };
        buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 22 };
    }
}
