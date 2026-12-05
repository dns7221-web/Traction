using System;
using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;

// 추가 생성(21일차): 다시 보기 — 직접 탄 다운힐 한 판을 기록해 두고, 물리를 멈춘 채 기록대로 다시 움직이며 연출 카메라로 보여 준다.
//
// 왜 이렇게 짰는가:
//   - 물리 엔진(PhysX)은 같은 입력을 넣어도 프레임 시간·부동소수 차이로 결과가 조금씩 달라진다. 그래서 입력을 기록해 다시 돌리지 않고,
//     움직이는 것(바이크·라이더 뼈·물체·바위·판·다리 판자)의 위치·회전을 화면 프레임마다 그대로 저장해 되감아 튼다.
//   - 기록 대상은 씬의 Rigidbody와 Animator를 찾아 그 아래 전부(+ 위쪽 부모)로 정한다. 종류마다 따로 짜지 않아도 새 장애물이 생기면 같이 담긴다.
//     구간에 들어갈 때 다리·물체를 새로 짓기 때문에(ResetPieces) 0.1초마다, 그리고 구간이 바뀌는 순간 다시 찾는다.
//   - 위치는 부모 기준(local)으로 저장하고, 다시 틀 때 부모부터 자식 순서로 놓는다.
//   - 시계는 "탈 때의 실제 시간"이다. 주행 중 슬로 모션(점프)이 있었으면 다시 보기에서도 그대로 느리게 보이고, 같은 시계로 녹음한 그 판 소리와 맞는다.
//   - 다시 틀 때는 Physics.simulationMode를 Script로 바꿔 물리를 멈추고, 주행 스크립트(Traction*)와 Animator를 끈다. 머리카락(유니티 Cloth)은
//     켜 둔다 — 뼈가 움직이는 대로 다시 계산되므로 슬로 모션에서도 자연스럽게 날린다.
//   - 추가 생성(21일차, ④): 스크립트가 그때그때 만드는 효과도 다시 튼다 — 입자(타이어 연기·먼지·불꽃)와 카메라 흔들림은 그 함수를 이 클래스를 거쳐
//     부르게 해서(Emit·Impulse) 시각과 값을 적어 두고, 스키드 자국(TrailRenderer)·다리 밧줄(LineRenderer)·낙석 표시(SpriteRenderer)는 상태를 샘플마다 담는다.
//   - 카메라는 TractionReplayShots가 기록을 보고 시네머신 카메라를 놓는다. 영상 파일은 편집기 쪽 TractionReplayVideo가 리코더로 뽑는다.
//   - 씬을 건드리지 않게 RuntimeInitializeOnLoadMethod로 Play마다 스스로 생긴다(소리 녹음기와 같은 방식). 직접 타는 다운힐에서만 기록한다.
//
// 조작: 골인한 뒤 F9 = 다시 보기(다시 누르면 끝), Shift+F9 = 다시 보기를 영상 파일로, 1·2 = 연출 A·B.
// 실행 순서를 맨 뒤로 둔다: 기록은 Animator·치마·팔다리(LateUpdate)가 다 놓은 뒤의 자세를 담아야 하고, 다시 틀 때는 시네머신(LateUpdate)보다 먼저 놓아야 한다.
[DefaultExecutionOrder(32000)]
public class TractionReplay : MonoBehaviour
{
    private const float SampleInterval = 1f / 60f;  // 기록 간격(초). 사이는 이어서 계산하므로 슬로 모션에서도 매끄럽다.
    private const float ScanInterval = 0.1f;        // 새로 생긴 강체를 찾는 간격
    private const float AfterGoal = 6f;             // 골인 뒤 피날레(산사태가 길을 덮음, 5.5초)까지 담는다
    private const float MaxSeconds = 170f;          // 한 판 최대 길이(소리 버퍼 크기와 맞춤)
    private const int InitialSamples = 4800;        // 80초 분량을 미리 잡아 둔다 — 달리는 중에 목록이 커지며 복사되면 화면이 튄다
    private const float SnapSqr = 2f * 2f;          // 한 샘플 사이에 2 m 넘게 옮겨진 것(다시 서기·바위 재배치)은 잇지 않고 바로 놓는다
    private const float SpeedChangeRate = 2.5f;     // 재생 속도가 바뀌는 빠르기(초당). 1배 → 0.3배가 0.3초쯤 걸려 툭 끊기지 않는다

    private static TractionReplay instance;

    // 다시 보기 중인지. 머리카락 바람(TractionClothWind)이 바이크 속도를 기록에서 읽을지 가른다.
    public static bool Playing => instance != null && instance.playing;
    // 다시 보기 중 바이크 속도 — 기록 위치를 게임 시간으로 미분한 값. 물리가 멈춰 Rigidbody 속도는 0이므로 이것을 쓴다.
    public static Vector3 BikeVelocity { get; private set; }
    public static float BikeForwardSpeed { get; private set; }
    // 영상 파일로 뽑는 다시 보기가 시작될 때(파일 이름)와 다시 보기가 끝날 때. 편집기 쪽 TractionReplayVideo가 받는다.
    public static event Action<string> VideoRequested;
    public static event Action PlaybackStopped;

