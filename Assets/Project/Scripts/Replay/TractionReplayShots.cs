using System.Collections.Generic;
using Unity.Cinemachine;
using Unity.Cinemachine.TargetTracking;
using UnityEngine;

// 추가 생성(21일차): 다시 보기 연출 — 기록(TractionReplay.Take)을 보고 시네머신 카메라를 놓고, 언제 어느 카메라로 자를지·어디를 느리게 할지 정한다.
//
// 편집 점 표(사용자와 정함): 출발 → 물체 돌파(부딪는 순간 0.35배) → 벽 타기 → 출렁다리(0.6배) → 협곡 점프(공중 0.3배) → 골인.
//   - 카메라 자리는 손으로 놓지 않고 기록에서 계산한다. 점프 옆 카메라는 공중 궤적 가운데에서 옆으로 24 m, 착지 카메라는 착지점 옆 낮게.
//     코스를 고쳐도 다시 놓을 필요가 없다.
//   - 따라가는 카메라는 시네머신 CinemachineFollow(바이크 기준 자리, 기울기는 빼고 방향만 따름) + CinemachineRotationComposer(라이더를 화면 가운데에).
//     고정 카메라는 자리만 두고 RotationComposer로 바이크를 돌아본다.
//   - 카메라를 바꿀 때는 자른다(Cut). 시네머신 기본값은 2초 섞기라 다시 보기 동안만 바꿨다가 되돌린다.
//   - 연출 A·B는 같은 판을 다른 각도로 찍는다. 느려지는 구간이 같아서 편집할 때 두 영상을 같은 순간에서 번갈아 자를 수 있다.
public sealed class TractionReplayShots
{
    // 구간 이름(TractionDownhillRun의 AddSection과 같은 글자).
    public const string Objects = "물체 돌파", Wall = "벽 타기", Bridge = "출렁다리", Canyon = "협곡 점프";

    private const float RootHeight = 0.62f;   // 바이크 기준점이 노면 위로 떠 있는 높이(PlaceAt과 같은 값) — 땅 높이 카메라를 놓을 때 뺀다
    private const float MinShot = 0.3f;       // 이보다 짧은 컷은 버린다

    private struct Shot
    {
        public float Start;
        public CinemachineCamera Camera;
    }

    private struct Slow
    {
        public float From, To, Speed;
    }

    private readonly List<Shot> shots = new List<Shot>();
    private readonly List<Slow> slows = new List<Slow>();
    private readonly TractionReplay.Take take;
    private readonly Transform bike;
    private readonly GameObject root;
    private readonly float farClip;
    private readonly CinemachineBrain brain;
    private readonly bool addedBrain;
    private readonly CinemachineBlendDefinition savedBlend;
    private int current = -1;

