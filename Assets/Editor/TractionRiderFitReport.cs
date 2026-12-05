using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations.Rigging;

// 추가 생성(14일차): 라이더 접점 진단 — 탄 상태에서 손·발이 소켓(손잡이·발판)에 실제로 붙어 있는지 잰다.
//
// 사용자 보고: 안장에는 앉는데 손이 손잡이를 잡지 않는다. 화면으로 보면 한 손은 핸들 꼭대기, 한 손은 아래 막대 근처에 편 채 떠
// 있었다. 화면 해상도로는 몇 cm 차이를 읽을 수 없어서 숫자로 잰다. 볼 것은 셋이다.
// 1) IK가 돌고 있나: 손목(IK 팁)과 소켓(IK 타깃) 사이 거리. IK가 돌면 0에 가깝다. 리그 빌더의 그래프가 살아 있는지도 같이 본다
//    — 탈 때 애니메이터 컨트롤러를 갈아 끼우면 Animation Rigging의 본 연결이 끊긴다는 알려진 문제가 있다.
// 2) 닿을 수 있나: 어깨(IK 루트)→소켓 거리 ÷ 팔 길이(위팔+아래팔). 1을 넘으면 팔을 다 펴도 못 닿는다.
// 3) 소켓이 실제 봉·발판 위에 있나: 소켓에서 가장 가까운 바이크 메시 정점까지 거리.
//
// 실행: Play 중 바이크에 탄 상태에서 Tools → Traction → 측정·기록 → Report Rider Fit. 결과는 콘솔과 Logs/RiderFit.txt.
public static class TractionRiderFitReport
{
    [MenuItem("Tools/Traction/측정·기록/Report Rider Fit", false, 34)]
    public static void Report()
    {
        if (!EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Report Rider Fit", "Play 중 바이크에 탄 상태에서 실행할 것.", "확인");
            return;
        }

        StringBuilder text = new StringBuilder();
        RigBuilder rigBuilder = Object.FindFirstObjectByType<RigBuilder>();
        TractionBikeController bike = Object.FindFirstObjectByType<TractionBikeController>();
        if (rigBuilder == null || bike == null)
        {
            Debug.LogError("[Traction] 리그 빌더나 바이크를 찾지 못했다.");
            return;
        }
        Animator animator = rigBuilder.GetComponent<Animator>();

        text.AppendLine($"리그 빌더 '{rigBuilder.name}': 켜짐 {rigBuilder.enabled}, 그래프 살아 있음 {rigBuilder.graph.IsValid()}");
        text.AppendLine($"애니메이터 컨트롤러: {(animator != null && animator.runtimeAnimatorController != null ? animator.runtimeAnimatorController.name : "없음")}");
        foreach (RigLayer layer in rigBuilder.layers)
        {
            if (layer.rig != null) text.AppendLine($"리그 '{layer.rig.name}': 레이어 활성 {layer.active}, 가중치 {layer.rig.weight:0.00}");
        }

        // 바이크 메시 정점(월드). 라이더 메시는 뺀다 — 라이더가 바이크 아래로 붙어 있어서 같이 잡힌다.
        List<Vector3> bikePoints = BikeVertices(bike, rigBuilder.transform);
        text.AppendLine($"바이크 메시 정점 {bikePoints.Count}개");

        foreach (TwoBoneIKConstraint ik in Object.FindObjectsByType<TwoBoneIKConstraint>(FindObjectsSortMode.None))
        {
            TwoBoneIKConstraintData d = ik.data;
            if (d.root == null || d.mid == null || d.tip == null || d.target == null) continue;

            float tipToTarget = Vector3.Distance(d.tip.position, d.target.position);
            float limb = Vector3.Distance(d.root.position, d.mid.position) + Vector3.Distance(d.mid.position, d.tip.position);
            float reach = Vector3.Distance(d.root.position, d.target.position) / Mathf.Max(0.001f, limb);
            float socketToMesh = Mathf.Sqrt(NearestSqr(bikePoints, d.target.position));
            float tipToMesh = Mathf.Sqrt(NearestSqr(bikePoints, d.tip.position));
            text.AppendLine($"[{ik.name}] 가중치 {ik.weight:0.00} | {d.tip.name} → {d.target.name}: {tipToTarget * 100f:0.0} cm | " +
                            $"닿는 비율 {reach * 100f:0}% (팔·다리 길이 {limb:0.000} m) | 소켓→바이크 메시 {socketToMesh * 100f:0.0} cm | " +
                            $"{d.tip.name}→바이크 메시 {tipToMesh * 100f:0.0} cm");
            // 루트(어깨·엉덩이)에서 소켓까지를 바이크 축(오른쪽·위·앞)으로 나눠 본다. 모자란 거리가 위쪽인지 앞쪽인지에 따라
            // 고치는 방법(상체를 세우기 / 앞으로 숙이기 / 소켓을 봉 안쪽으로)이 갈린다.
            Vector3 toTarget = bike.transform.InverseTransformVector(d.target.position - d.root.position);
            text.AppendLine($"    {d.root.name}→소켓(바이크 축): 오른쪽 {toTarget.x * 100f:0} cm, 위 {toTarget.y * 100f:0} cm, 앞 {toTarget.z * 100f:0} cm");
            // 손이면 손바닥 가운데(중지 첫마디)도 본다. 손목이 소켓에 있어도 손바닥이 봉에서 떠 있으면 "안 잡은" 것으로 보인다.
            Transform middle = FindChildContaining(d.tip, "Middle");
            if (middle != null)
            {
                float palmToMesh = Mathf.Sqrt(NearestSqr(bikePoints, middle.position));
                text.AppendLine($"    손바닥({middle.name})→바이크 메시 {palmToMesh * 100f:0.0} cm");
            }
        }

        // 상체 기울기: 엉덩이→목 방향이 바이크 위축에서 앞으로 몇 도 숙었나. 모캡이 스포츠 바이크(앞으로 숙인 자세)용이면
        // 높은 핸들까지 어깨가 못 올라간다.
        if (animator != null && animator.isHuman)
        {
            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            Transform neck = animator.GetBoneTransform(HumanBodyBones.Neck);
            if (hips != null && neck != null)
            {
                Vector3 spine = bike.transform.InverseTransformVector(neck.position - hips.position);
                float pitch = Mathf.Atan2(spine.z, spine.y) * Mathf.Rad2Deg;
                text.AppendLine($"상체(엉덩이→목) 길이 {spine.magnitude:0.000} m, 앞으로 숙인 각 {pitch:0.0}°");
            }
        }

        // 발판 후보: 안장보다 25 cm 넘게 낮고 좌우로 가장 바깥에 있는 바이크 정점들(앞뒤 위치별). 실제 발판·포워드 컨트롤을 찾는다.
        Transform seat = bike.SeatAnchor;
        text.AppendLine("발판 후보(안장 기준, 앞뒤 10 cm 구간마다 좌우로 가장 바깥 정점):");
        Dictionary<int, Vector3> widest = new Dictionary<int, Vector3>();
        foreach (Vector3 p in bikePoints)
        {
            Vector3 local = seat.InverseTransformPoint(p);
            if (local.y > -0.25f || local.y < -0.75f) continue;
            int slot = Mathf.FloorToInt(local.z / 0.1f);
            if (!widest.TryGetValue(slot, out Vector3 best) || Mathf.Abs(local.x) > Mathf.Abs(best.x)) widest[slot] = local;
        }
        List<int> slots = new List<int>(widest.Keys);
        slots.Sort();
        foreach (int s in slots)
        {
            Vector3 p = widest[s];
            text.AppendLine($"    앞 {p.z * 100f:0} cm: 바깥 {Mathf.Abs(p.x) * 100f:0} cm, 높이 {p.y * 100f:0} cm");
        }

        // 추가 생성(14일차): 자세 보정이 고른 값. 이만큼 앞으로 당겨 앉고 숙여서 위의 닿는 비율이 나왔다는 뜻이다.
        TractionRiderReach reachFix = Object.FindFirstObjectByType<TractionRiderReach>();
        if (reachFix != null)
        {
            text.AppendLine($"자세 보정(TractionRiderReach): 켜짐 {reachFix.enabled}, 상체 추가 기울기 {reachFix.Lean:0.0}°(+ = 앞), " +
                            $"안장 위 앞으로 {reachFix.SeatSlide * 100f:0.0} cm, 기준 로컬 위치 {reachFix.BaseLocalPosition}, 지금 로컬 위치 {reachFix.RootLocalPosition}");
        }
        // 추가 생성(14일차): 엉덩이가 안장 앵커에서 얼마나 떨어져 있나(바이크 축). 탈 때 SeatHipsOnAnchor가 0으로 맞추므로,
        // 0이 아니면 그 뒤에 누군가 라이더를 옮긴 것이다.
        if (animator != null && animator.isHuman && animator.GetBoneTransform(HumanBodyBones.Hips) != null)
        {
            Vector3 hipOffset = bike.transform.InverseTransformVector(animator.GetBoneTransform(HumanBodyBones.Hips).position - bike.SeatAnchor.position);
            text.AppendLine($"엉덩이 − 안장 앵커(바이크 축): 오른쪽 {hipOffset.x * 100f:0.0} cm, 위 {hipOffset.y * 100f:0.0} cm, 앞 {hipOffset.z * 100f:0.0} cm");
        }

        TractionRiderHandGrip grip = Object.FindFirstObjectByType<TractionRiderHandGrip>();
        text.AppendLine(grip != null ? $"손가락 오므리기(TractionRiderHandGrip): 켜짐 {grip.enabled}" : "손가락 오므리기 컴포넌트 없음");

        // 추가 생성(15일차): 몸이 차체 안으로 들어간 깊이와 안장 위로 뜬 높이. 사용자 보고 "몸통이 차체를 뚫고 앉고 허벅지는
        // 안장 위로 살짝 뜬다"를 숫자로 본다. 탄 라이더 전체(탑승 컨트롤러 아래)는 바이크 메시에서 뺀다.
        if (animator != null && animator.isHuman)
        {
            TractionRideController ride = rigBuilder.GetComponentInParent<TractionRideController>();
            AppendBodyVsBike(text, bike, animator, ride != null ? ride.transform : rigBuilder.transform);
            AppendScaleFit(text, bike, animator);
        }

        string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "RiderFit.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        // 추가 생성(15일차): 손·발 클로즈업 사진도 같이 남긴다.
        if (animator != null && animator.isHuman) CaptureCloseups(bike, animator, Path.GetDirectoryName(path));
        // 추가 생성(15일차): 자세 보정의 최근 프레임 기록(머리·바이크 위치, 당겨 앉기·엉덩이 높이·기울기)을 CSV로.
        TractionRiderReach frameSource = animator != null ? animator.GetComponent<TractionRiderReach>() : null;
        if (frameSource != null) WriteFrames(frameSource, Path.Combine(Path.GetDirectoryName(path), "RiderFrames.csv"));
        Debug.Log($"[Traction] 라이더 접점 진단 — {path}\n{text}");
    }

