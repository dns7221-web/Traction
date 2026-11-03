using System.Collections;
using UnityEngine;

// 추가 생성(14일차): 사고 연출과 자동 복귀.
//
// 울타리에 세게 박거나(TractionBarrierScrape.HardImpact) 바이크가 넘어지면(TractionBikeBalance.HasGivenUp) 사고로 본다.
// 사고가 나면 입력을 막고 → 잠깐 슬로 모션으로 넘어지는 장면을 보여 주고 → 화면을 어둡게 한 뒤 → 레이스 디렉터의 리스폰
// (마지막으로 정상 주행하던 지점에서 25 m 뒤, 트랙 방향)으로 도로 위에 다시 놓고 → 화면을 밝힌다.
// 레이싱 게임의 아케이드 방식(Burnout 류의 사고 장면 뒤 자동 재배치)을 따랐다. 지금까지는 넘어지면 누운 채 멈출 때까지 기다렸다가
// 사람이 T를 눌러야 했다.
//
// 연출 시간은 실제 시간(WaitForSecondsRealtime)으로 잰다. 슬로 모션 중에는 게임 시간이 느리게 가서, 게임 시간으로 재면 연출이
// timeScale만큼 늘어난다. 자동 완주 테스트처럼 timeScale을 1이 아닌 값으로 돌리는 중이면 슬로 모션은 건너뛴다(그쪽 배속을 덮어쓰지 않게).
//
// 연출 도중 다른 쪽이 먼저 리스폰하면(사람이 T를 누름, 완주 테스트가 되돌림) 레이스 디렉터의 Respawned 이벤트로 알고 연출을 끝낸다
// — 두 번 옮겨지지 않게.
//
// 레이스 디렉터가 시작할 때 자기 오브젝트에 없으면 붙인다. 값을 고정해 두려면 씬의 레이스 디렉터 오브젝트에 직접 붙이면 그것을 쓴다.
public class TractionCrashSequence : MonoBehaviour
{
    [Header("사고로 볼 것")]
    [Tooltip("울타리에 세게 박으면 사고(TractionBarrierScrape의 crashNormalSpeed 기준).")]
    [SerializeField] private bool crashOnHardImpact = true;
    [Tooltip("벽이 아니어도 바이크가 넘어지면(밸런스 포기) 사고로 보고 자동으로 도로 위에 놓는다.")]
    [SerializeField] private bool crashOnFall = true;

    [Header("연출(실제 시간, 초)")]
    [Tooltip("사고 순간 게임 속도. 넘어지는 장면을 천천히 보여 준다.")]
    [SerializeField, Range(0.05f, 1f)] private float slowMotionScale = 0.3f;
    [SerializeField] private float slowMotionSeconds = 0.8f;
    [Tooltip("슬로 모션이 끝난 뒤 정상 속도로 더 보여 주는 시간.")]
    [SerializeField] private float holdSeconds = 0.6f;
    [SerializeField] private float fadeOutSeconds = 0.35f;
    [SerializeField] private float fadeInSeconds = 0.35f;

    private TractionRaceDirector director;
    private TractionBikeController bike;
    private TractionBikeBalance balance;
    private TractionBarrierScrape scrape;

    private Coroutine running;
    private float fade;           // 0 = 투명, 1 = 검은 화면
    // 리스폰 직후 잠깐은 넘어짐을 보지 않는다. 밸런스의 HasGivenUp은 다음 물리 스텝에야 새로 재므로, 옮긴 직후 한 스텝은
    // 누워 있던 때의 값이 남아 있어 사고가 곧바로 다시 시작될 수 있다.
    private float ignoreFallsUntil;
    private bool changedTimeScale;
    private Texture2D black;

    // 지금 사고 연출 중인지. 완주 테스트·직접 주행 기록기가 사고를 세고, 연출이 끝날 때까지 기다리는 데 쓴다.
    public bool IsCrashing => running != null;
    // 마지막 사고의 이유와(벽 충돌이면) 벽에 수직으로 들어간 속도(m/s). 기록용.
    public string LastReason { get; private set; }
    public float LastImpactSpeed { get; private set; }
    // 넘어짐을 사고로 처리하는지. 완주 테스트가 넘어짐을 스스로 복구할지 이쪽에 맡길지 가른다.
    public bool HandlesFalls => crashOnFall;