    // 추가 생성(21일차, ④): 입자를 뿜고, 기록 중이면 시각·값을 적어 둔다. 다시 볼 때 같은 시각에 같은 값으로 다시 뿜는다.
    public static void Emit(ParticleSystem system, ParticleSystem.EmitParams emit, int count)
    {
        system.Emit(emit, count);
        if (instance != null && instance.recording) instance.recordingTake.Emits.Add(new EmitEvent { Time = instance.Now, System = system, Emit = emit, Count = count });
    }

    // 추가 생성(21일차, ④): 카메라 흔들림(낙석)도 같은 방식으로. 다시 보기 카메라에는 CinemachineImpulseListener를 붙여 둔다.
    public static void Impulse(CinemachineImpulseSource source, Vector3 velocity)
    {
        source.GenerateImpulse(velocity);
        if (instance != null && instance.recording) instance.recordingTake.Impulses.Add(new ImpulseEvent { Time = instance.Now, Source = source, Velocity = velocity });
    }

    // 한 물체의 기록. 샘플 번호 k는 목록의 k - First 번째(처음 보기 전은 첫 값, 부서진 뒤는 마지막 값).
    internal sealed class Track
    {
        public readonly Transform Transform;
        public readonly int First;
        public readonly int Depth;
        public readonly List<Vector3> Positions;
        public readonly List<Quaternion> Rotations;
        public readonly List<bool> Active;

        public Track(Transform transform, int first, int depth, int capacity)
        {
            Transform = transform;
            First = first;
            Depth = depth;
            Positions = new List<Vector3>(capacity);
            Rotations = new List<Quaternion>(capacity);
            Active = new List<bool>(capacity);
        }
    }

    // 추가 생성(21일차, ④): 스키드 자국 하나. 풀에서 꺼내 쓰므로 켜짐·그리는 중인지를 샘플마다 담고, 그리기 시작할 때의 색(아스팔트·흙)을 적는다.
    internal sealed class TrailTrack
    {
        public readonly TrailRenderer Trail;
        public readonly int First;
        public readonly List<Vector3> Positions = new List<Vector3>();
        public readonly List<Quaternion> Rotations = new List<Quaternion>();
        public readonly List<bool> Active = new List<bool>();
        public readonly List<bool> Emitting = new List<bool>();
        public readonly List<(int Sample, Gradient Gradient)> Gradients = new List<(int, Gradient)>();

        public TrailTrack(TrailRenderer trail, int first)
        {
            Trail = trail;
            First = first;
        }

        public Gradient GradientAt(int sample)
        {
            Gradient found = null;
            foreach ((int Sample, Gradient Gradient) g in Gradients)
            {
                if (g.Sample <= sample) found = g.Gradient;
            }
            return found;
        }
    }

    // 추가 생성(21일차, ④): 선(다리 밧줄·점프 궤적). 점 위치를 매 프레임 스크립트가 고치므로 점 목록째 담는다.
    internal sealed class LineTrack
    {
        public readonly LineRenderer Line;
        public readonly int First;
        public readonly List<bool> Enabled = new List<bool>();
        public readonly List<int> Starts = new List<int>();
        public readonly List<int> Counts = new List<int>();
        public readonly List<Vector3> Points = new List<Vector3>();

        public LineTrack(LineRenderer line, int first)
        {
            Line = line;
            First = first;
        }
    }

    // 추가 생성(21일차, ④): 켜고 끄는 그림(낙석 떨어질 자리 표시).
    internal sealed class SpriteTrack
    {
        public readonly SpriteRenderer Sprite;
        public readonly int First;
        public readonly List<bool> Enabled = new List<bool>();

        public SpriteTrack(SpriteRenderer sprite, int first)
        {
            Sprite = sprite;
            First = first;
        }
    }

    internal struct EmitEvent
    {
        public float Time;
        public ParticleSystem System;
        public ParticleSystem.EmitParams Emit;
        public int Count;
    }

    internal struct ImpulseEvent
    {
        public float Time;
        public CinemachineImpulseSource Source;
        public Vector3 Velocity;
    }

    // 기록 한 판. 카메라 연출(TractionReplayShots)은 바이크 위치·구간 시각·공중에 뜬 때를 읽는다.
    public sealed class Take
    {
        public readonly List<float> Times = new List<float>(InitialSamples);       // 탈 때 실제 시간(초)
        public readonly List<float> GameTimes = new List<float>(InitialSamples);   // 그때의 Time.time(속도 계산용)
        public readonly List<float> Scales = new List<float>(InitialSamples);      // 그때의 Time.timeScale
        public readonly List<bool> Grounded = new List<bool>(InitialSamples);
        public readonly List<Vector3> BikePositions = new List<Vector3>(InitialSamples);
        public readonly List<Quaternion> BikeRotations = new List<Quaternion>(InitialSamples);
        public readonly List<(string Name, float Time)> Sections = new List<(string, float)>();
        public float HitTime = -1f;   // 물체 돌파에서 처음 부딪친 때
        public float GoalTime = -1f;
        public int Retries;
        public Transform Bike;
        internal readonly List<Track> Tracks = new List<Track>();
        internal TractionAudioRecorder.Capture Audio;
        internal int SampleRate;
        internal AudioClip Clip;
        internal readonly List<TrailTrack> Trails = new List<TrailTrack>();   // 추가 생성(21일차, ④)
        internal readonly List<LineTrack> Lines = new List<LineTrack>();
        internal readonly List<SpriteTrack> Sprites = new List<SpriteTrack>();
        internal readonly List<EmitEvent> Emits = new List<EmitEvent>();
        internal readonly List<ImpulseEvent> Impulses = new List<ImpulseEvent>();