    // 추가 생성(15일차): 라이더 몸 부위별로 바이크 윗면과의 높이 차를 앞뒤 5 cm 칸마다 잰다.
    //
    // 라이더 스킨 메시를 지금 자세 그대로 구워(BakeMesh) 정점마다 "바로 아래 차체 최고점과의 높이 차"를 낸다.
    // 음수면 차체 윗면보다 낮다 = 차체 안으로 들어갔다. 양수면 그만큼 떠 있다. 칸마다 부위별로 가장 낮은 정점만 남긴다 —
    // 앉은 면에 닿는 것은 몸의 맨 아래이기 때문이다.
    // 부위는 정점에 가장 크게 물린 본으로 나눈다. 휴머노이드가 아닌 본(치마·머리카락 등)은 부모를 따라 올라가 처음 만나는
    // 휴머노이드 본의 부위로 친다. 치마는 따로 본다 — 치마 밀어내기(TractionSkirtDriver)가 따로 있어서다.
    private static readonly string[] GroupNames = { "엉덩이", "몸통", "허벅지", "정강이·발", "치마", "팔·머리", "기타" };
    private const int GroupHips = 0, GroupTorso = 1, GroupThigh = 2, GroupShin = 3, GroupSkirt = 4, GroupUpper = 5, GroupOther = 6;

