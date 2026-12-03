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
    public enum Kind { RockHeavy, RockLight }

    private const int MaxVoices = 12;
    private static readonly string[] Folders = { "Sfx/RockHeavy", "Sfx/RockLight" };
    // 종류별 소리가 들리는 거리: 이 안에서는 최대 크기, 밖으로 멀어질수록 거리에 반비례해 작아진다(Logarithmic).
    private static readonly float[] MinDistances = { 6f, 3f };

    private static TractionImpactAudio instance;

    private readonly List<AudioClip[]> clips = new List<AudioClip[]>();
    private readonly int[] lastClip = { -1, -1 };
    private readonly List<AudioSource> playing = new List<AudioSource>();
    private ObjectPool<AudioSource> pool;

    // 직접 타기 판을 준비할 때 한 번 부른다. 첫 충돌 순간에 파일을 불러오면 그 프레임이 튀므로 미리 불러 둔다.
    public static void Prepare()
    {
        if (instance != null) return;
        instance = new GameObject("ImpactAudio").AddComponent<TractionImpactAudio>();
    }

    // 충돌 자리에서 소리를 한 번 낸다. strength 0~1(충돌 세기), pitch는 크기(큰 바위는 낮게)와 흔들림을 곱한 값.
    public static void Play(Kind kind, Vector3 point, float strength, float pitch)
    {
        if (instance == null) return;
        instance.Spawn(kind, point, strength, pitch);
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
        }
    }

    private void Spawn(Kind kind, Vector3 point, float strength, float pitch)
    {
        AudioClip[] set = clips[(int)kind];
        if (set.Length == 0 || playing.Count >= MaxVoices) return;

        // 방금 쓴 것은 피해서 고른다(같은 소리가 두 번 연달아 나면 기계적으로 들린다).
        int index = Random.Range(0, set.Length);
        if (set.Length > 1 && index == lastClip[(int)kind]) index = (index + 1) % set.Length;
        lastClip[(int)kind] = index;

        AudioSource source = pool.Get();
        source.transform.position = point;
        source.clip = set[index];
        source.volume = Mathf.Lerp(0.2f, 1f, strength);
        source.pitch = pitch;
        source.minDistance = MinDistances[(int)kind];
        source.Play();
        playing.Add(source);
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
