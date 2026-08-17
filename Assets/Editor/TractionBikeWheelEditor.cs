using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Scene-view editing for the WheelCollider hardpoints.
//
// The rig builder cannot read the wheels off this model — it is one merged mesh with no wheel
// transforms — so it places them from body proportions and leaves a note to fix them by eye. Doing
// that by eye is the fiddly part, and not because dragging is hard: a wheel needs its axle AND its
// radius right, and the two are not independent. The axle belongs one radius above the ground line,
// so every radius change invalidates the height that was just set, and typing the two into separate
// number fields means alternating between them until they agree.
//
// Two things collapse that loop.
//
//   Handles put both values on the wheel itself. The axle drags in the bike's side plane only, so
//   it cannot drift sideways off the wheel plane, and the radius drags from the top of the tyre.
//
//   Fit To Mesh does the last centimetres, which are the ones that matter and the ones the eye is
//   worst at. It fits a circle to the tyre geometry around wherever the handles left the wheel.
//
// Being a few centimetres out is invisible standing still — the suspension simply rests at a
// different point — and shows up later as a bike that sinks into the road or hovers above it under
// load, which reads as a physics bug rather than as a mis-measured wheel.
[CustomEditor(typeof(TractionBikeController))]
public class TractionBikeWheelEditor : Editor
{
    // Angular slices used to trace the tread. Enough of them that a mudguard covering a third of the
    // wheel still leaves a clear majority of slices sitting on tyre.
    private const int RimBins = 72;
    private const int MinRimBins = 24;
    // How far a slice's outermost point may sit from the median before it is taken to be something
    // other than tyre.
    private const float RimTolerance = 0.12f;
    private const int FitPasses = 3;

    private SerializedProperty frontWheel;
    private SerializedProperty rearWheel;

    private void OnEnable()
    {
        frontWheel = serializedObject.FindProperty("frontWheel");
        rearWheel = serializedObject.FindProperty("rearWheel");
    }

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        TractionBikeController bike = (TractionBikeController)target;

        // 추가 생성: 휠 참조가 없을 때 통째로 빠져나가던 것을 if로 바꿨다. 아래 소켓 구역은
        // 휠과 별개로 만질 수 있어야 하는데, 조기 반환이면 같이 사라진다.
        if (TryGetWheels(out WheelCollider front, out WheelCollider rear))
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("휠 맞추기", EditorStyles.boldLabel);

