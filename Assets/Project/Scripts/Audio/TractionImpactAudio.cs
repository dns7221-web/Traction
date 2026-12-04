using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

// 추가 생성(20일차): 물리 충돌음 재생기 — 바위·물체가 부딪힌 자리에서 효과음을 한 번 튼다.
//
// 왜 이렇게 짰는가:
//   - 소리 크기는 TractionImpactSound가 충돌 세기(충격량 ÷ 질량 = 그 충돌로 바뀐 속도)로 정해 넘긴다. 같은 바위라도 살짝 닿으면 작게,
//     높은 데서 떨어지면 크게 난다 — "물리값으로 소리를 만든다".
//   - 소리원은 유니티 내장 ObjectPool<AudioSource>로 돌려 쓴다. 바위 하나가 튈 때마다 AudioSource를 만들고 지우면 GC와 생성 비용이 쌓인다.
//   - 동시에 나는 소리는 MaxVoices개까지만. 산사태 바위 16개가 한꺼번에 튀어도 소리가 뭉개지지 않고, 넘치면 새 소리를 버린다.
//   - 소리 파일은 Resources/Sfx/<종류> 폴더에 있는 것을 다 불러와 번갈아 쓴다(같은 소리가 연달아 나지 않게). ComfyUI의 Stable Audio Open으로 만든 것.
//   - Prepare()를 부른 판(직접 타기)에서만 소리가 난다. 자동 시험은 조용히 돈다.
public class TractionImpactAudio : MonoBehaviour
{
    // 수정(20일차): 물체 돌파 물체(드럼통·나무 상자·통나무) 추가.
    // 수정(21일차): 바이크가 닿는 소리 — 착지 쿵(Land), 출렁다리 판자 덜컥(BridgeKnock)·삐걱(BridgeCreak) 추가(TractionBikeContactAudio가 튼다).
    // 수정(21일차): 무너지는 길의 콘크리트 판(Slab) 추가 — 산사태 바위와 같은 소리를 쓰면 섞여서 안 들렸다(사용자).
    public enum Kind { RockHeavy, RockLight, Barrel, Crate, Log, Land, BridgeKnock, BridgeCreak, Slab }

    private const int MaxVoices = 12;
    private static readonly string[] Folders = { "Sfx/RockHeavy", "Sfx/RockLight", "Sfx/Barrel", "Sfx/Crate", "Sfx/Log",
                                                 "Sfx/Land", "Sfx/BridgeKnock", "Sfx/BridgeCreak", "Sfx/Slab" };
    // 종류별 소리가 들리는 거리: 이 안에서는 최대 크기, 밖으로 멀어질수록 거리에 반비례해 작아진다(Logarithmic).
    // 수정(20일차): 잘 안 들렸다(사용자) — 6·3 m → 15·8 m.
    // 수정(21일차): 착지 15 m, 다리 덜컥·삐걱 10 m 추가(카메라가 바이크 뒤 몇 m라 바이크 소리는 거의 최대 크기로 들린다).
    // 수정(21일차): 판 무너짐 40 m — 판은 바이크 20~50 m 뒤(산사태보다 뒤)에서 빠지므로 거리로 줄면 안 들린다. 크게 들리는 만큼
    //   음이 꽉 찼을 때도 작은 바위 소리를 밀어내고 먼저 난다(Spawn의 가로채기).
    private static readonly float[] MinDistances = { 15f, 8f, 12f, 10f, 12f, 15f, 10f, 10f, 40f };
    // 추가 생성(20일차): 듣는 쪽에서 이보다 작게 들릴 소리는 틀지 않는다(멀리 산사태 뒤쪽에서 튀는 바위가 음 자리만 차지했다).
    private const float MinHeard = 0.03f;

    private static TractionImpactAudio instance;

    // 추가 생성(20일차): 소리 녹음기(TractionAudioRecorder)가 읽는 값 — 지금까지 낸 충돌음 수, 지금 울리는 음 수.
    public static int Played { get; private set; }
    public static int ActiveVoices => instance != null ? instance.playing.Count : 0;
    // 추가 생성(21일차): 종류별로 낸 수 — 녹음기가 착지 쿵이 몇 번 났는지 따로 본다.
    private static readonly int[] playedByKind = new int[Folders.Length];
    public static int PlayedOf(Kind kind) => playedByKind[(int)kind];

    private readonly List<AudioClip[]> clips = new List<AudioClip[]>();
    // 수정(21일차): 종류가 늘 때마다 손으로 맞추지 않게 Folders 길이로 만든다(모두 -1 = 아직 안 씀).
    private readonly int[] lastClip = CreateLastClip();
    private readonly List<AudioSource> playing = new List<AudioSource>();
    // 추가 생성(20일차): playing과 같은 순서로, 틀 때 어림한 "듣는 쪽에서의 크기". 음이 꽉 차면 가장 작은 것을 끊고 새 소리를 튼다.
    private readonly List<float> heardLevels = new List<float>();
    private AudioListener listener;
    private ObjectPool<AudioSource> pool;