    private static void AppendBodyVsBike(StringBuilder text, TractionBikeController bike, Animator animator, Transform riderRoot)
    {
        TractionSeatSurface surface = TractionSeatSurface.Build(bike, riderRoot);
        if (surface == null)
        {
            text.AppendLine("바이크 윗면 지도를 만들지 못했다(읽을 수 있는 바이크 메시 없음).");
            return;
        }
        Vector3 seat = surface.Seat;
        Transform frame = bike.transform;

        // 휴머노이드 본 → 부위.
        Dictionary<Transform, int> humanoid = new Dictionary<Transform, int>();
        for (HumanBodyBones b = 0; b < HumanBodyBones.LastBone; b++)
        {
            Transform t = animator.GetBoneTransform(b);
            if (t == null) continue;
            humanoid[t] = b switch
            {
                HumanBodyBones.Hips => GroupHips,
                HumanBodyBones.Spine or HumanBodyBones.Chest or HumanBodyBones.UpperChest => GroupTorso,
                HumanBodyBones.LeftUpperLeg or HumanBodyBones.RightUpperLeg => GroupThigh,
                HumanBodyBones.LeftLowerLeg or HumanBodyBones.RightLowerLeg or HumanBodyBones.LeftFoot or
                    HumanBodyBones.RightFoot or HumanBodyBones.LeftToes or HumanBodyBones.RightToes => GroupShin,
                _ => GroupUpper,
            };
        }

        // 앞뒤 칸: 안장 앵커 기준 −40 ~ +70 cm, 5 cm마다.
        const float sliceStart = -0.40f, sliceSize = 0.05f;
        const int sliceCount = 22;
        float[,] lowest = new float[GroupNames.Length, sliceCount];
        for (int g = 0; g < GroupNames.Length; g++)
        {
            for (int s = 0; s < sliceCount; s++) lowest[g, s] = float.PositiveInfinity;
        }
        int[] insideCount = new int[GroupNames.Length];
        float[] deepest = new float[GroupNames.Length];
        Vector3[] deepestAt = new Vector3[GroupNames.Length];
        int unreadable = 0;

        // 수정(15일차): 본 가중치를 못 읽는 메시(라이더 메시 30개 전부 Read/Write 꺼짐)는 정점을 가장 가까운 뼈 마디의 부위로 친다.
        List<(Vector3 A, Vector3 B, int Group)> segments = BoneSegments(animator, frame);
        Dictionary<string, (int Count, float Depth)> perMesh = new Dictionary<string, (int, float)>();

        Mesh baked = new Mesh();
        foreach (SkinnedMeshRenderer skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            Mesh shared = skin.sharedMesh;
            if (shared == null) continue;
            // 수정(15일차): useScale을 false로. true로 구우면 렌더러 스케일이 이미 들어간 로컬 좌표가 나오는데, 그것을 스케일 없는
            // TRS로 올려서 정점이 안장 아래 1.5 m까지 흩어졌다. false면 렌더러 위치·회전 기준의 월드 크기 좌표다.
            skin.BakeMesh(baked, false);
            Vector3[] vertices = baked.vertices;

            // 정점별 부위. 본 가중치를 못 읽으면(메시 Read/Write 꺼짐) 가장 가까운 뼈 마디로 정한다.
            BoneWeight[] weights = shared.isReadable ? shared.boneWeights : new BoneWeight[0];
            Transform[] bones = skin.bones;
            int[] boneGroup = new int[bones.Length];
            for (int i = 0; i < bones.Length; i++) boneGroup[i] = GroupOf(bones[i], humanoid);
            if (weights.Length != vertices.Length) unreadable++;
            bool skirtMesh = skin.name.Contains("Skirt");

            Matrix4x4 toBike = frame.worldToLocalMatrix * Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 p = toBike.MultiplyPoint3x4(vertices[i]);
                if (!surface.TryGetTop(p.x, p.z, out float top)) continue;
                int group = skirtMesh ? GroupSkirt
                    : weights.Length == vertices.Length && weights[i].boneIndex0 < boneGroup.Length ? boneGroup[weights[i].boneIndex0]
                    : NearestGroup(p, segments);
                float d = p.y - top;
                if (d < -0.01f)
                {
                    perMesh.TryGetValue(skin.name, out (int Count, float Depth) m);
                    perMesh[skin.name] = (m.Count + 1, Mathf.Min(m.Depth, d));
                }

                int slice = Mathf.FloorToInt((p.z - seat.z - sliceStart) / sliceSize);
                if (slice >= 0 && slice < sliceCount && d < lowest[group, slice]) lowest[group, slice] = d;
                if (d < -0.01f)
                {
                    insideCount[group]++;
                    if (d < deepest[group])
                    {
                        deepest[group] = d;
                        deepestAt[group] = p - seat;
                    }
                }
            }
        }
        Object.DestroyImmediate(baked);