    // 레이스 디렉터가 Awake에서 붙인 직후 부른다. 씬에 직접 붙여 둔 경우에도 레이스 디렉터가 같은 함수로 연결한다.
    public void Bind(TractionRaceDirector raceDirector, TractionBikeController targetBike)
    {
        Unbind();
        director = raceDirector;
        bike = targetBike;
        balance = bike != null ? bike.GetComponent<TractionBikeBalance>() : null;
        scrape = bike != null ? bike.GetComponent<TractionBarrierScrape>() : null;
        if (scrape != null) scrape.HardImpact += OnHardImpact;
        if (director != null) director.Respawned += OnRespawned;
    }

    private void Unbind()
    {
        if (scrape != null) scrape.HardImpact -= OnHardImpact;
        if (director != null) director.Respawned -= OnRespawned;
    }

    private void OnDestroy()
    {
        Unbind();
        RestoreTimeScale();
    }

    private void FixedUpdate()
    {
        if (!crashOnFall || running != null || balance == null || bike == null || !bike.InputEnabled) return;
        if (Time.time < ignoreFallsUntil) return;
        // 사람이 타고 있을 때만 본다. 아무도 안 탄 바이크가 쓰러져 있는 것은 사고가 아니다.
        if (balance.HasGivenUp) Begin("넘어짐", 0f);
    }

    private void OnHardImpact(float normalSpeed)
    {
        if (!crashOnHardImpact || running != null) return;
        Begin("벽 충돌", normalSpeed);
    }

    private void Begin(string reason, float impactSpeed)
    {
        LastReason = reason;
        LastImpactSpeed = impactSpeed;
        running = StartCoroutine(Run());
    }

    private IEnumerator Run()
    {
        bike.InputSuspended = true;
        if (scrape != null) scrape.Suppressed = true;

        // 1) 슬로 모션으로 넘어지는 장면. 완주 테스트 배속 중(timeScale ≠ 1)에는 건너뛴다.
        if (Mathf.Approximately(Time.timeScale, 1f))
        {
            Time.timeScale = slowMotionScale;
            changedTimeScale = true;
            yield return new WaitForSecondsRealtime(slowMotionSeconds);
            RestoreTimeScale();
        }
        yield return new WaitForSecondsRealtime(holdSeconds);

        // 2) 어두워졌다가 도로 위에 놓고 다시 밝아진다. 순간이동이 화면에 보이지 않게 가린다.
        yield return Fade(0f, 1f, fadeOutSeconds);
        running = null;           // 아래 Respawn이 부르는 OnRespawned가 연출을 "도중 중단"으로 처리하지 않게 먼저 끝낸다.
        director.Respawn();
        Finish();
        yield return Fade(1f, 0f, fadeInSeconds);
    }

    private IEnumerator Fade(float from, float to, float seconds)
    {
        for (float t = 0f; t < seconds; t += Time.unscaledDeltaTime)
        {
            fade = Mathf.Lerp(from, to, t / seconds);
            yield return null;
        }
        fade = to;
    }

    // 연출 도중 다른 쪽이 먼저 리스폰했다. 연출을 멈추고 상태만 되돌린다.
    // 연출 밖의 리스폰(T·F5)에도 넘어짐 판정을 잠깐 쉰다 — 누운 바이크를 T로 세운 직후에도 같은 이유로 사고가 다시 잡힌다.
    private void OnRespawned()
    {
        ignoreFallsUntil = Time.time + 0.5f;
        if (running == null) return;
        StopCoroutine(running);
        running = null;
        fade = 0f;
        Finish();
    }

    private void Finish()
    {
        ignoreFallsUntil = Time.time + 0.5f;
        RestoreTimeScale();
        if (bike != null) bike.InputSuspended = false;
        if (scrape != null) scrape.Suppressed = false;
    }

    private void RestoreTimeScale()
    {
        if (!changedTimeScale) return;
        changedTimeScale = false;
        Time.timeScale = 1f;
    }

    // 사고 문구와 어두워지는 화면. 레이스 디렉터의 HUD처럼 OnGUI로 그린다(UI 캔버스를 따로 두지 않는다).
    private void OnGUI()
    {
        if (running == null && fade <= 0f) return;

        if (fade > 0f)
        {
            if (black == null) black = Texture2D.whiteTexture;
            GUI.color = new Color(0f, 0f, 0f, fade);
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), black);
        }

        if (running != null)
        {
            GUIStyle style = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.RoundToInt(Screen.height * 0.08f),
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
            Rect rect = new Rect(0f, Screen.height * 0.3f, Screen.width, Screen.height * 0.15f);
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.Label(new Rect(rect.x + 3f, rect.y + 3f, rect.width, rect.height), "사고!", style);
            GUI.color = new Color(1f, 0.35f, 0.15f, 1f);
            GUI.Label(rect, "사고!", style);
        }
        GUI.color = Color.white;
    }
}