    // 직접 타기 판을 준비할 때 한 번 부른다. 첫 충돌 순간에 파일을 불러오면 그 프레임이 튀므로 미리 불러 둔다.
    public static void Prepare()
    {
        if (instance != null) return;
        instance = new GameObject("ImpactAudio").AddComponent<TractionImpactAudio>();

        // 추가 생성(21일차): 바이크 몸이 닿는 소리(착지·벽 긁힘·출렁다리)도 같은 조건(직접 타는 판)에서만 붙인다.
        //   씬에 미리 붙여 두지 않는 이유: 씬을 바꾸면 사용자 변경과 섞여 커밋을 골라야 하고, 자동 시험은 조용해야 한다.
        foreach (TractionBikeController bike in FindObjectsByType<TractionBikeController>(FindObjectsSortMode.None))
        {
            if (bike.GetComponent<TractionBikeContactAudio>() == null) bike.gameObject.AddComponent<TractionBikeContactAudio>();
            // 추가 생성(21일차): 달리는 동안 계속 나는 소리(바람·타이어 끼익·흙길 쓸림)도 같이.
            if (bike.GetComponent<TractionBikeRideAudio>() == null) bike.gameObject.AddComponent<TractionBikeRideAudio>();
        }
    }

    // 추가 생성(21일차): lastClip 초기값 — 종류 수만큼 -1.
    private static int[] CreateLastClip()
    {
        int[] last = new int[Folders.Length];
        for (int i = 0; i < last.Length; i++) last[i] = -1;
        return last;
    }

    // 충돌 자리에서 소리를 한 번 낸다. strength 0~1(충돌 세기), pitch는 크기(큰 바위는 낮게)와 흔들림을 곱한 값.
    // 수정(20일차): scale — 강체별 크기 배율(산사태 바위 0.5).
    public static void Play(Kind kind, Vector3 point, float strength, float pitch, float scale = 1f)
    {
        if (instance == null) return;
        instance.Spawn(kind, point, strength, pitch, scale);
    }

    private void Awake()
    {
        foreach (string folder in Folders) clips.Add(Resources.LoadAll<AudioClip>(folder));
        pool = new ObjectPool<AudioSource>(CreateSource, source => source.gameObject.SetActive(true),
                                           source => source.gameObject.SetActive(false), source => Destroy(source.gameObject),
                                           false, MaxVoices, MaxVoices);
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    // 다 울린 소리원을 풀에 돌려준다. 소리는 Time.timeScale과 상관없이 흐르므로(느린 화면·일시 정지 중에도) isPlaying으로 본다.
    private void Update()
    {
        for (int i = playing.Count - 1; i >= 0; i--)
        {
            if (playing[i].isPlaying) continue;
            pool.Release(playing[i]);
            playing.RemoveAt(i);
            heardLevels.RemoveAt(i);
        }
    }

    private void Spawn(Kind kind, Vector3 point, float strength, float pitch, float scale)
    {
        AudioClip[] set = clips[(int)kind];
        if (set.Length == 0) return;
        float volume = Mathf.Lerp(0.2f, 1f, strength) * scale;
        float minDistance = MinDistances[(int)kind];
        float heard = volume * Audibility(point, minDistance);
        if (heard < MinHeard) return;

        // 수정(20일차): 전에는 음이 꽉 차면 새 소리를 버렸다 — 멀리서 튀는 바위가 12음을 다 차지하면 눈앞에 떨어진 낙석 소리가 안 났다.
        //   이제는 가장 작게 들리는 음을 끊고(새 소리가 더 클 때만) 그 자리에 튼다.
        AudioSource source;
        if (playing.Count >= MaxVoices)
        {
            int quietest = 0;
            for (int i = 1; i < heardLevels.Count; i++)
            {
                if (heardLevels[i] < heardLevels[quietest]) quietest = i;
            }
            if (heardLevels[quietest] >= heard) return;
            source = playing[quietest];
            source.Stop();
            playing.RemoveAt(quietest);
            heardLevels.RemoveAt(quietest);
        }
        else
        {
            source = pool.Get();
        }

        // 방금 쓴 것은 피해서 고른다(같은 소리가 두 번 연달아 나면 기계적으로 들린다).
        int index = Random.Range(0, set.Length);
        if (set.Length > 1 && index == lastClip[(int)kind]) index = (index + 1) % set.Length;
        lastClip[(int)kind] = index;

        source.transform.position = point;
        source.clip = set[index];
        source.volume = volume;
        source.pitch = pitch;
        source.minDistance = minDistance;
        source.Play();
        playing.Add(source);
        heardLevels.Add(heard);
        Played++;
        playedByKind[(int)kind]++;  // 추가 생성(21일차)
    }

    // 추가 생성(20일차): 듣는 쪽(카메라의 AudioListener)에서 얼마나 크게 들릴지 어림한다 — 유니티 Logarithmic 감쇠와 같은 식
    //   (minDistance 안은 1, 밖은 minDistance ÷ 거리). 듣는 쪽을 못 찾으면 1로 본다.
    private float Audibility(Vector3 point, float minDistance)
    {
        if (listener == null) listener = FindAnyObjectByType<AudioListener>();
        if (listener == null) return 1f;
        float distance = Vector3.Distance(listener.transform.position, point);
        return distance <= minDistance ? 1f : minDistance / distance;
    }

    private AudioSource CreateSource()
    {
        GameObject go = new GameObject("ImpactVoice");
        go.transform.SetParent(transform, false);
        AudioSource source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.maxDistance = 200f;
        // 빠르게 지나가는 카메라 때문에 높낮이가 출렁이지 않게 도플러는 끈다.
        source.dopplerLevel = 0f;
        source.priority = 96;
        TractionSoundSettings.Route(source, TractionSoundSettings.Channel.Sfx);
        return source;
    }
}