        // 엉덩이 본이 그 바로 아래 차체 윗면보다 얼마나 위에 있나. 엉덩이 살 두께만큼이 맞는 값이다.
        Vector3 hips = frame.InverseTransformPoint(animator.GetBoneTransform(HumanBodyBones.Hips).position);
        text.AppendLine(surface.TryGetTop(hips.x, hips.z, out float underHips)
            ? $"엉덩이 본 바로 아래 차체 윗면: 본이 {(hips.y - underHips) * 100f:0.0} cm 위 (앵커 기준 윗면 높이 {(underHips - seat.y) * 100f:0.0} cm)"
            : "엉덩이 본 바로 아래에 차체 윗면이 없다");
        if (unreadable > 0) text.AppendLine($"    본 가중치를 못 읽은 스킨 메시 {unreadable}개(가장 가까운 뼈 마디로 부위를 정함)");

        // 추가 생성(15일차): 안장 높이 맞추기(TractionRiderReach 0단계)가 한 일.
        TractionRiderReach reach = animator.GetComponent<TractionRiderReach>();
        if (reach != null)
        {
            text.AppendLine($"안장 높이 맞추기: 올린 높이 {reach.SeatLift * 100f:0.0} cm, 엉덩이 아랫면 점 {reach.ContactPointCount}개, " +
                            $"엉덩이 본에서 아랫면까지 {reach.ContactDepth * 100f:0.0} cm, 쓴 메시: {reach.ContactMeshes}");
            text.AppendLine(reach.ContactSummary());   // 추가 생성(15일차): 손잡이 봉 측정과 신발 바닥 얹기
        }