            // Wheelbase is worth reading while dragging rather than after. It is not a cosmetic
            // number — the steering limit and the target lean are both derived from it, so moving a
            // wheel 5cm changes how hard the bike is allowed to corner.
            EditorGUILayout.LabelField(
                $"휠베이스 {bike.Wheelbase:F3} m     앞 r {front.radius:F3} m     뒤 r {rear.radius:F3} m");

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Fit Wheels")) FitWheels(bike.transform, front, rear);
                if (GUILayout.Button("Snap Axles To Ground")) SnapAxles(bike.transform, front, rear);
            }

            if (GUILayout.Button("Fit Wheels From Selection"))
            {
                FitFromSelection(bike.transform, front, rear);
            }

            EditorGUILayout.HelpBox(
                "Fit Wheels — 모델이 부품별로 나뉘어 있으면 바퀴 오브젝트의 바운드에서 축과 반지름을 " +
                "그대로 읽는다. 통짜 메시면 현재 위치를 씨앗 삼아 타이어에 원을 맞춘다.\n" +
                "자동 판별이 엉뚱한 부품을 고르면 하이라키에서 바퀴 둘을 직접 선택하고 " +
                "Fit Wheels From Selection을 누른다.\n" +
                "Scene 뷰에서는 구를 끌면 축이, 타이어 위쪽 점을 끌면 반지름이 움직인다.",
                MessageType.Info);
        }

        DrawSocketSection(bike);
    }

    // 추가 생성: 라이더 소켓 구역. 휠 맞추기와 같은 자리에 두는 이유는 둘이 같은 작업이기
    // 때문이다 — 모델 형상에서 접점을 읽고, 나머지를 Scene 뷰 핸들로 마무리한다.
    private static void DrawSocketSection(TractionBikeController bike)
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("라이더 소켓", EditorStyles.boldLabel);

        Transform root = bike.transform;
        Transform gripL = root.Find(TractionRiderSocketFitter.GripLeftName);
        Transform gripR = root.Find(TractionRiderSocketFitter.GripRightName);
        Transform pegL = root.Find(TractionRiderSocketFitter.PegLeftName);
        Transform pegR = root.Find(TractionRiderSocketFitter.PegRightName);

        // 안장을 소켓보다 먼저 읽는다. 그립·발판 대역이 둘 다 안장에서 시작하므로, 안장이 틀리면
        // 소켓 두 쌍이 같이 실패한다 — 실제로 그렇게 한 번 막혔다.
        EditorGUILayout.LabelField(TractionRiderSocketFitter.SeatSummary(bike));

        // 간격은 드래그하는 중에 읽는 게 의미가 있다. 핸들바 폭은 이 차급에서 0.6~0.85m라
        // 범위 밖으로 나가면 미러나 배기관을 집었다는 신호다.
        EditorGUILayout.LabelField(SpanLabel("그립", gripL, gripR) + "     " + SpanLabel("발판", pegL, pegR));

        // 끌면서 읽는 값. 간격은 소켓이 어디 붙었는지를, 리치 사용률은 그 자리가 사람이 앉을 수
        // 있는 자리인지를 말해준다. 후자가 없으면 폭만 맞고 자세가 우스운 조합을 못 걸러낸다.
        EditorGUILayout.LabelField(TractionRiderSocketFitter.ReachSummary(bike));

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Fit Rider Sockets"))
            {
                TractionRiderSocketFitter.FitSockets(bike, null);
            }
            if (GUILayout.Button("Fit Sockets From Selection"))
            {
                FitSocketsFromSelection(bike);
            }
        }

        if (GUILayout.Button("Move Seat To Comfortable Reach"))
        {
            TractionRiderSocketFitter.MoveSeatToComfortableReach(bike);
        }

        EditorGUILayout.HelpBox(
            "Fit Rider Sockets — 시트 높이·휠베이스를 기준선 삼아 모델에서 핸들 그립과 발판을 " +
            "찾는다. 결과는 콘솔에 '어깨→소켓 / 팔 길이' 비율로 찍힌다. 100%를 넘으면 IK가 " +
            "사지를 쭉 펴버리므로 그 숫자부터 볼 것.\n" +
            "엉뚱한 걸 집으면 하이라키에서 핸들바(또는 발판) 부품을 선택하고 " +
            "Fit Sockets From Selection을 누른다.\n" +
            "안장(노란 구)이 먼저다 — 소켓 대역이 여기서 시작하므로 안장이 틀리면 둘 다 실패한다. " +
            "위 두 수치가 범위 안에 들어오게 맞출 것.\n" +
            "Scene 뷰에서는 왼쪽 소켓만 끌 수 있고 오른쪽이 좌우 대칭으로 따라온다.",
            MessageType.Info);
    }

    private static string SpanLabel(string label, Transform left, Transform right)
    {
        if (left == null || right == null) return $"{label} 없음";
        return $"{label} 간격 {Vector3.Distance(left.localPosition, right.localPosition):F3} m";
    }

    // 휠 쪽 FitFromSelection과 같은 탈출구. 사용자가 가리킨 부품만 보므로 판단을 하지 않는다.
    private static void FitSocketsFromSelection(TractionBikeController bike)
    {
        List<Transform> picked = new List<Transform>();
        foreach (GameObject go in Selection.gameObjects)
        {
            if (go.GetComponentInChildren<Renderer>() != null) picked.Add(go.transform);
        }

        if (picked.Count == 0)
        {
            Debug.LogError("[Traction] 핸들바나 발판 부품을 하나 이상 선택하고 실행할 것.");
            return;
        }

        TractionRiderSocketFitter.FitSockets(bike, picked.ToArray());
    }

    private void OnSceneGUI()
    {
        TractionBikeController bike = (TractionBikeController)target;

        // 추가 생성: 소켓 핸들은 휠보다 먼저 그린다. 휠이 없어도(리그를 세우는 중이어도) 소켓은
        // 만질 수 있어야 하고, 아래 TryGetWheels는 실패하면 그대로 빠져나가기 때문이다.
        TractionRiderSocketFitter.DrawSocketHandles(bike);

        if (!TryGetWheels(out WheelCollider front, out WheelCollider rear)) return;

        Transform root = bike.transform;
        DrawWheelHandles(root, front, Color.cyan, "앞");
        DrawWheelHandles(root, rear, Color.yellow, "뒤");

        Handles.color = Color.green;
        Handles.DrawDottedLine(front.transform.position, rear.transform.position, 4f);
    }

    private static void DrawWheelHandles(Transform root, WheelCollider wheel, Color color, string label)
    {
        Vector3 axle = wheel.transform.position;
        float handleSize = HandleUtility.GetHandleSize(axle);

        Handles.color = color;
        // Drawn in the bike's side plane, which is the plane the wheel actually lives in. The
        // runtime gizmo draws a sphere instead, and a sphere is exactly what makes a wheel hard to
        // judge — its silhouette matches the tyre from any angle, including the wrong ones.
        Handles.DrawWireDisc(axle, root.right, wheel.radius);
        Handles.Label(axle + root.up * (wheel.radius + handleSize * 0.25f),
                      $"{label}  r {wheel.radius:F3} m");

        // Axle. Slider2D constrained to the plane whose normal is the bike's right, so the wheel
        // cannot wander off its own plane while being placed — a drift no view angle makes obvious.
        EditorGUI.BeginChangeCheck();
        Vector3 movedAxle = Handles.Slider2D(axle, root.right, root.forward, root.up,
                                             handleSize * 0.12f, Handles.SphereHandleCap, 0f);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(wheel.transform, "Move Wheel Hardpoint");
            wheel.transform.position = movedAxle;
        }

        // Radius, dragged from the top of the tyre along the bike's up axis.
        EditorGUI.BeginChangeCheck();
        Vector3 rim = axle + root.up * wheel.radius;
        Vector3 movedRim = Handles.Slider(rim, root.up, handleSize * 0.09f, Handles.DotHandleCap, 0f);
        if (EditorGUI.EndChangeCheck())
        {
            Undo.RecordObject(wheel, "Resize Wheel");
            wheel.radius = Mathf.Max(0.05f, Vector3.Dot(movedRim - axle, root.up));
            // Suspension travel is expressed as a fraction of the wheel, the way the builder sets it.
            // Left alone, a wheel resized from 0.2m to 0.4m keeps a travel meant for the smaller one.
            wheel.suspensionDistance = wheel.radius * 0.5f;
        }
    }

    private bool TryGetWheels(out WheelCollider front, out WheelCollider rear)
    {
        serializedObject.Update();
        front = frontWheel.objectReferenceValue as WheelCollider;
        rear = rearWheel.objectReferenceValue as WheelCollider;
        return front != null && rear != null;
    }

    // Puts each axle one radius above the model's lowest point, which is where an axle belongs on a
    // bike standing on its wheels. Worth a button because it is the half of the placement that has a
    // right answer — only the fore-aft position and the radius are judgement calls.
    private static void SnapAxles(Transform root, WheelCollider front, WheelCollider rear)
    {
        if (!TractionBikeSetup.TryMeasureModelBounds(root, out Bounds model))
        {
            Debug.LogError($"[Traction] '{root.name}' 아래에서 렌더러를 찾지 못했다.");
            return;
        }

        float groundY = model.min.y;
        foreach (WheelCollider wheel in new[] { front, rear })
        {
            Undo.RecordObject(wheel.transform, "Snap Axle To Ground");
            Vector3 local = root.InverseTransformPoint(wheel.transform.position);
            local.y = groundY + wheel.radius;
            wheel.transform.position = root.TransformPoint(local);
        }

        Debug.Log($"[Traction] 축 높이를 지면선({groundY:F3} m)에 맞췄다.");
    }

    // Two strategies, cheapest and most exact first.
    //
    // A model whose wheels arrive as their own objects needs no fitting at all — the renderer's
    // bounds ARE the answer, since a tyre's bounding box is centred on its axle and two radii tall.
    // That is the case for this pack, and it is worth checking for rather than assuming away: the
    // merged-mesh handling below exists because the bike this project started on (a Sketchfab export
    // chunked by vertex count, not by part) had no wheel objects to read. Keeping both means the rig
    // does not care which kind of model it is pointed at.
    private static void FitWheels(Transform root, WheelCollider front, WheelCollider rear)
    {
        if (TryFitFromParts(root, front, rear)) return;

        Debug.Log("[Traction] 바퀴 모양의 부품을 찾지 못했다. 통짜 메시로 보고 원 맞춤으로 넘어간다.");
        if (!TryGatherVertices(root, root, true, out Vector3[] vertices)) return;

        int fitted = 0;
        foreach (WheelCollider wheel in new[] { front, rear })
        {
            if (TryFitWheel(root, wheel, vertices)) fitted++;
        }

        if (fitted == 0)
        {
            Debug.LogWarning("[Traction] 원을 맞추지 못했다. 휠을 타이어 위에 대략 올려둔 뒤 다시 실행할 것.");
        }
    }

    // Escape hatch for when the shape test picks the wrong parts. Reading two objects the user
    // pointed at is strictly better than any heuristic, so this path does no judging at all.
    private static void FitFromSelection(Transform root, WheelCollider front, WheelCollider rear)
    {
        List<Transform> picked = new List<Transform>();
        foreach (GameObject go in Selection.gameObjects)
        {
            if (go.GetComponentInChildren<Renderer>() != null) picked.Add(go.transform);
        }

        if (picked.Count != 2)
        {
            Debug.LogError($"[Traction] 렌더러를 가진 오브젝트 둘을 선택할 것 (현재 {picked.Count}개).");
            return;
        }

        TractionBikeSetup.WheelPart a = MakePart(root, picked[0]);
        TractionBikeSetup.WheelPart b = MakePart(root, picked[1]);

        // Front is whichever sits further along the root's forward. The root was already turned to
        // face the bike's nose when the rig was built, so this needs no separate guess.
        bool aIsFront = a.Bounds.center.z >= b.Bounds.center.z;
        FitToPart(front, root, aIsFront ? a : b);
        FitToPart(rear, root, aIsFront ? b : a);
        Debug.Log($"[Traction] 선택한 두 부품에서 휠을 맞췄다: '{picked[0].name}', '{picked[1].name}'.");
    }

    // Detection lives with the rig builder, which is the file that already knows how this rig is put
    // together — and Use Model Parts As Wheels needs the same answer.
    private static bool TryFitFromParts(Transform root, WheelCollider front, WheelCollider rear)
    {
        if (!TractionBikeSetup.TryFindWheelParts(root,
                out TractionBikeSetup.WheelPart frontPart,
                out TractionBikeSetup.WheelPart rearPart))
        {
            return false;
        }

        FitToPart(front, root, frontPart);
        FitToPart(rear, root, rearPart);
        Debug.Log($"[Traction] 부품에서 휠을 읽었다: 앞 '{frontPart.Part.name}' r {front.radius:F3} m, " +
                  $"뒤 '{rearPart.Part.name}' r {rear.radius:F3} m. " +
                  $"휠베이스 {Vector3.Distance(front.transform.localPosition, rear.transform.localPosition):F3} m");
        return true;
    }

    private static TractionBikeSetup.WheelPart MakePart(Transform root, Transform part)
    {
        Renderer renderer = part.GetComponent<Renderer>();
        Bounds bounds = renderer != null
            ? TractionBikeSetup.MeasurePartBoundsInRoot(root, renderer)
            : TractionBikeSetup.MeasureBoundsInSpace(root, part);
        return new TractionBikeSetup.WheelPart(part, bounds);
    }

    // The part's box seeds the wheel; the tyre's own vertices settle it.
    //
    // A box is only the answer when the part is nothing but tyre. Plenty of models put the mudguard
    // in the same mesh, and then the box grows upward — which lifts the axle and inflates the radius
    // together, so the wheel ends up both too big and too high while still looking centred. The
    // circle fit does not care: a mudguard does not sit on the circle the tread does, so the annulus
    // drops it. Restricted to this part's vertices rather than the whole bike, which is what makes
    // the fit reliable here — the seed is already known to be a wheel.
    internal static void FitToPart(WheelCollider wheel, Transform root, TractionBikeSetup.WheelPart part)
    {
        TractionBikeSetup.ApplyWheelPart(wheel, root, part);

        // Quiet on failure: a mesh without Read/Write simply leaves the box result standing, which
        // is a usable answer rather than an error.
        if (TryGatherVertices(part.Part, root, false, out Vector3[] vertices))
        {
            TryFitWheel(root, wheel, vertices);
        }
    }

    // Fits the tyre's outer circle around wherever the wheel currently sits.
    //
    // Fitting to every vertex near the circle does not work, and the way it fails is instructive:
    // the rim and its spokes carry far more vertices than the smooth tread does, so a least-squares
    // fit over the whole annulus is outvoted onto the rim. The collider then comes out a couple of
    // centimetres smaller than the tyre, and the visible rubber sinks into the road by exactly that
    // much — which reads as the bike being parked too low, not as a wrong radius.
    //
    // What matters physically is not the average circle through the wheel but its OUTER edge, since
    // that is the part the ground touches. So the tread is traced rather than averaged: the wheel is
    // cut into angular slices and only the single outermost point of each slice is kept. The rim is
    // always inside the tyre, so it can never win a slice. A mudguard can, but only across the
    // slices it covers, and the median across all of them stays on the tyre — which is what the trim
    // below uses to drop those slices before the circle is solved.
    private static bool TryFitWheel(Transform root, WheelCollider wheel, Vector3[] vertices)
    {
        Vector3 local = root.InverseTransformPoint(wheel.transform.position);
        // The bike's side plane: fore-aft against height. X is the wheel's own axis and carries no
        // information about the circle.
        Vector2 center = new Vector2(local.z, local.y);
        float radius = wheel.radius;
        // Vertices further off the wheel plane than this are mirrored parts — pegs, bars, mirrors —
        // that happen to fall on the circle when seen from the side.
        float halfWidth = Mathf.Max(radius * 0.6f, 0.15f);

        int used = 0;
        for (int pass = 0; pass < FitPasses; pass++)
        {
            if (!TryTraceTread(vertices, local.x, halfWidth, center,
                    out List<Vector2> tread, out float median))
            {
                return false;
            }

            List<Vector2> kept = new List<Vector2>(tread.Count);
            foreach (Vector2 point in tread)
            {
                if (Mathf.Abs(Vector2.Distance(point, center) - median) <= median * RimTolerance)
                {
                    kept.Add(point);
                }
            }

            if (kept.Count < MinRimBins) return false;
            if (!TrySolveCircle(kept, out Vector2 c, out float r)) return false;
            // A fit that jumps is a fit that latched onto something else. Rejecting it leaves the
            // previous pass's answer, which is still an improvement on the seed.
            if (Vector2.Distance(c, center) > radius * 0.5f || r < radius * 0.4f || r > radius * 2.5f)
            {
                break;
            }
            center = c;
            radius = r;
            used = kept.Count;
        }

        Undo.RecordObject(wheel.transform, "Fit Wheel To Mesh");
        Undo.RecordObject(wheel, "Fit Wheel To Mesh");
        wheel.transform.position = root.TransformPoint(new Vector3(local.x, center.y, center.x));
        wheel.radius = radius;
        wheel.suspensionDistance = radius * 0.5f;

        Debug.Log($"[Traction] '{wheel.name}' -> 축 (z {center.x:F3}, y {center.y:F3}), r {radius:F3} m " +
                  $"(트레드 {used}/{RimBins} 조각)");
        return true;
    }

    // The outermost point of each angular slice, plus the median of their radii.
    //
    // One point per slice rather than all of them, so density stops mattering: a slice crowded with
    // rim vertices contributes exactly as much as a slice with three points on bare rubber.
    private static bool TryTraceTread(Vector3[] vertices, float planeX, float halfWidth, Vector2 center,
        out List<Vector2> tread, out float medianRadius)
    {
        Vector2[] outermost = new Vector2[RimBins];
        float[] outermostDistance = new float[RimBins];

        foreach (Vector3 v in vertices)
        {
            if (Mathf.Abs(v.x - planeX) > halfWidth) continue;

            Vector2 point = new Vector2(v.z, v.y);
            Vector2 offset = point - center;
            float distance = offset.magnitude;
            if (distance < 1e-4f) continue;

            float turn = (Mathf.Atan2(offset.y, offset.x) + Mathf.PI) / (2f * Mathf.PI);
            int bin = Mathf.Clamp((int)(turn * RimBins), 0, RimBins - 1);
            if (distance <= outermostDistance[bin]) continue;

            outermostDistance[bin] = distance;
            outermost[bin] = point;
        }

        tread = new List<Vector2>(RimBins);
        List<float> radii = new List<float>(RimBins);
        for (int i = 0; i < RimBins; i++)
        {
            if (outermostDistance[i] <= 0f) continue;
            tread.Add(outermost[i]);
            radii.Add(outermostDistance[i]);
        }

        radii.Sort();
        medianRadius = radii.Count > 0 ? radii[radii.Count / 2] : 0f;
        return tread.Count >= MinRimBins;
    }

    // Algebraic (Kasa) circle fit: minimises |p|^2 - 2a*x - 2b*y - c over the samples, which is
    // linear in (a, b, c) and so solves in one 3x3 system instead of an iterative search. Biased
    // towards larger circles when the samples cover only a short arc — not a problem here, where the
    // annulus wraps the whole tyre.
    private static bool TrySolveCircle(List<Vector2> points, out Vector2 center, out float radius)
    {
        center = Vector2.zero;
        radius = 0f;

        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sxw = 0, syw = 0, sw = 0;
        foreach (Vector2 p in points)
        {
            double x = p.x, y = p.y, w = x * x + y * y;
            sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y;
            sxw += x * w; syw += y * w; sw += w;
        }

        double n = points.Count;
        // [sxx sxy sx][A]   [sxw]
        // [sxy syy sy][B] = [syw]      with A = 2a, B = 2b, C = c
        // [sx  sy  n ][C]   [sw ]
        double det = sxx * (syy * n - sy * sy) - sxy * (sxy * n - sy * sx) + sx * (sxy * sy - syy * sx);
        if (System.Math.Abs(det) < 1e-12) return false;

        double detA = sxw * (syy * n - sy * sy) - sxy * (syw * n - sy * sw) + sx * (syw * sy - syy * sw);
        double detB = sxx * (syw * n - sy * sw) - sxw * (sxy * n - sy * sx) + sx * (sxy * sw - syw * sx);
        double detC = sxx * (syy * sw - syw * sy) - sxy * (sxy * sw - syw * sx) + sxw * (sxy * sy - syy * sx);

        double a = detA / det * 0.5, b = detB / det * 0.5, c = detC / det;
        double rSquared = c + a * a + b * b;
        if (rSquared <= 0d) return false;

        center = new Vector2((float)a, (float)b);
        radius = (float)System.Math.Sqrt(rSquared);
        return true;
    }

    // Vertices under `subtree`, expressed in `space`'s axes. Gathered per call rather than cached:
    // the splitter rewrites these meshes, so a cache held between presses would quietly fit against
    // geometry that no longer exists.
    //
    // logErrors is off when a failure is survivable. Refining a box that is already usable does not
    // need Read/Write, so a mesh without it should leave the box standing rather than shout.
    private static bool TryGatherVertices(Transform subtree, Transform space, bool logErrors,
        out Vector3[] vertices)
    {
        List<Vector3> collected = new List<Vector3>(1 << 16);
        foreach (MeshFilter filter in subtree.GetComponentsInChildren<MeshFilter>())
        {
            Mesh mesh = filter.sharedMesh;
            if (mesh == null) continue;
            // Unity keeps meshes GPU-side and drops the CPU copy unless Read/Write is on, so the
            // vertex array is simply unavailable. Same gate the wheel splitter runs into, and it is
            // worth naming because the failure otherwise looks like "the button does nothing".
            if (!mesh.isReadable)
            {
                if (logErrors)
                {
                    Debug.LogError($"[Traction] '{mesh.name}'의 Read/Write Enabled가 꺼져 있다. " +
                                   "모델 임포터에서 켠 뒤 다시 실행할 것.");
                }
                vertices = null;
                return false;
            }

            Matrix4x4 toSpace = space.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            foreach (Vector3 v in mesh.vertices)
            {
                collected.Add(toSpace.MultiplyPoint3x4(v));
            }
        }

        if (collected.Count == 0)
        {
            if (logErrors) Debug.LogError($"[Traction] '{subtree.name}' 아래에서 읽을 메시를 찾지 못했다.");
            vertices = null;
            return false;
        }

        vertices = collected.ToArray();
        return true;
    }
}