    public TractionReplayShots(TractionReplay.Take take, int cut)
    {
        this.take = take;
        bike = take.Bike;
        Camera main = Camera.main;
        farClip = main != null ? main.farClipPlane : 2000f;
        if (main != null)
        {
            brain = main.GetComponent<CinemachineBrain>();
            if (brain == null)
            {
                brain = main.gameObject.AddComponent<CinemachineBrain>();
                addedBrain = true;
            }
            savedBlend = brain.DefaultBlend;
            brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f);
        }
        root = new GameObject("ReplayCameras");
        Plan(cut == 0);
    }

    // 시계 t에서의 재생 속도(1 = 탈 때 그대로).
    public float SpeedAt(float t)
    {
        foreach (Slow slow in slows)
        {
            if (t >= slow.From && t < slow.To) return slow.Speed;
        }
        return 1f;
    }

    // 시계가 다음 컷을 넘으면 그 카메라만 켠다(우선순위가 같으면 시네머신은 켜져 있는 것 중 마지막에 켠 것을 쓴다).
    public void Update(float t)
    {
        int index = -1;
        for (int i = 0; i < shots.Count && shots[i].Start <= t; i++) index = i;
        if (index == current) return;
        if (current >= 0) shots[current].Camera.gameObject.SetActive(false);
        current = index;
        if (current >= 0) shots[current].Camera.gameObject.SetActive(true);
    }

    public void Dispose()
    {
        Object.Destroy(root);
        if (brain == null) return;
        if (addedBrain) Object.Destroy(brain);
        else brain.DefaultBlend = savedBlend;
    }

    // 편집 점 표대로 컷과 느린 구간을 만든다. 표시(마커)를 못 찾은 구간은 건너뛴다.
    private void Plan(bool a)
    {
        float wall = take.SectionTime(Wall), bridge = take.SectionTime(Bridge), canyon = take.SectionTime(Canyon);
        // 물체 돌파는 첫 구간이라 들어간 때가 0초 — 대신 처음 부딪친 때를 쓴다. 못 찾으면 출발 3초 뒤로 본다.
        float hit = take.HitTime >= 0f ? take.HitTime : 3f;
        float end = take.GoalTime >= 0f ? take.GoalTime : take.Length;
        float air0 = -1f, air1 = -1f;
        bool jumped = canyon >= 0f && take.FindAirborne(canyon, end, 0.5f, out air0, out air1);

        // 출발: A는 앞 위에서 다가오는 바이크와 뒤로 쏟아지는 산사태, B는 뒤에서 낮게(속도감).
        Add(0f, a ? Follow("드론 앞", new Vector3(0f, 7f, 14f), 55f) : Follow("뒤 낮게", new Vector3(0f, 1.1f, -4.5f), 72f));
        // 물체 돌파: 부딪기 1초 전부터. 드럼통·상자·통나무가 질량대로 다르게 튀는 게 보이게 넓게.
        Add(hit - 1f, a ? Follow("정면 낮게", new Vector3(1f, 0.8f, 8f), 65f) : Follow("왼쪽 옆", new Vector3(-6f, 1.2f, 1.5f), 55f));
        Add(hit + 1.3f, a ? Follow("오른쪽 옆", new Vector3(5.5f, 1.3f, 0.5f), 55f) : Follow("뒤 낮게", new Vector3(0f, 1.1f, -4.5f), 72f));
        AddSlow(hit - 0.15f, hit + 1f, 0.35f);

        // 벽 타기: 벽 안에 카메라가 박히지 않게 옆 대신 뒤 위(A)·앞(B).
        if (wall >= 0f) Add(wall - 0.5f, a ? Follow("뒤 위", new Vector3(0f, 3.5f, -8f), 60f) : Follow("앞", new Vector3(0f, 1.8f, 9f), 60f));

        // 출렁다리: A는 판자 높이에서 다가오는 바이크 → 앞에서 뒤돌아보며 판이 무너지는 것, B는 위에서 내려다보기 → 뒤 낮게.
        if (bridge >= 0f)
        {
            if (a)
            {
                Vector3 p = take.BikePositionAt(bridge + 2.2f);
                Vector3 right = Flat(take.BikeRotationAt(bridge + 2.2f) * Vector3.right);
                Add(bridge - 0.3f, Fixed("판자 높이", p + right * 1.6f + Vector3.up * (0.1f - RootHeight), 60f));
                Add(bridge + 2.4f, Follow("뒤돌아보기", new Vector3(0f, 2.2f, 9f), 60f));
            }
            else
            {
                Add(bridge - 0.3f, Follow("위에서", new Vector3(3f, 11f, -6f), 55f));
                Add(bridge + 2.4f, Follow("뒤 낮게", new Vector3(0f, 1.1f, -4.5f), 72f));
            }
            AddSlow(bridge + 0.6f, bridge + 2.4f, 0.6f);
        }

        // 협곡 점프: A는 옆 멀리서 공중 궤적 전체 → 착지점 옆 낮게(서스펜션 눌림), B는 뒤에서 같이 날기 → 착지점 앞 옆에서 받기.
        if (jumped)
        {
            Vector3 mid = take.BikePositionAt((air0 + air1) * 0.5f), land = take.BikePositionAt(air1);
            Quaternion heading = take.BikeRotationAt(air0);
            Vector3 right = Flat(heading * Vector3.right), forward = Flat(heading * Vector3.forward);
            if (a)
            {
                Add(air0 - 0.8f, Fixed("점프 옆 멀리", mid + right * 24f + Vector3.up, 38f));
                Add(air0 + (air1 - air0) * 0.6f, Fixed("착지 낮게", land + right * 5f + forward * 4f + Vector3.up * (0.17f - RootHeight), 55f));
            }
            else
            {
                Add(air0 - 0.8f, Follow("같이 날기", new Vector3(0f, 1.4f, -6f), 62f));
                Add(air0 + (air1 - air0) * 0.5f, Fixed("착지 앞", land + forward * 14f + right * 3f + Vector3.up * (0.3f - RootHeight), 50f));
            }
            AddSlow(air0 + 0.1f, air1 + 0.5f, 0.3f);
        }

        // 골인: 직접 탈 때 나온 피날레 카메라(협곡 옆에서 산사태가 길을 덮는 장면) 자리 그대로. 없으면 높이 뒤에서.
        float after = jumped ? air1 + 1.2f : take.GoalTime;
        if (after >= 0f)
        {
            GameObject finale = GameObject.Find("DownhillFinale");
            Add(after, finale != null ? Locked("피날레", finale.transform.position, finale.transform.rotation, 50f)
                                     : Follow("드론 뒤", new Vector3(0f, 9f, -15f), 55f));
        }
    }

    // 컷을 시각 순서로 붙인다. 앞 컷과 너무 붙으면(시작이 MinShot 안) 앞 컷을 버린다 — 표시가 일찍 나온 판(첫 충돌이 1초 안)에서 생긴다.
    private void Add(float start, CinemachineCamera camera)
    {
        start = Mathf.Max(0f, start);
        while (shots.Count > 0 && start < shots[shots.Count - 1].Start + MinShot)
        {
            Object.Destroy(shots[shots.Count - 1].Camera.gameObject);
            shots.RemoveAt(shots.Count - 1);
        }
        shots.Add(new Shot { Start = start, Camera = camera });
    }

    // 탈 때 이미 느렸던 구간(점프 슬로 모션)은 그만큼 덜 늦춘다 — 겹치면 너무 길어진다.
    private void AddSlow(float from, float to, float gameRate)
    {
        float already = Mathf.Max(0.05f, take.AverageScale(Mathf.Max(0f, from), Mathf.Max(0f, to)));
        float speed = Mathf.Min(1f, gameRate / already);
        if (speed < 0.99f) slows.Add(new Slow { From = from, To = to, Speed = speed });
    }

    // 바이크 기준 자리를 따라가는 카메라. LockToTargetWithWorldUp: 바이크가 기울어도(린) 카메라는 수평을 지키고 방향만 따른다.
    private CinemachineCamera Follow(string name, Vector3 offset, float fov)
    {
        CinemachineCamera camera = Make(name, fov, bike);
        CinemachineFollow follow = camera.gameObject.AddComponent<CinemachineFollow>();
        TrackerSettings tracker = follow.TrackerSettings;
        tracker.BindingMode = BindingMode.LockToTargetWithWorldUp;
        tracker.PositionDamping = new Vector3(0.4f, 0.3f, 0.4f);
        follow.TrackerSettings = tracker;
        follow.FollowOffset = offset;
        Aim(camera);
        return camera;
    }

    // 그 자리에 서서 바이크를 돌아보는 카메라.
    private CinemachineCamera Fixed(string name, Vector3 position, float fov)
    {
        CinemachineCamera camera = Make(name, fov, bike);
        camera.transform.position = position;
        Aim(camera);
        return camera;
    }

    // 자리·방향을 그대로 두는 카메라(피날레처럼 장면을 보여 주는 컷).
    private CinemachineCamera Locked(string name, Vector3 position, Quaternion rotation, float fov)
    {
        CinemachineCamera camera = Make(name, fov, null);
        camera.transform.SetPositionAndRotation(position, rotation);
        return camera;
    }

    private CinemachineCamera Make(string name, float fov, Transform target)
    {
        GameObject go = new GameObject("Replay " + name);
        go.transform.SetParent(root.transform, false);
        go.SetActive(false);   // 컷이 될 때 켠다
        CinemachineCamera camera = go.AddComponent<CinemachineCamera>();
        camera.Target.TrackingTarget = target;
        LensSettings lens = camera.Lens;
        lens.FieldOfView = fov;
        lens.NearClipPlane = 0.1f;
        lens.FarClipPlane = farClip;
        camera.Lens = lens;
        camera.Priority.Value = 1000;   // 주행용 카메라보다 위
        go.AddComponent<CinemachineImpulseListener>();   // 추가 생성(21일차, ④): 낙석 흔들림을 다시 보기 카메라도 받는다
        return camera;
    }

    // 라이더(바이크 기준점 위 0.8 m)를 화면 가운데에, 살짝 늦게 따라가게.
    private static void Aim(CinemachineCamera camera)
    {
        CinemachineRotationComposer composer = camera.gameObject.AddComponent<CinemachineRotationComposer>();
        composer.TargetOffset = new Vector3(0f, 0.8f, 0f);
        composer.Damping = new Vector2(0.15f, 0.15f);
    }

    private static Vector3 Flat(Vector3 direction)
    {
        direction.y = 0f;
        return direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector3.forward;
    }
}