        text.AppendLine("몸과 차체 윗면 사이(cm; 음수 = 차체 안으로 들어간 깊이, 양수 = 떠 있음; 앞뒤 5 cm 칸마다 부위별 가장 낮은 정점):");
        StringBuilder header = new StringBuilder("    앞 cm | 윗면(중심선)");
        foreach (string name in GroupNames) header.Append($" | {name}");
        text.AppendLine(header.ToString());
        for (int s = 0; s < sliceCount; s++)
        {
            float z = seat.z + sliceStart + (s + 0.5f) * sliceSize;
            float center = surface.CenterTop(z, 0.04f);
            bool any = !float.IsNegativeInfinity(center);
            StringBuilder row = new StringBuilder($"    {(sliceStart + s * sliceSize) * 100f,4:0} | " +
                                                  (float.IsNegativeInfinity(center) ? "    -" : $"{(center - seat.y) * 100f,5:0}"));
            for (int g = 0; g < GroupNames.Length; g++)
            {
                float v = lowest[g, s];
                any |= !float.IsPositiveInfinity(v);
                row.Append(float.IsPositiveInfinity(v) ? " |     -" : $" | {v * 100f,5:0.0}");
            }
            if (any) text.AppendLine(row.ToString());
        }

        text.AppendLine("차체 안으로 1 cm 넘게 들어간 정점(부위별 개수, 가장 깊은 곳 — 앵커 기준 오른쪽·위·앞 cm):");
        for (int g = 0; g < GroupNames.Length; g++)
        {
            if (insideCount[g] == 0) continue;
            Vector3 at = deepestAt[g] * 100f;
            text.AppendLine($"    {GroupNames[g]}: {insideCount[g]}개, 최대 {-deepest[g] * 100f:0.0} cm (오른쪽 {at.x:0}, 위 {at.y:0}, 앞 {at.z:0})");
        }
        // 추가 생성(15일차): 메시별로도 본다. 어느 옷·몸 메시가 들어갔는지 이름으로 바로 알 수 있다.
        List<KeyValuePair<string, (int Count, float Depth)>> meshes = new List<KeyValuePair<string, (int Count, float Depth)>>(perMesh);
        meshes.Sort((a, b) => b.Value.Count.CompareTo(a.Value.Count));
        for (int i = 0; i < Mathf.Min(8, meshes.Count); i++)
        {
            text.AppendLine($"    메시 '{meshes[i].Key}': {meshes[i].Value.Count}개, 최대 {-meshes[i].Value.Depth * 100f:0.0} cm");
        }
    }

    // 추가 생성(15일차): 프레임 기록을 CSV로. 분석(주기 찾기 등)은 밖에서 한다 — 여기서는 숫자만 남긴다.
    private static void WriteFrames(TractionRiderReach source, string file)
    {
        TractionRiderReach.FrameSample[] samples = new TractionRiderReach.FrameSample[600];
        int n = source.CopyRecentFrames(samples);
        StringBuilder csv = new StringBuilder("t,dt,head_x,head_y,head_z,bike_x,bike_y,bike_z,headOnBike_x,headOnBike_y,headOnBike_z,slide,lift,lean\n");
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        for (int i = 0; i < n; i++)
        {
            TractionRiderReach.FrameSample s = samples[i];
            csv.AppendLine(string.Join(",", new[]
            {
                s.Time, s.DeltaTime, s.HeadWorld.x, s.HeadWorld.y, s.HeadWorld.z, s.BikeWorld.x, s.BikeWorld.y, s.BikeWorld.z,
                s.HeadOnBike.x, s.HeadOnBike.y, s.HeadOnBike.z, s.Slide, s.Lift, s.Lean,
            }.Select(v => v.ToString("0.#####", inv))));
        }
        File.WriteAllText(file, csv.ToString());
    }

    // 추가 생성(15일차): 손·발 클로즈업 사진(Logs/RiderShot_*.png).
    //
    // 손이 봉을 쥐었는지, 신발 바닥이 발판에 붙었는지는 결국 눈으로 봐야 하는데, 씬 뷰를 손으로 돌려 매번 같은 각도를 맞추는 데
    // 시간이 많이 든다(Hierarchy 검색·프레이밍·기즈모를 오가며 몇 번씩 놓쳤다). 그래서 바이크 축 기준으로 정한 자리에 임시 카메라를
    // 두고 찍는다 — 바이크가 어디를 보고 있든 같은 구도가 나오고, 고치기 전후를 같은 각도로 비교할 수 있다.
    // 카메라는 찍고 바로 지운다(씬에 남기지 않음).
    private static readonly (string Name, HumanBodyBones Bone, Vector3 Offset, Vector3 Look)[] Shots =
    {
        // (파일 이름, 겨냥할 본, 카메라 자리 = 본 + 바이크 축 오프셋, 겨냥점 보정 = 바이크 축)
        ("Foot_L_side", HumanBodyBones.LeftFoot, new Vector3(-0.75f, 0.05f, 0.05f), new Vector3(0f, -0.06f, 0.05f)),
        ("Foot_R_side", HumanBodyBones.RightFoot, new Vector3(0.75f, 0.05f, 0.05f), new Vector3(0f, -0.06f, 0.05f)),
        ("Hand_L_above", HumanBodyBones.LeftMiddleProximal, new Vector3(-0.30f, 0.30f, -0.20f), Vector3.zero),
        ("Hand_L_out", HumanBodyBones.LeftMiddleProximal, new Vector3(-0.45f, 0.05f, 0.05f), Vector3.zero),
        ("Hand_R_above", HumanBodyBones.RightMiddleProximal, new Vector3(0.30f, 0.30f, -0.20f), Vector3.zero),
        ("Rider_L_side", HumanBodyBones.Hips, new Vector3(-2.6f, 0.15f, 0.25f), new Vector3(0f, 0f, 0.25f)),
        // 추가 생성(15일차): 머리카락 물리(Cloth) 확인용 — 뒤에서, 왼쪽 옆에서.
        ("Hair_back", HumanBodyBones.Head, new Vector3(0.15f, 0.1f, -1.3f), new Vector3(0f, -0.25f, -0.1f)),
        ("Hair_L_side", HumanBodyBones.Head, new Vector3(-1.3f, 0.05f, 0f), new Vector3(0f, -0.25f, -0.15f)),
    };

    private static void CaptureCloseups(TractionBikeController bike, Animator animator, string folder)
    {
        Transform frame = bike.transform;
        RenderTexture target = new RenderTexture(960, 720, 24);
        GameObject holder = new GameObject("RiderShotCamera") { hideFlags = HideFlags.HideAndDontSave };
        Camera cam = holder.AddComponent<Camera>();
        cam.enabled = false;
        cam.fieldOfView = 35f;
        cam.nearClipPlane = 0.02f;
        cam.targetTexture = target;
        Texture2D image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);

        int saved = 0;
        foreach ((string name, HumanBodyBones bone, Vector3 offset, Vector3 look) in Shots)
        {
            Transform t = animator.GetBoneTransform(bone);
            if (t == null) continue;
            Vector3 aim = t.position + frame.TransformVector(look);
            cam.transform.position = aim + frame.TransformVector(offset);
            cam.transform.LookAt(aim, frame.up);
            cam.Render();

            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            image.Apply();
            File.WriteAllBytes(Path.Combine(folder, $"RiderShot_{name}.png"), image.EncodeToPNG());
            saved++;
        }

        RenderTexture.active = null;
        cam.targetTexture = null;
        Object.DestroyImmediate(holder);
        Object.DestroyImmediate(image);
        target.Release();
        Object.DestroyImmediate(target);
        Debug.Log($"[Traction] 라이더 클로즈업 {saved}장 — {folder}/RiderShot_*.png");
    }

    // 추가 생성(15일차): 캐릭터를 몇 배 키우면 이 바이크에 맞나.
    //
    // 사용자 판단: 손잡이가 멀고 발판이 엉덩이 높이에 붙은 것은 캐릭터가 바이크에 비해 작아서다. 배율을 눈대중으로 정하지 않고,
    // 지금 앉은 자세(안장 높이 맞추기 뒤, 당겨 앉기는 뺀 자리)에서 캐릭터를 엉덩이 기준으로 k배 했을 때 손·발이 소켓까지 닿는
    // 비율을 계산해, 손잡이가 팔 길이의 ArmReachTarget가 되는 가장 작은 k를 고른다. 키우면 엉덩이 살도 두꺼워지므로 엉덩이 본이
    // (k−1) × (본에서 엉덩이 아랫면까지)만큼 올라가는 것도 넣는다 — 안장 높이 맞추기가 다음 Play에서 실제로 그렇게 올린다.
    // 결과는 EditorPrefs에 남긴다. Play 중에 바꾼 스케일은 Play를 끄면 되돌아가므로, Play를 끈 뒤 Apply Rider Fit Scale이 건다.
    private const float ArmReachTarget = 0.90f;
    internal const string FitScalePrefKey = "Traction.RiderFitScale";

    private static void AppendScaleFit(StringBuilder text, TractionBikeController bike, Animator animator)
    {
        TractionRiderReach reach = animator.GetComponent<TractionRiderReach>();
        Transform hipsBone = animator.GetBoneTransform(HumanBodyBones.Hips);
        if (reach == null || hipsBone == null) return;

        Transform frame = bike.transform;
        Vector3 hips = frame.InverseTransformPoint(hipsBone.position);
        // 당겨 앉기를 뺀 엉덩이 자리. 키우면 손잡이가 가까워져서 당겨 앉을 필요가 줄어드므로, 안 당긴 자리에서 잰다.
        Vector3 hipsBase = hips - new Vector3(0f, 0f, reach.SeatSlide);
        float depth = reach.ContactDepth;

        // 팔다리마다 (엉덩이 기준 뿌리 위치, 소켓 위치, 길이, 손인가). 소켓은 IK 타깃에서 읽는다 — 리그가 실제로 겨냥하는 점이다.
        List<(Vector3 Root, Vector3 Target, float Length, bool Hand)> limbs = new List<(Vector3, Vector3, float, bool)>();
        foreach (TwoBoneIKConstraint ik in animator.GetComponentsInChildren<TwoBoneIKConstraint>(true))
        {
            TwoBoneIKConstraintData d = ik.data;
            if (d.root == null || d.mid == null || d.tip == null || d.target == null) continue;
            bool hand = ik.name.StartsWith("IK_Hand");
            Vector3 target = frame.InverseTransformPoint(d.target.position);
            if (!hand) target.y += reach.PegLift;   // 발목은 발판 소켓보다 pegLift 위에 놓인다(TractionRiderReach 4)
            float length = Vector3.Distance(d.root.position, d.mid.position) + Vector3.Distance(d.mid.position, d.tip.position);
            limbs.Add((frame.InverseTransformPoint(d.root.position) - hips, target, length, hand));
        }
        if (limbs.Count == 0) return;

        // 배율 k에서 손(또는 발) 중 더 먼 쪽의 닿는 비율.
        float Ratio(float k, bool hand)
        {
            Vector3 hipsK = hipsBase + new Vector3(0f, (k - 1f) * depth, 0f);
            float worst = 0f;
            foreach ((Vector3 root, Vector3 target, float length, bool isHand) in limbs)
            {
                if (isHand != hand) continue;
                worst = Mathf.Max(worst, Vector3.Distance(target, hipsK + root * k) / (length * k));
            }
            return worst;
        }

        text.AppendLine($"캐릭터 배율별 닿는 비율(당겨 앉기 없이; 손은 {ArmReachTarget * 100f:0}% 이하, 발은 60~75%가 편한 자세):");
        for (float k = 1f; k <= 1.501f; k += 0.1f)
        {
            text.AppendLine($"    배율 {k:0.00}: 손 {Ratio(k, true) * 100f:0}%, 발 {Ratio(k, false) * 100f:0}%");
        }

        float chosen = -1f;
        for (float k = 1f; k <= 1.601f; k += 0.01f)
        {
            if (Ratio(k, true) <= ArmReachTarget)
            {
                chosen = k;
                break;
            }
        }
        if (chosen < 0f)
        {
            text.AppendLine("    1.6배로도 손잡이가 편하게 닿지 않는다 — 배율보다 손잡이 소켓 위치를 의심할 것. 권장 배율을 남기지 않는다.");
            EditorPrefs.DeleteKey(FitScalePrefKey);
            return;
        }
        Vector3 scale = animator.transform.lossyScale;
        text.AppendLine($"    권장 배율 {chosen:0.00} (손 {Ratio(chosen, true) * 100f:0}%, 발 {Ratio(chosen, false) * 100f:0}%). " +
                        $"지금 캐릭터 월드 스케일 {scale.y:0.000}. Play를 끄고 Tools → Traction → 라이더 설정 → Apply Rider Fit Scale로 건다.");
        if (chosen > 1.005f) EditorPrefs.SetFloat(FitScalePrefKey, chosen);
        else EditorPrefs.DeleteKey(FitScalePrefKey);
    }

    // 추가 생성(15일차): 부위를 가를 뼈 마디(바이크 로컬). 엉덩이는 골반 가운데에서 척추·양 허벅지 뿌리로 가는 세 마디다 —
    // 앉은 엉덩이 살은 골반 아래·뒤에 있어서 척추 쪽 마디 하나로는 허벅지 마디가 더 가깝게 잡힌다.
    private static readonly (HumanBodyBones A, HumanBodyBones B, int Group)[] SegmentBones =
    {
        (HumanBodyBones.Hips, HumanBodyBones.Spine, GroupHips),
        (HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, GroupHips),
        (HumanBodyBones.Hips, HumanBodyBones.RightUpperLeg, GroupHips),
        (HumanBodyBones.Spine, HumanBodyBones.Chest, GroupTorso),
        (HumanBodyBones.Chest, HumanBodyBones.Neck, GroupTorso),
        (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, GroupThigh),
        (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, GroupThigh),
        (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, GroupShin),
        (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, GroupShin),
        (HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, GroupShin),
        (HumanBodyBones.RightFoot, HumanBodyBones.RightToes, GroupShin),
        (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, GroupUpper),
        (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, GroupUpper),
        (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, GroupUpper),
        (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, GroupUpper),
        (HumanBodyBones.Neck, HumanBodyBones.Head, GroupUpper),
    };

    private static List<(Vector3 A, Vector3 B, int Group)> BoneSegments(Animator animator, Transform frame)
    {
        List<(Vector3, Vector3, int)> list = new List<(Vector3, Vector3, int)>();
        foreach ((HumanBodyBones a, HumanBodyBones b, int group) in SegmentBones)
        {
            Transform ta = animator.GetBoneTransform(a), tb = animator.GetBoneTransform(b);
            if (ta == null || tb == null) continue;   // 이 아바타에 없는 본(예: Chest 없음)은 건너뛴다
            list.Add((frame.InverseTransformPoint(ta.position), frame.InverseTransformPoint(tb.position), group));
        }
        return list;
    }

    private static int NearestGroup(Vector3 p, List<(Vector3 A, Vector3 B, int Group)> segments)
    {
        int best = GroupOther;
        float bestSqr = float.MaxValue;
        foreach ((Vector3 a, Vector3 b, int group) in segments)
        {
            Vector3 ab = b - a;
            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            float sqr = (a + ab * t - p).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = group;
            }
        }
        return best;
    }

    // 본이 어느 부위인가: 이름에 Skirt가 있으면 치마, 아니면 부모로 올라가며 처음 만나는 휴머노이드 본의 부위.
    private static int GroupOf(Transform bone, Dictionary<Transform, int> humanoid)
    {
        for (Transform t = bone; t != null; t = t.parent)
        {
            if (t.name.Contains("Skirt")) return GroupSkirt;
            if (humanoid.TryGetValue(t, out int group)) return group;
        }
        return GroupOther;
    }

    private static List<Vector3> BikeVertices(TractionBikeController bike, Transform rider)
    {
        List<Vector3> points = new List<Vector3>();
        foreach (MeshFilter filter in bike.GetComponentsInChildren<MeshFilter>())
        {
            if (filter.transform.IsChildOf(rider) || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
            Matrix4x4 m = filter.transform.localToWorldMatrix;
            foreach (Vector3 v in filter.sharedMesh.vertices) points.Add(m.MultiplyPoint3x4(v));
        }
        return points;
    }

    private static float NearestSqr(List<Vector3> points, Vector3 p)
    {
        float best = float.MaxValue;
        foreach (Vector3 q in points) best = Mathf.Min(best, (q - p).sqrMagnitude);
        return best;
    }

    private static Transform FindChildContaining(Transform root, string part)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>())
        {
            if (t != root && t.name.Contains(part)) return t;
        }
        return null;
    }
}