        public float Length => Times.Count > 0 ? Times[Times.Count - 1] : 0f;

        // t보다 늦지 않은 마지막 샘플 번호(이분 탐색).
        public int IndexAt(float t)
        {
            int lo = 0, hi = Times.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Times[mid] <= t) lo = mid;
                else hi = mid - 1;
            }
            return lo;
        }

        public Vector3 BikePositionAt(float t) => BikePositions[IndexAt(t)];
        public Quaternion BikeRotationAt(float t) => BikeRotations[IndexAt(t)];

        // 그 구간에 처음 들어간 때. 없으면 -1.
        public float SectionTime(string name)
        {
            foreach ((string Name, float Time) section in Sections)
            {
                if (section.Name == name) return section.Time;
            }
            return -1f;
        }

        // from~to 사이 주행 시간 배율 평균. 탈 때 이미 슬로 모션이었으면 다시 보기에서 더 느리게 하지 않으려고 본다.
        public float AverageScale(float from, float to)
        {
            int a = IndexAt(from), b = IndexAt(to);
            float sum = 0f;
            for (int i = a; i <= b; i++) sum += Scales[i];
            return sum / (b - a + 1);
        }

        // from~to 사이에서 가장 오래 두 바퀴가 다 뜬 구간(minSeconds 넘는 것만).
        public bool FindAirborne(float from, float to, float minSeconds, out float start, out float end)
        {
            start = end = -1f;
            float best = minSeconds, began = -1f;
            for (int i = IndexAt(from); i < Times.Count && Times[i] <= to; i++)
            {
                if (!Grounded[i])
                {
                    if (began < 0f) began = Times[i];
                    continue;
                }
                if (began >= 0f && Times[i] - began > best)
                {
                    best = Times[i] - began;
                    start = began;
                    end = Times[i];
                }
                began = -1f;
            }
            return start >= 0f;
        }
    }

    private TractionDownhillRun run;
    private TractionBikeController bike;
    private float nextFind;

    // 기록
    private Take recordingTake, readyTake;
    private bool recording;
    private float startUnscaled, nextScan, beginAt = -1f, lastStartedAt = float.NaN;
    private string lastSection;
    private int lastHits;
    private readonly Dictionary<Transform, Track> trackOf = new Dictionary<Transform, Track>();
    private readonly HashSet<Transform> scannedRoots = new HashSet<Transform>();
    private readonly List<Transform> childBuffer = new List<Transform>();
    private TractionAudioRecorder.Tap audioTap;
    private readonly HashSet<Component> fxSeen = new HashSet<Component>();   // 추가 생성(21일차, ④): 이미 담은 자국·선·그림
    private Vector3[] lineBuffer = new Vector3[256];
    private float Now => Time.unscaledTime - startUnscaled;

    // 다시 보기
    private Take playingTake;
    private bool playing;
    // 수정(21일차): 다시 보기 시작 직후 F9로 끄지 못하게 막는 시간(초)과 그 끝 시각
    private const float StopKeyGrace = 1.5f;
    private float stopKeyReadyAt;
    private float clock, speed = 1f;
    private int cursor, cut;
    private int emitCursor, impulseCursor;   // 추가 생성(21일차, ④): 다음에 다시 낼 입자·흔들림 번호
    private TractionReplayShots shots;
    private AudioSource rideAudio;
    private SimulationMode savedSimulation;
    private readonly List<Behaviour> frozen = new List<Behaviour>();
    private readonly List<(Rigidbody Body, RigidbodyInterpolation Interpolation)> bodies = new List<(Rigidbody, RigidbodyInterpolation)>();
    private readonly List<AudioSource> pausedSources = new List<AudioSource>();

    // 화면 글씨
    private string notice;
    private float noticeUntil;
    private GUIStyle style;

    // 편집기에서 도메인 다시 읽기를 끈 경우에도 Play마다 새로 시작하게 정적 값을 비운다(이벤트 구독은 편집기 쪽 것이라 남긴다).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
        BikeVelocity = Vector3.zero;
        BikeForwardSpeed = 0f;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateOnPlay()
    {
        if (instance != null) return;
        GameObject go = new GameObject("Replay");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<TractionReplay>();
    }

    // 편집기 쪽(영상 저장)이 알릴 말을 화면 아래에 잠깐 띄운다.
    public static void Notify(string text)
    {
        if (instance != null) instance.Show(text, 6f);
    }

    private void OnDestroy()
    {
        StopAudioCapture();
        if (playing)
        {
            Time.timeScale = 1f;
            Physics.simulationMode = savedSimulation;
        }
        if (instance == this) instance = null;
    }

    private void Update()
    {
        if (run == null)
        {
            if (Time.unscaledTime < nextFind) return;
            nextFind = Time.unscaledTime + 1f;
            run = FindAnyObjectByType<TractionDownhillRun>();
            if (run == null) return;
        }

        HandleKeys();
        if (playing)
        {
            Advance();
            return;
        }
        if (!run.IsManualRun) return;

        // 처음부터 시작한 새 판(Play 시작, 골인 뒤 F7)이면 기록을 새로 시작한다. 바이크를 출발점에 옮기는 것은 다음 물리 스텝이라 조금 뒤에 시작한다.
        if (run.RunStartedAt != lastStartedAt && run.RunRetries == 0 && !run.RunFinished)
        {
            lastStartedAt = run.RunStartedAt;
            beginAt = Time.time + 0.05f;
        }
        if (beginAt >= 0f && Time.time >= beginAt)
        {
            beginAt = -1f;
            BeginRecording();
        }
        if (!recording) return;

        float now = Time.unscaledTime - startUnscaled;
        recordingTake.Retries = run.RunRetries;
        if (run.RunFinished && recordingTake.GoalTime < 0f) recordingTake.GoalTime = now;
        if (recordingTake.GoalTime >= 0f && now >= recordingTake.GoalTime + AfterGoal || now >= MaxSeconds) EndRecording();
    }

    private void LateUpdate()
    {
        if (!recording || playing) return;
        float now = Time.unscaledTime - startUnscaled;

        string section = run.SectionName;
        bool sectionChanged = section != lastSection;
        if (sectionChanged)
        {
            lastSection = section;
            recordingTake.Sections.Add((section, now));
        }
        // 다리·물체는 구간에 들어갈 때 새로 짓는다 — 바뀐 순간 바로 찾아야 처음 움직임을 놓치지 않는다.
        if (sectionChanged || now >= nextScan)
        {
            nextScan = now + ScanInterval;
            Scan();
        }

        int hits = HitCount();
        if (hits > lastHits && recordingTake.HitTime < 0f && section == TractionReplayShots.Objects) recordingTake.HitTime = now;
        lastHits = hits;

        List<float> times = recordingTake.Times;
        if (times.Count > 0 && now - times[times.Count - 1] < SampleInterval - 0.002f) return;
        Sample(now);
    }

    // ---------- 기록

    private void BeginRecording()
    {
        // 골인한 판의 피날레를 담는 중에 처음부터 다시 시작했으면, 그 판을 먼저 다시 볼 판으로 넘긴다.
        if (recording) EndRecording();
        bike = FindAnyObjectByType<TractionBikeController>();
        if (bike == null) return;
        recordingTake = new Take { Bike = bike.transform };
        trackOf.Clear();
        scannedRoots.Clear();
        fxSeen.Clear();
        startUnscaled = Time.unscaledTime;
        nextScan = 0f;
        lastSection = null;
        lastHits = HitCount();
        StartAudioCapture();
        recording = true;
    }

    // 골인 뒤 피날레까지 담았으면(또는 F9로 일찍 끊으면) 다시 볼 판으로 넘긴다. 골인 못 한 판은 앞 판을 지우지 않는다.
    private void EndRecording()
    {
        recording = false;
        StopAudioCapture();
        if (recordingTake.GoalTime >= 0f || readyTake == null) readyTake = recordingTake;
        recordingTake = null;
        string retries = readyTake.Retries > 0 ? $" (다시 선 {readyTake.Retries}번 — 순간이동이 보임)" : "";
        Show($"다시 보기 준비됨{retries} · F9 보기 · Shift+F9 영상 파일로 · 1·2 연출 A·B (지금 {CutName})", 10f);
    }

    private string CutName => cut == 0 ? "A" : "B";

    private static int HitCount() =>
        TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Barrel) + TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Crate) +
        TractionImpactAudio.PlayedOf(TractionImpactAudio.Kind.Log);

    // 씬의 강체·애니메이터를 찾아 아직 안 담은 것을 담는다.
    private void Scan()
    {
        foreach (Rigidbody body in FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)) AddHierarchy(body.transform);
        foreach (Animator animator in FindObjectsByType<Animator>(FindObjectsSortMode.None)) AddHierarchy(animator.transform);
        // 추가 생성(21일차, ④): 스키드 자국은 풀에 꺼진 채 있다가 쓰이므로 꺼진 것까지 찾는다.
        int first = recordingTake.Times.Count;
        foreach (TrailRenderer trail in FindObjectsByType<TrailRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (fxSeen.Add(trail)) recordingTake.Trails.Add(new TrailTrack(trail, first));
        }
        foreach (LineRenderer line in FindObjectsByType<LineRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (fxSeen.Add(line)) recordingTake.Lines.Add(new LineTrack(line, first));
        }
        foreach (SpriteRenderer sprite in FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (fxSeen.Add(sprite)) recordingTake.Sprites.Add(new SpriteTrack(sprite, first));
        }
    }

    // 그 물체와 아래 전부, 그리고 위쪽 부모를 담는다(부모가 움직이면 자식도 같이 움직이므로). 카메라는 빼다 — 다시 보기 카메라가 따로 있다.
    private void AddHierarchy(Transform root)
    {
        if (!scannedRoots.Add(root) || IsCamera(root)) return;
        for (Transform up = root.parent; up != null; up = up.parent) AddTrack(up);
        root.GetComponentsInChildren(true, childBuffer);
        foreach (Transform t in childBuffer)
        {
            if (!IsCamera(t)) AddTrack(t);
        }
    }

    private static bool IsCamera(Transform t) =>
        t.GetComponentInParent<Camera>(true) != null || t.GetComponentInParent<Unity.Cinemachine.CinemachineVirtualCameraBase>(true) != null;

    private void AddTrack(Transform t)
    {
        if (trackOf.ContainsKey(t)) return;
        int depth = 0;
        for (Transform p = t.parent; p != null; p = p.parent) depth++;
        int first = recordingTake.Times.Count;
        Track track = new Track(t, first, depth, Mathf.Max(256, InitialSamples - first));
        trackOf.Add(t, track);
        recordingTake.Tracks.Add(track);
    }

    private void Sample(float now)
    {
        Take take = recordingTake;
        take.Times.Add(now);
        take.GameTimes.Add(Time.time);
        take.Scales.Add(Time.timeScale);
        take.Grounded.Add(bike.IsGrounded);
        take.BikePositions.Add(take.Bike.position);
        take.BikeRotations.Add(take.Bike.rotation);
        foreach (Track track in take.Tracks)
        {
            Transform t = track.Transform;
            if (t == null) continue;   // 부서진 것(다시 지은 다리의 옛 판)은 거기서 끝난다
            t.GetLocalPositionAndRotation(out Vector3 position, out Quaternion rotation);
            track.Positions.Add(position);
            track.Rotations.Add(rotation);
            track.Active.Add(t.gameObject.activeSelf);
        }
        SampleEffects(take);
    }

    // 추가 생성(21일차, ④): 자국·선·그림의 지금 상태를 담는다.
    private void SampleEffects(Take take)
    {
        int sample = take.Times.Count - 1;
        foreach (TrailTrack track in take.Trails)
        {
            TrailRenderer trail = track.Trail;
            if (trail == null) continue;
            bool emitting = trail.emitting && trail.gameObject.activeInHierarchy;
            // 색은 그리기 시작할 때만 읽는다(colorGradient는 읽을 때마다 새 객체를 만든다).
            if (emitting && (track.Emitting.Count == 0 || !track.Emitting[track.Emitting.Count - 1])) track.Gradients.Add((sample, trail.colorGradient));
            track.Positions.Add(trail.transform.position);
            track.Rotations.Add(trail.transform.rotation);
            track.Active.Add(trail.gameObject.activeSelf);
            track.Emitting.Add(emitting);
        }
        foreach (LineTrack track in take.Lines)
        {
            LineRenderer line = track.Line;
            if (line == null) continue;
            int count = line.positionCount;
            if (lineBuffer.Length < count) lineBuffer = new Vector3[count * 2];
            line.GetPositions(lineBuffer);
            track.Enabled.Add(line.enabled && line.gameObject.activeInHierarchy);
            track.Starts.Add(track.Points.Count);
            track.Counts.Add(count);
            for (int i = 0; i < count; i++) track.Points.Add(lineBuffer[i]);
        }
        foreach (SpriteTrack track in take.Sprites)
        {
            if (track.Sprite != null) track.Enabled.Add(track.Sprite.enabled && track.Sprite.gameObject.activeInHierarchy);
        }
    }

    // 그 판 소리: 듣는 쪽의 최종 소리를 소리 녹음기(F8)와 같은 탭으로 받는다. 기록 시계 0초 = 소리 0번째 샘플.
    private void StartAudioCapture()
    {
        AudioListener listener = FindAnyObjectByType<AudioListener>();
        if (listener == null) return;
        recordingTake.SampleRate = AudioSettings.outputSampleRate;
        recordingTake.Audio = new TractionAudioRecorder.Capture { Samples = new short[(int)(AudioSettings.outputSampleRate * 2 * (MaxSeconds + 10f))] };
        audioTap = listener.gameObject.AddComponent<TractionAudioRecorder.Tap>();
        audioTap.Target = recordingTake.Audio;
    }

    private void StopAudioCapture()
    {
        if (audioTap == null) return;
        audioTap.Target = null;
        Destroy(audioTap);
        audioTap = null;
    }

    // ---------- 다시 보기

    private void HandleKeys()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null) return;
        if (!playing && keyboard.digit1Key.wasPressedThisFrame) { cut = 0; Show("연출 A", 3f); }
        if (!playing && keyboard.digit2Key.wasPressedThisFrame) { cut = 1; Show("연출 B", 3f); }
        if (!keyboard.f9Key.wasPressedThisFrame) return;
        if (playing)
        {
            // 수정(21일차): 시작하고 StopKeyGrace초 안에 들어온 F9는 버린다 — 12-05 Shift+F9 영상 두 번이 3초·0.7초 만에 F9(HandleKeys)로 끊겨
            //   빈 파일·0.7초 파일만 남았다(사용자는 두 번째를 끈 줄 몰랐음). 두 번 눌림이든 키를 누른 채 입력이 다시 잡힌 것이든 시작 직후는 막는다.
            if (Time.realtimeSinceStartup >= stopKeyReadyAt) StopPlayback();
            return;
        }
        // 피날레 도중에 누르면 거기까지 담고 바로 튼다. 골인 전이면 그 판은 버리고 앞서 골인한 판을 튼다(다시 보기 동작을 기록하지 않게).
        if (recording) EndRecording();
        bool video = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
        StartPlayback(video);
    }

    private void StartPlayback(bool video)
    {
        Take take = readyTake;
        if (take == null || take.Times.Count < 2 || take.Bike == null)
        {
            Show("다시 볼 판이 없다 — 골인까지 한 판 타면 생긴다", 4f);
            return;
        }
        playingTake = take;
        notice = null;
        Freeze();
        ResetEffects(take);
        shots = new TractionReplayShots(take, cut);
        playing = true;
        stopKeyReadyAt = Time.realtimeSinceStartup + StopKeyGrace;   // 수정(21일차): 실제 시각 — 리코더가 고정 프레임으로 뽑아도 사람 손 기준
        clock = 0f;
        cursor = 0;
        speed = shots.SpeedAt(0f);
        Apply(0f);
        foreach (Cloth cloth in FindObjectsByType<Cloth>(FindObjectsSortMode.None)) cloth.ClearTransformMotion();
        Time.timeScale = Mathf.Max(0.01f, speed * take.Scales[0]);

        AudioClip clip = BuildClip(take);
        if (clip != null)
        {
            if (rideAudio == null)
            {
                rideAudio = gameObject.AddComponent<AudioSource>();
                rideAudio.playOnAwake = false;
                rideAudio.spatialBlend = 0f;
                rideAudio.priority = 0;
            }
            rideAudio.clip = clip;
            rideAudio.pitch = speed;
            rideAudio.time = 0f;
            rideAudio.Play();
        }
        if (video) VideoRequested?.Invoke($"Replay_{CutName}_{DateTime.Now:MMdd_HHmmss}");
    }

    private void StopPlayback()
    {
        playing = false;
        Apply(playingTake.Length);
        if (rideAudio != null) rideAudio.Stop();
        shots.Dispose();
        shots = null;
        Unfreeze();
        Time.timeScale = 1f;
        BikeVelocity = Vector3.zero;
        BikeForwardSpeed = 0f;
        foreach (Cloth cloth in FindObjectsByType<Cloth>(FindObjectsSortMode.None)) cloth.ClearTransformMotion();
        PlaybackStopped?.Invoke();
    }

    // 다시 보기 시계를 민다. 재생 속도 = 연출의 슬로 모션 배율. 게임 시간 배율은 거기에 탈 때의 배율을 곱한 것(머리카락·시네머신 감쇠가 따라 느려진다).
    private void Advance()
    {
        // 소리 설정 창(Esc)이 게임을 멈춘 동안은 다시 보기도 멈춘다.
        if (TractionSoundSettings.IsOpen)
        {
            if (rideAudio != null && rideAudio.isPlaying) rideAudio.Pause();
            return;
        }
        // 리코더가 고정 프레임으로 뽑을 때는 Time.deltaTime이 (1/60초 × timeScale)로 들어온다. timeScale로 나눠 "실제 한 프레임"을 얻는다.
        float frame = Time.timeScale > 0f ? Time.deltaTime / Time.timeScale : Time.unscaledDeltaTime;
        clock += frame * speed;
        if (clock >= playingTake.Length)
        {
            StopPlayback();
            return;
        }
        speed = Mathf.MoveTowards(speed, shots.SpeedAt(clock), frame * SpeedChangeRate);
        Apply(clock);
        PlayEvents();
        shots.Update(clock);
        Time.timeScale = Mathf.Max(0.01f, speed * playingTake.Scales[cursor]);

        if (rideAudio != null && rideAudio.clip != null && clock < rideAudio.clip.length)
        {
            if (!rideAudio.isPlaying) rideAudio.UnPause();
            rideAudio.pitch = speed;
            // 소리는 오디오 시계로 따로 흐르므로 0.08초 넘게 벌어지면 맞춘다.
            if (Mathf.Abs(rideAudio.time - clock) > 0.08f) rideAudio.time = clock;
        }
    }

    // 시계 t의 자세를 놓는다. 앞뒤 샘플 사이는 위치는 직선, 회전은 Slerp로 잇는다. 부모(깊이가 얕은 것)부터 놓는다.
    private void Apply(float t)
    {
        Take take = playingTake;
        List<float> times = take.Times;
        while (cursor + 1 < times.Count && times[cursor + 1] <= t) cursor++;
        while (cursor > 0 && times[cursor] > t) cursor--;
        int next = Mathf.Min(cursor + 1, times.Count - 1);
        float span = times[next] - times[cursor];
        float a = span > 1e-5f ? Mathf.Clamp01((t - times[cursor]) / span) : 0f;

        foreach (Track track in take.Tracks)
        {
            Transform target = track.Transform;
            int count = track.Positions.Count;
            if (target == null || count == 0) continue;
            int i0 = Mathf.Clamp(cursor - track.First, 0, count - 1), i1 = Mathf.Clamp(next - track.First, 0, count - 1);
            bool active = track.Active[i0];
            if (target.gameObject.activeSelf != active) target.gameObject.SetActive(active);
            Vector3 p0 = track.Positions[i0], p1 = track.Positions[i1];
            Vector3 position = (p1 - p0).sqrMagnitude > SnapSqr ? p0 : Vector3.LerpUnclamped(p0, p1, a);
            target.SetLocalPositionAndRotation(position, Quaternion.Slerp(track.Rotations[i0], track.Rotations[i1], a));
        }

        ApplyEffects(take, next, a);

        float gameSpan = take.GameTimes[next] - take.GameTimes[cursor];
        BikeVelocity = gameSpan > 1e-4f ? (take.BikePositions[next] - take.BikePositions[cursor]) / gameSpan : Vector3.zero;
        BikeForwardSpeed = Vector3.Dot(BikeVelocity, take.BikeRotations[cursor] * Vector3.forward);
    }

    // 추가 생성(21일차, ④): 다시 보기를 시작할 때 탈 때 남은 입자·자국을 지우고, 적어 둔 입자·흔들림을 처음부터 다시 낸다.
    private void ResetEffects(Take take)
    {
        emitCursor = impulseCursor = 0;
        HashSet<ParticleSystem> cleared = new HashSet<ParticleSystem>();
        foreach (EmitEvent e in take.Emits)
        {
            if (e.System != null && cleared.Add(e.System)) e.System.Clear(true);
        }
        foreach (TrailTrack track in take.Trails)
        {
            if (track.Trail == null) continue;
            track.Trail.emitting = false;
            track.Trail.Clear();
        }
    }

    // 추가 생성(21일차, ④): 시계가 지난 입자·흔들림을 낸다. 입자는 게임 시간으로 움직이므로 슬로 모션이면 같이 느려진다.
    private void PlayEvents()
    {
        List<EmitEvent> emits = playingTake.Emits;
        for (; emitCursor < emits.Count && emits[emitCursor].Time <= clock; emitCursor++)
        {
            EmitEvent e = emits[emitCursor];
            if (e.System != null) e.System.Emit(e.Emit, e.Count);
        }
        List<ImpulseEvent> impulses = playingTake.Impulses;
        for (; impulseCursor < impulses.Count && impulses[impulseCursor].Time <= clock; impulseCursor++)
        {
            ImpulseEvent e = impulses[impulseCursor];
            if (e.Source != null) e.Source.GenerateImpulse(e.Velocity);
        }
    }

    // 추가 생성(21일차, ④): 자국·선·그림을 시계 자리로. 자국은 그리기 시작하는 순간 그 자리로 옮기고 비운 뒤 그 판의 색으로 그린다(풀 재사용과 같은 순서).
    private void ApplyEffects(Take take, int next, float a)
    {
        foreach (TrailTrack track in take.Trails)
        {
            TrailRenderer trail = track.Trail;
            int count = track.Positions.Count;
            if (trail == null || count == 0) continue;
            int i0 = Mathf.Clamp(cursor - track.First, 0, count - 1), i1 = Mathf.Clamp(next - track.First, 0, count - 1);
            GameObject go = trail.gameObject;
            if (!track.Active[i0])
            {
                trail.emitting = false;
                if (go.activeSelf) go.SetActive(false);
                continue;
            }
            if (!go.activeSelf) go.SetActive(true);
            Vector3 p0 = track.Positions[i0], p1 = track.Positions[i1];
            trail.transform.SetPositionAndRotation((p1 - p0).sqrMagnitude > SnapSqr ? p0 : Vector3.LerpUnclamped(p0, p1, a), track.Rotations[i0]);
            bool emitting = track.Emitting[i0];
            if (emitting && !trail.emitting)
            {
                trail.Clear();
                Gradient gradient = track.GradientAt(cursor);
                if (gradient != null) trail.colorGradient = gradient;
                trail.emitting = true;
            }
            else if (!emitting && trail.emitting) trail.emitting = false;
        }
        foreach (LineTrack track in take.Lines)
        {
            LineRenderer line = track.Line;
            int count = track.Enabled.Count;
            if (line == null || count == 0) continue;
            int i0 = Mathf.Clamp(cursor - track.First, 0, count - 1), i1 = Mathf.Clamp(next - track.First, 0, count - 1);
            if (line.enabled != track.Enabled[i0]) line.enabled = track.Enabled[i0];
            int n = track.Counts[i0], s0 = track.Starts[i0], s1 = track.Starts[i1];
            bool blend = track.Counts[i1] == n;
            if (line.positionCount != n) line.positionCount = n;
            for (int j = 0; j < n; j++) line.SetPosition(j, blend ? Vector3.LerpUnclamped(track.Points[s0 + j], track.Points[s1 + j], a) : track.Points[s0 + j]);
        }
        foreach (SpriteTrack track in take.Sprites)
        {
            int count = track.Enabled.Count;
            if (track.Sprite == null || count == 0) continue;
            bool on = track.Enabled[Mathf.Clamp(cursor - track.First, 0, count - 1)];
            if (track.Sprite.enabled != on) track.Sprite.enabled = on;
        }
    }

    // 물리·주행 스크립트·애니메이터·다른 카메라(골인 피날레)·지금 나는 소리를 멈춘다. 끝나면 Unfreeze가 그대로 되돌린다.
    private void Freeze()
    {
        // 처음 한 번 깊이 순서로 정렬해 두면 Apply에서 부모가 늘 먼저 놓인다.
        playingTake.Tracks.Sort((x, y) => x.Depth.CompareTo(y.Depth));
        savedSimulation = Physics.simulationMode;
        Physics.simulationMode = SimulationMode.Script;
        frozen.Clear();
        foreach (MonoBehaviour behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
        {
            if (behaviour.enabled && ShouldFreeze(behaviour)) Disable(behaviour);
        }
        foreach (Animator animator in FindObjectsByType<Animator>(FindObjectsSortMode.None))
        {
            if (animator.enabled) Disable(animator);
        }
        Camera main = Camera.main;
        foreach (Camera camera in FindObjectsByType<Camera>(FindObjectsSortMode.None))
        {
            if (camera != main && camera.enabled) Disable(camera);
        }
        // 보간(Interpolate)이 켜진 강체는 물리가 멈춰도 지난 물리 자세로 Transform을 되돌릴 수 있어 끈다.
        bodies.Clear();
        foreach (Rigidbody body in FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            bodies.Add((body, body.interpolation));
            body.interpolation = RigidbodyInterpolation.None;
        }
        pausedSources.Clear();
        foreach (AudioSource source in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
        {
            if (source == rideAudio || !source.isPlaying) continue;
            source.Pause();
            pausedSources.Add(source);
        }
    }

    private void Disable(Behaviour behaviour)
    {
        behaviour.enabled = false;
        frozen.Add(behaviour);
    }

    private void Unfreeze()
    {
        foreach (Behaviour behaviour in frozen)
        {
            if (behaviour != null) behaviour.enabled = true;
        }
        frozen.Clear();
        foreach ((Rigidbody Body, RigidbodyInterpolation Interpolation) saved in bodies)
        {
            if (saved.Body != null) saved.Body.interpolation = saved.Interpolation;
        }
        bodies.Clear();
        foreach (AudioSource source in pausedSources)
        {
            if (source != null) source.UnPause();
        }
        pausedSources.Clear();
        Physics.simulationMode = savedSimulation;
        Physics.SyncTransforms();
    }

    // 끄는 것: 우리 주행·세계 스크립트(Traction*)와 걷기·마우스 시점. 남기는 것: 머리카락 바람·소리 설정 창·소리 녹음기·충돌음 재생기.
    private bool ShouldFreeze(MonoBehaviour behaviour)
    {
        if (behaviour == this) return false;
        string typeName = behaviour.GetType().Name;
        if (typeName == "SimpleCharacterMovement" || typeName == "MouseLookPivot") return true;
        // 추가 생성(21일차): 렉 미터(com.dhs.lagmeter)도 끈다 — 화면 오른쪽 위 패널(OnGUI)이 Shift+F9 영상에 그대로 찍혔다(12-05 Replay_A_1205_171143).
        //   다시 보기 중에는 물리가 멈춰 잴 것도 없고, 렉 미터 녹화 키 F9가 다시 보기 F9와 겹쳐 다시 보기를 끝낼 때 기록이 끊기던 것도 함께 막는다.
        //   렉 미터에는 패널만 숨기는 공개 함수가 없어 컴포넌트를 끄고(Update·OnGUI가 멈춤, OnDisable은 없어 녹화 중이던 기록은 그대로) 끝나면 Unfreeze가 다시 켠다.
        //   그래서 "Play 시작부터 녹화" 기록에는 다시 보기 동안의 줄이 빠진다.
        if (behaviour is DHS.Diagnostics.LagMeter) return true;
        if (!typeName.StartsWith("Traction", StringComparison.Ordinal)) return false;
        return !(behaviour is TractionClothWind || behaviour is TractionSoundSettings || behaviour is TractionAudioRecorder ||
                 behaviour is TractionImpactAudio);
    }

    // 녹음한 소리를 AudioClip으로(처음 틀 때 한 번).
    private static AudioClip BuildClip(Take take)
    {
        if (take.Clip != null) return take.Clip;
        TractionAudioRecorder.Capture capture = take.Audio;
        if (capture == null) return null;
        int count, channels;
        lock (capture)
        {
            count = capture.Count;
            channels = capture.Channels;
        }
        int frames = count / channels;
        if (frames == 0) return null;
        float[] data = new float[frames * channels];
        for (int i = 0; i < data.Length; i++) data[i] = capture.Samples[i] / 32767f;
        AudioClip clip = AudioClip.Create("ReplayRideAudio", frames, channels, take.SampleRate, false);
        clip.SetData(data, 0);
        take.Clip = clip;
        take.Audio = null;   // short 배열은 더 쓰지 않는다
        return clip;
    }

    // ---------- 화면 글씨(다시 보기 중에는 안 띄운다 — 영상에 찍힌다)

    private void Show(string text, float seconds)
    {
        notice = text;
        noticeUntil = Time.unscaledTime + seconds;
    }

    private void OnGUI()
    {
        if (playing) return;
        string text = notice != null && Time.unscaledTime < noticeUntil ? notice
                    : readyTake != null && run != null && run.RunFinished && !recording
                        ? $"F9 다시 보기 · Shift+F9 영상 파일로 · 1·2 연출 A·B (지금 {CutName})" : null;
        if (text == null) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 18, alignment = TextAnchor.MiddleCenter };
        GUI.Label(new Rect(0f, Screen.height * 0.88f, Screen.width, 30f), text, style);
    }
}
