using System.Collections.Generic;
using UnityEngine;

// RAZOR FLIP — a gravity-inversion runner where the HAZARD IS THE FUEL.
// You auto-run down a neon corridor pinned to the FLOOR or CEILING. One input = FLIP GRAVITY:
// the runner arcs to the other surface. Blades jut from the surface you're standing on; you must
// FLIP OFF each blade to escape it. The twist that makes this its own game (not gravity-dash's pure
// dodge, nor polar-rush's greed-collect): the LATER you flip — the closer your escaping arc SKIMS
// the blade's tip — the bigger the RAZOR GRAZE. Grazes charge BOOST -> OVERDRIVE. Cautious early
// flips keep you alive but slow and scoreless. Mastery = shaving the blades razor-close. It is a
// runner about risk-SEEKING, not risk-avoidance.
//
// Studio identity (built fresh, not a clone):
//   * RAZOR GRAZE: skim a blade tip as you flip away; reward scales inversely with clearance,
//     PERFECT at a razor margin, and a rising pentatonic zip chains up with consecutive grazes.
//   * OVERDRIVE: the graze chain fills a BOOST meter; full -> OVERDRIVE = score x2 + speed surge +
//     widened FOV + a golden world bloom + after-image trail. A crash ends it.
//   * ESCALATION: blade speed, reach (tip height) and spacing all ramp -> the graze window narrows,
//     so the same "flip late" skill keeps getting sharper. Blades alternate floor/ceiling so every
//     blade demands exactly one flip = a clean readable rhythm.
//
// Accessibility: the opening blade sits on the OPPOSITE surface (a free pass that teaches "you're safe
// off-surface"); spacing is derived from real speed so a flip is ALWAYS possible in time; lethal only
// when the runner actually overlaps a blade band (grazing near the tip is rewarded, never punished);
// the first manual tap starts a fresh gentle run.
//
// 100% code-generated for reliable WebGL with engine-code stripping disabled: NO Rigidbody / NO
// colliders. The runner is a pure-Transform gravity integrator; every hit test is arithmetic and the
// blade pass is resolved by a dt-robust SWEPT crossing of the pass line. Juice supplies strip-safe
// FX/BGM. The default scene camera/light are stripped and rebuilt so we never double-light.
public class RazorFlip : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__RazorFlip");
        go.AddComponent<RazorFlip>();
        DontDestroyOnLoad(go);
    }

    // ---- corridor geometry ----
    const float CH      = 3.0f;    // corridor half-height: floor y=-CH, ceiling y=+CH
    const float HALFX   = 3.2f;    // corridor half-width (visual)
    const float RR      = 0.45f;   // runner radius used for band overlap tests
    const float FLOORY  = -CH, CEILY = CH;

    // ---- motion / difficulty ----
    const float SPD_BASE = 16f;
    const float SPD_MAX  = 30f;
    const float SPD_RAMP = 0.55f;   // +units/s of forward speed per second survived
    const float GACC     = 52f;     // gravity accel of the flip arc
    const float KICK     = 0f;      // initial flip impulse (0 = pure gravity; tuned during QA)
    const float MAX_DT   = 0.05f;

    const float REACH_BASE = 1.35f; // blade tip height (how far it protrudes into the corridor)
    const float REACH_MAX  = 2.15f;
    const float GAP_BASE   = 34f;   // z-spacing between blades
    const float GAP_MIN    = 20.5f;

    const float GRAZE_MAX  = 1.4f;  // clearance above which a pass gives no graze/combo (too cautious)
    const float PERFECT_G  = 0.26f; // gap under this = PERFECT graze
    const float PASS_HALF  = 0.7f;  // z half-thickness of the pass slab (for the in-zone safety check)

    enum State { Run, Over }
    State state = State.Run;

    // ---------------------------------------------------------------- entities
    class Blade
    {
        public Transform tr; public Material warnMat, edgeMat;
        public float z; public float prevZ; public float reach;
        public bool floor;      // mounted on floor (true) or ceiling (false)
        public bool resolved; public bool graced;
    }
    class Rung { public Transform tr; public bool floor; }
    class Ghost { public Transform tr; public Material mat; public float life; }

    readonly List<Blade> blades = new List<Blade>();
    readonly List<Rung>  rungs  = new List<Rung>();
    readonly List<Ghost> ghosts = new List<Ghost>();

    // ---------------------------------------------------------------- scene refs
    Transform cam; Camera camComp;
    Transform runner, dart; Material dartCore, dartBody;
    Transform floorRail, ceilRail; Material floorRailMat, ceilRailMat;
    Light sun;
    TextMesh hudScore, hudBest, comboText, banner, dbg, hint;
    Transform boostFill, boostBack, odTint;
    Material boostMat;

    // ---------------------------------------------------------------- run state
    float playerY, vy; int gravSign = 1;   // +1 = gravity pulls toward floor (rest on floor)
    float fwdSpeed, surge, runTime, distScore;
    int   score, best, comboC, grazeCount;
    float boost;                            // 0..1 boost meter
    bool  overdrive; float odTimer, odFlash;
    int   bladeParity;                      // spawn alternation (0 floor,1 ceiling ...)
    float spawnZ;                           // z at which to place the next blade

    // input
    bool ptrDown, ptrWasDown, flipQueued;
    bool attract = true; float attractCd;

    // camera / hud
    float camY; Vector3 camVel; float shakeT;
    float halfH = 5f, halfW = 8f, hudScale = 1f;
    const float HUD_Z = 7f, FOV = 56f;
    bool showDbg; float fps, bannerTimer, overTimer;
    float lastGap = 99f;

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            if (mr.gameObject.name == "Cube" || mr.gameObject.name == "Sphere") Destroy(mr.gameObject);

        best = PlayerPrefs.GetInt("razorflip_best", 0);

        BuildEnvironment();
        BuildCamera();
        BuildCorridor();
        BuildRunner();
        BuildHud();
        ResetRun(true);
    }

    // ===================================================================== materials
    static Material Mat(Color c, float metallic, float smooth, float emi)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emi > 0f && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * emi);
        }
        return m;
    }

    // Full-bright unlit (Sprites/Default is always present in the WebGL build; URP/Unlit is stripped).
    static Material MatUnlit(Color c)
    {
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(sh) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        return m;
    }

    static void NoCollide(GameObject g) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }

    // ===================================================================== environment
    void BuildEnvironment()
    {
        sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.9f, 0.92f, 1f);
        sun.intensity = 1.05f;
        sun.transform.rotation = Quaternion.Euler(40f, -18f, 0f);
        sun.shadows = LightShadows.None;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.30f, 0.34f, 0.55f);
        RenderSettings.ambientEquatorColor = new Color(0.16f, 0.16f, 0.34f);
        RenderSettings.ambientGroundColor  = new Color(0.05f, 0.05f, 0.14f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.05f, 0.04f, 0.12f);
        RenderSettings.fogStartDistance = 22f;
        RenderSettings.fogEndDistance = 96f;
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.05f, 0.04f, 0.12f);
        camComp.fieldOfView = FOV;
        camComp.farClipPlane = 240f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 0f, -9f);
        cam.LookAt(new Vector3(0f, 0f, 12f));
    }

    // ===================================================================== corridor
    void BuildCorridor()
    {
        // floor & ceiling slabs (long, receding into the fog). Rims are dimmed so the receding
        // planes read as surfaces, not hot wedges filling the frame.
        floorRail = BuildRail(FLOORY, new Color(0.07f, 0.46f, 0.58f), out floorRailMat);
        ceilRail  = BuildRail(CEILY,  new Color(0.44f, 0.10f, 0.36f), out ceilRailMat);

        // scrolling speed rungs on both surfaces
        for (int i = 0; i < 26; i++)
        {
            bool fl = (i % 2 == 0);
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(g); g.name = "Rung";
            g.transform.localScale = new Vector3(HALFX * 2f - 0.3f, 0.06f, 0.16f);
            var col = fl ? new Color(0.10f, 0.7f, 0.95f) : new Color(0.9f, 0.25f, 0.72f);
            g.GetComponent<Renderer>().sharedMaterial = MatUnlit(col * 0.9f);
            rungs.Add(new Rung { tr = g.transform, floor = fl });
        }
        LayoutRungs(0f);

        // side edge glow strips for depth
        BuildEdge(+HALFX);
        BuildEdge(-HALFX);
    }

    Transform BuildRail(float y, Color glow, out Material rimMat)
    {
        var root = new GameObject(y < 0 ? "FloorRail" : "CeilRail").transform;
        var slab = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(slab);
        slab.transform.SetParent(root, false);
        slab.transform.localScale = new Vector3(HALFX * 2f, 0.3f, 300f);
        slab.transform.localPosition = new Vector3(0f, y < 0 ? y - 0.15f : y + 0.15f, 110f);
        slab.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.09f, 0.09f, 0.16f), 0.2f, 0.35f, 0f);

        // inner emissive rim on the corridor-facing edge
        var rim = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(rim);
        rim.transform.SetParent(root, false);
        rim.transform.localScale = new Vector3(HALFX * 2f, 0.12f, 300f);
        rim.transform.localPosition = new Vector3(0f, y < 0 ? y + 0.02f : y - 0.02f, 110f);
        rimMat = MatUnlit(glow);
        rim.GetComponent<Renderer>().sharedMaterial = rimMat;
        return root;
    }

    void BuildEdge(float x)
    {
        var e = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(e); e.name = "Edge";
        e.transform.localScale = new Vector3(0.08f, CH * 2f, 300f);
        e.transform.localPosition = new Vector3(x, 0f, 110f);
        e.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(0.25f, 0.3f, 0.6f, 1f));
    }

    void LayoutRungs(float scroll)
    {
        // evenly spaced along Z, scrolling toward the camera and wrapping
        float span = 120f, step = span / (rungs.Count * 0.5f);
        int half = rungs.Count / 2;
        int fi = 0, ci = 0;
        foreach (var r in rungs)
        {
            int idx = r.floor ? fi++ : ci++;
            float z = Mathf.Repeat(idx * step * 2f - scroll, span) - 4f;
            r.tr.position = new Vector3(0f, r.floor ? FLOORY + 0.12f : CEILY - 0.12f, z);
        }
    }

    // ===================================================================== runner
    void BuildRunner()
    {
        runner = new GameObject("Runner").transform;
        dart = new GameObject("Dart").transform;
        dart.SetParent(runner, false);

        dartBody = Mat(new Color(0.95f, 0.97f, 1f), 0.5f, 0.6f, 0.15f);
        // body: a forward-pointing wedge (stretched cube + a rotated nose)
        var body = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(body);
        body.transform.SetParent(dart, false);
        body.transform.localScale = new Vector3(0.7f, 0.5f, 1.25f);
        body.GetComponent<Renderer>().sharedMaterial = dartBody;

        var nose = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(nose);
        nose.transform.SetParent(dart, false);
        nose.transform.localScale = new Vector3(0.5f, 0.5f, 0.5f);
        nose.transform.localPosition = new Vector3(0f, 0f, 0.78f);
        nose.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
        nose.GetComponent<Renderer>().sharedMaterial = dartBody;

        // glowing core (tints to the surface color)
        var core = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(core);
        core.transform.SetParent(dart, false);
        core.transform.localScale = Vector3.one * 0.42f;
        core.transform.localPosition = new Vector3(0f, 0f, -0.1f);
        dartCore = MatUnlit(new Color(0.2f, 0.95f, 1f));
        core.GetComponent<Renderer>().sharedMaterial = dartCore;

        // fins
        for (int s = -1; s <= 1; s += 2)
        {
            var fin = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(fin);
            fin.transform.SetParent(dart, false);
            fin.transform.localScale = new Vector3(0.5f, 0.1f, 0.5f);
            fin.transform.localPosition = new Vector3(0.4f * s, 0f, -0.45f);
            fin.transform.localRotation = Quaternion.Euler(0f, 0f, 22f * s);
            fin.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.5f, 0.55f, 0.7f), 0.4f, 0.5f, 0.05f);
        }
    }

    // ===================================================================== HUD
    TextMesh MakeText(float size, Color c, TextAnchor anchor, TextAlignment align)
    {
        var t = new GameObject("T").AddComponent<TextMesh>();
        t.fontSize = 96; t.characterSize = size; t.color = c; t.anchor = anchor; t.alignment = align;
        t.transform.SetParent(cam, false);
        t.transform.localRotation = Quaternion.identity;
        return t;
    }

    Transform MakeBar(Color c, out Material mat)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(q); q.name = "Bar";
        mat = MatUnlit(c);
        q.GetComponent<Renderer>().sharedMaterial = mat;
        q.transform.SetParent(cam, false);
        q.transform.localRotation = Quaternion.identity;
        return q.transform;
    }

    void BuildHud()
    {
        Material bb;
        boostBack = MakeBar(new Color(0.14f, 0.16f, 0.28f, 0.85f), out bb);
        boostFill = MakeBar(new Color(1f, 0.8f, 0.25f, 1f), out boostMat);

        hudScore = MakeText(0.085f, Color.white, TextAnchor.UpperLeft, TextAlignment.Left);
        hudBest  = MakeText(0.060f, new Color(0.9f, 0.95f, 1f), TextAnchor.UpperRight, TextAlignment.Right);
        comboText= MakeText(0.13f, new Color(1f, 0.9f, 0.4f), TextAnchor.MiddleCenter, TextAlignment.Center);
        banner   = MakeText(0.12f, Color.white, TextAnchor.MiddleCenter, TextAlignment.Center);
        hint     = MakeText(0.055f, new Color(0.85f, 0.95f, 1f), TextAnchor.MiddleCenter, TextAlignment.Center);
        dbg      = MakeText(0.040f, new Color(0.7f, 1f, 0.75f), TextAnchor.LowerLeft, TextAlignment.Left);
        dbg.gameObject.SetActive(false);

        Material ot;
        odTint = MakeBar(new Color(1f, 0.78f, 0.2f, 0f), out ot);
        odTint.localPosition = new Vector3(0f, 0f, HUD_Z + 1.5f);
        odTint.localScale = new Vector3(90f, 60f, 1f);

        comboText.text = ""; banner.text = "";
        AdjustHud();
    }

    void AdjustHud()
    {
        if (camComp == null) return;
        float aspect = Mathf.Max(0.35f, camComp.aspect);
        halfH = HUD_Z * Mathf.Tan(camComp.fieldOfView * 0.5f * Mathf.Deg2Rad);
        halfW = halfH * aspect;
        const float REF = 7.4f;
        hudScale = Mathf.Clamp(halfW / REF, 0.42f, 1.2f);
        bool portrait = aspect < 0.95f;
        float ix = halfW * (portrait ? 0.97f : 0.93f), topY = halfH * 0.9f;

        hudScore.transform.localPosition = new Vector3(-ix, topY, HUD_Z); hudScore.characterSize = (portrait ? 0.052f : 0.082f) * hudScale;
        hudBest.transform.localPosition  = new Vector3( ix, topY, HUD_Z); hudBest.characterSize  = (portrait ? 0.044f : 0.056f) * hudScale;

        // boost bar: thin, just under the score row, full width
        float barW = halfW * 1.72f, barH = halfH * 0.05f, barY = halfH * 0.70f;
        boostBack.localPosition = new Vector3(0f, barY, HUD_Z); boostBack.localScale = new Vector3(barW, barH, 1f);
        UpdateBoostBar(barW, barH, barY);

        dbg.transform.localPosition       = new Vector3(-ix, -halfH * 0.30f, HUD_Z); dbg.characterSize = 0.04f * hudScale;
        comboText.transform.localPosition = new Vector3(0f, -halfH * 0.42f, HUD_Z);
        float bannerY = (state == State.Over) ? halfH * 0.05f : halfH * 0.40f;
        banner.transform.localPosition    = new Vector3(0f, bannerY, HUD_Z); banner.characterSize = (portrait ? 0.09f : 0.115f) * hudScale;
        hint.transform.localPosition       = new Vector3(0f, -halfH * 0.66f, HUD_Z); hint.characterSize = (portrait ? 0.042f : 0.055f) * hudScale;
    }

    void UpdateBoostBar(float barW, float barH, float barY)
    {
        float f = Mathf.Clamp01(boost);
        boostFill.localScale = new Vector3(barW * f, barH * 0.72f, 1f);
        boostFill.localPosition = new Vector3(-barW * 0.5f + barW * f * 0.5f, barY, HUD_Z - 0.02f);
        boostMat.color = overdrive ? new Color(1f, 0.55f, 0.15f, 1f)
                                   : Color.Lerp(new Color(0.3f, 0.8f, 1f, 1f), new Color(1f, 0.85f, 0.3f, 1f), f);
    }

    // ===================================================================== run reset
    void ResetRun(bool demo)
    {
        foreach (var b in blades) if (b.tr) Destroy(b.tr.gameObject); blades.Clear();
        foreach (var g in ghosts) if (g.tr) Destroy(g.tr.gameObject); ghosts.Clear();

        state = State.Run;
        runTime = 0f; distScore = 0f; score = 0; grazeScore = 0; comboC = 0; grazeCount = 0;
        gravSign = 1; playerY = FLOORY; vy = 0f;
        fwdSpeed = SPD_BASE; surge = 0f; boost = 0f; overdrive = false; odTimer = 0f; odFlash = 0f;
        camY = 0f; lastGap = 99f;
        attract = demo; attractCd = 0.4f;
        overTimer = 0f; bannerTimer = 0f; flipQueued = false;

        // seed blades: the FIRST is on the CEILING (opposite the floor start) = a free intro pass.
        bladeParity = 1;                 // 1 => ceiling for the first spawn
        spawnZ = 40f;
        for (int k = 0; k < 6; k++) SpawnBlade();

        SetAlpha(odTint, 0f);
        comboText.text = ""; banner.text = "";
        bool portrait = camComp != null && camComp.aspect < 0.95f;
        hint.text = portrait ? "TAP to FLIP gravity\nskim the blades to BOOST"
                             : "TAP / SPACE to FLIP gravity — flip LATE to graze the blades and BOOST";
        hudScore.gameObject.SetActive(true); hudBest.gameObject.SetActive(true);
        PlaceRunner();
        RefreshHud();
        cam.position = new Vector3(0f, 0f, CamZ());
        cam.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, 12f) - cam.position, Vector3.up);
    }

    void PlaceRunner()
    {
        runner.position = new Vector3(0f, playerY, 0f);
    }

    // ===================================================================== blades
    void SpawnBlade()
    {
        bool floor = (bladeParity % 2 == 0);
        bladeParity++;
        float gap = Mathf.Lerp(GAP_BASE, GAP_MIN, Mathf.Clamp01(runTime / 75f)) + Random.Range(-1.5f, 2.5f);
        spawnZ += gap;
        float reach = Mathf.Lerp(REACH_BASE, REACH_MAX, Mathf.Clamp01(runTime / 90f)) + Random.Range(-0.12f, 0.18f);
        reach = Mathf.Clamp(reach, REACH_BASE - 0.1f, REACH_MAX);

        var root = new GameObject("Blade").transform;
        float y = floor ? FLOORY : CEILY;

        var bar = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(bar);
        bar.transform.SetParent(root, false);
        bar.transform.localScale = new Vector3(HALFX * 2f, reach, 0.5f);
        bar.transform.localPosition = new Vector3(0f, floor ? y + reach * 0.5f : y - reach * 0.5f, 0f);
        var warnMat = Mat(new Color(0.9f, 0.16f, 0.12f), 0.1f, 0.4f, 0.55f);
        bar.GetComponent<Renderer>().sharedMaterial = warnMat;

        // white-hot tip edge (the thing you graze)
        var edge = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(edge);
        edge.transform.SetParent(root, false);
        edge.transform.localScale = new Vector3(HALFX * 2f + 0.05f, 0.16f, 0.62f);
        float tipY = floor ? y + reach : y - reach;
        edge.transform.localPosition = new Vector3(0f, tipY, 0f);
        var edgeMat = MatUnlit(new Color(1f, 0.92f, 0.55f));
        edge.GetComponent<Renderer>().sharedMaterial = edgeMat;

        // hazard stripes for readability
        for (int s = -1; s <= 1; s += 2)
        {
            var st = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(st);
            st.transform.SetParent(root, false);
            st.transform.localScale = new Vector3(0.5f, reach * 0.8f, 0.54f);
            st.transform.localPosition = new Vector3(HALFX * 0.55f * s, floor ? y + reach * 0.5f : y - reach * 0.5f, 0.01f);
            st.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(1f, 0.75f, 0.2f, 1f));
        }

        root.position = new Vector3(0f, 0f, spawnZ);
        blades.Add(new Blade { tr = root, warnMat = warnMat, edgeMat = edgeMat,
                               z = spawnZ, prevZ = spawnZ, reach = reach, floor = floor,
                               resolved = false, graced = false });
    }

    // ===================================================================== update
    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, MAX_DT);
        fps = Mathf.Lerp(fps, 1f / Mathf.Max(0.0001f, Time.deltaTime), 0.1f);
        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        ReadInput();

        if (state == State.Over) UpdateOver();
        else UpdatePlaying(dt);

        UpdateGhosts(dt);
        UpdateCamera(dt);
        UpdateFx(dt);
        ptrWasDown = ptrDown;
    }

    void ReadInput()
    {
        ptrDown = Input.GetMouseButton(0) || (Input.touchCount > 0 &&
                  Input.GetTouch(0).phase != TouchPhase.Ended && Input.GetTouch(0).phase != TouchPhase.Canceled);
        bool tap = (ptrDown && !ptrWasDown)
                 || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.UpArrow)
                 || Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.Return);
        if (tap)
        {
            // First manual tap just TAKES CONTROL with a fresh gentle run (no flip yet) so the intro
            // ceiling blade passes harmlessly; every tap after that flips gravity.
            if (attract && state == State.Run) ResetRun(false);
            else flipQueued = true;
        }
    }

    void UpdatePlaying(float dt)
    {
        runTime += dt;

        // forward motion + speed ramp
        float baseSpd = Mathf.Min(SPD_MAX, SPD_BASE + runTime * SPD_RAMP);
        surge = Mathf.MoveTowards(surge, 0f, dt * 7f);
        fwdSpeed = baseSpd + surge + (overdrive ? 6f : 0f);
        float travel = fwdSpeed * dt;
        distScore += travel * (overdrive ? 2f : 1f);

        // resolve flip intent (autopilot in attract)
        bool wantFlip = flipQueued;
        if (attract) wantFlip = AttractWantsFlip();
        flipQueued = false;
        if (wantFlip) DoFlip();

        // integrate gravity arc
        vy += (-gravSign) * GACC * dt;      // gravSign=+1 pulls down (-y); =-1 pulls up (+y)
        playerY += vy * dt;
        if (playerY <= FLOORY) { playerY = FLOORY; if (vy < 0f) vy = 0f; }
        if (playerY >= CEILY)  { playerY = CEILY;  if (vy > 0f) vy = 0f; }

        // move blades toward the runner, resolve pass by swept crossing
        float scrollY = 0f;
        for (int i = blades.Count - 1; i >= 0; i--)
        {
            var b = blades[i];
            b.prevZ = b.z;
            b.z -= travel;
            b.tr.position = new Vector3(0f, 0f, b.z);

            if (!b.resolved)
            {
                // swept crossing of the pass line (z=0), dt-robust
                if (b.prevZ > 0f && b.z <= 0f) ResolvePass(b);
                // extra safety: if somehow inside the pass slab and overlapping, crash
                else if (Mathf.Abs(b.z) < PASS_HALF && Overlap(b) < 0f) { CrashOn(b); return; }
            }

            if (b.z < -14f) { Destroy(b.tr.gameObject); blades.RemoveAt(i); }
        }
        while (blades.Count < 6) SpawnBlade();

        // scrolling rungs for speed sensation
        LayoutRungs(distScore);

        score = Mathf.RoundToInt(distScore * 0.6f) + grazeScore;
        if (score > best) { best = score; PlayerPrefs.SetInt("razorflip_best", best); PlayerPrefs.Save(); }

        // overdrive countdown
        if (overdrive)
        {
            odTimer -= dt;
            boost = Mathf.Clamp01(odTimer / OD_DURATION);
            if (odTimer <= 0f) { overdrive = false; boost = 0f; banner.text = ""; }
        }

        if (runTime > 4.5f && state != State.Over) hint.text = "";
        PlaceRunner();
        RefreshHud();

        // keep the idle demo fresh
        if (attract && runTime > 80f) ResetRun(true);
    }

    int grazeScore;
    const float OD_DURATION = 6.5f;

    // signed clearance of the runner from a blade band: >0 = safe (gap), <=0 = overlapping (crash)
    float Overlap(Blade b)
    {
        if (b.floor)  return (playerY - RR) - (FLOORY + b.reach);   // distance of runner bottom above the floor-blade tip
        else          return (CEILY - b.reach) - (playerY + RR);    // distance of runner top below the ceil-blade tip
    }

    void ResolvePass(Blade b)
    {
        b.resolved = true;
        float gap = Overlap(b);
        lastGap = gap;
        if (gap < 0f) { CrashOn(b); return; }

        if (gap <= GRAZE_MAX)
        {
            b.graced = true;
            comboC++; grazeCount++;
            bool perfect = gap <= PERFECT_G;
            float close = Mathf.Clamp01(1f - gap / GRAZE_MAX);         // 1 = razor
            int mult = overdrive ? 2 : 1;
            int gain = (perfect ? 40 : 16) + Mathf.RoundToInt(close * 40f);
            grazeScore += gain * mult;

            // boost charge scales with closeness
            if (!overdrive)
            {
                boost = Mathf.Clamp01(boost + (perfect ? 0.28f : 0.14f) + close * 0.06f);
                if (boost >= 1f) StartOverdrive();
            }

            // rising pentatonic zip up the graze chain
            int[] pent = { 0, 2, 4, 7, 9, 12, 14, 16, 19, 21, 24 };
            float semis = pent[Mathf.Min(comboC - 1, pent.Length - 1)];
            Juice.Blip(523.25f * Mathf.Pow(2f, semis / 12f), 0.09f, 0.4f);
            Juice.Blip(perfect ? 1320f : 990f, 0.05f, 0.25f);

            // white spark at the tip we just shaved
            float tipY = b.floor ? FLOORY + b.reach : CEILY - b.reach;
            Juice.Pop(new Vector3(0f, tipY, 0.3f), perfect ? new Color(1f, 1f, 0.7f) : Color.white, perfect ? 12 : 7);
            Juice.Shake(perfect ? 0.16f : 0.09f);
            b.edgeMat.color = new Color(1f, 1f, 0.9f);
            odFlash = Mathf.Max(odFlash, perfect ? 1f : 0.6f);

            if (perfect) { banner.text = "RAZOR!"; banner.color = new Color(1f, 0.95f, 0.6f); bannerTimer = 0.55f; }
        }
        // else: a safe-but-cautious clear (too far) — survives, no combo, no boost.
    }

    void DoFlip()
    {
        gravSign = -gravSign;
        if (KICK != 0f) vy = -gravSign * KICK;
        Juice.Blip(gravSign > 0 ? 300f : 430f, 0.06f, 0.3f);
        // trail after-image when boosting
        if (overdrive) SpawnGhost();
        dartCore.color = gravSign > 0 ? new Color(0.2f, 0.95f, 1f) : new Color(1f, 0.35f, 0.85f);
    }

    void StartOverdrive()
    {
        overdrive = true; odTimer = OD_DURATION; boost = 1f;
        surge = Mathf.Min(9f, surge + 6f);
        banner.text = "OVERDRIVE  x2"; banner.color = new Color(1f, 0.8f, 0.3f); bannerTimer = 1.2f;
        Juice.Blip(660f, 0.14f, 0.4f); Juice.Blip(990f, 0.12f, 0.3f);
        Juice.Shake(0.25f);
        odFlash = 1.2f;
    }

    void CrashOn(Blade b)
    {
        state = State.Over;
        overdrive = false; boost = 0f;
        if (score > best) { best = score; PlayerPrefs.SetInt("razorflip_best", best); PlayerPrefs.Save(); }
        Juice.Lose(); Juice.Shake(0.55f);
        float tipY = b.floor ? FLOORY + b.reach : CEILY - b.reach;
        Juice.Pop(new Vector3(0f, Mathf.Lerp(playerY, tipY, 0.5f), 0.2f), new Color(1f, 0.35f, 0.2f), 22);
        hint.text = "";
        hudScore.gameObject.SetActive(false); hudBest.gameObject.SetActive(false);
        bool portrait = camComp != null && camComp.aspect < 0.95f;
        string tail = portrait ? "\n\nTAP to run again" : "\n\nTAP / R  to run again";
        banner.text = "SLICED!\nSCORE  " + score + "\nBEST  " + best + tail;
        banner.color = Color.white;
        bannerTimer = 999f;
        overTimer = 2.6f;
    }

    void UpdateOver()
    {
        if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space) || (ptrDown && !ptrWasDown))
            ResetRun(false);
        else if (attract) { overTimer -= Time.deltaTime; if (overTimer <= 0f) ResetRun(true); }
        flipQueued = false;
    }

    // ---------------------------------------------------------------- idle demo autopilot
    // Flip off the nearest blade that sits on the runner's CURRENT surface, timed so the escaping
    // arc just clears the tip (a safe graze). Alternating spawn + one flip per blade keeps it synced.
    bool AttractWantsFlip()
    {
        if (state != State.Run) return false;
        attractCd -= Time.deltaTime;
        if (attractCd > 0f) return false;

        bool onFloor = gravSign > 0;
        Blade target = null; float nz = 9999f;
        foreach (var b in blades)
        {
            if (b.resolved) continue;
            if (b.floor != onFloor) continue;        // only blades on the surface we're standing on demand a flip
            if (b.z > 0.2f && b.z < nz) { nz = b.z; target = b; }
        }
        if (target == null) return false;

        float tHit = nz / Mathf.Max(1f, fwdSpeed);
        float tClear = TimeToClear(target.reach) + 0.03f;   // small safety margin -> always a clean graze
        if (tHit <= tClear) { attractCd = 0.18f; return true; }
        return false;
    }

    // time for a flip-from-rest arc to raise the runner's clearance to ~0.34 above a blade of this reach.
    // clearance = rise - RR - reach, so to leave a 0.34 gap the runner must RISE (reach + RR + 0.34).
    float TimeToClear(float reach)
    {
        float dy = reach + RR + 0.34f;                 // required rise from the resting surface
        if (dy < 0.05f) dy = 0.05f;
        // dy = KICK*t + 0.5*GACC*t^2  ->  solve for t
        float a = 0.5f * GACC, bq = KICK, cq = -dy;
        float disc = bq * bq - 4f * a * cq;
        return (-bq + Mathf.Sqrt(Mathf.Max(0f, disc))) / (2f * a);
    }

    // ---------------------------------------------------------------- after-image trail
    void SpawnGhost()
    {
        if (ghosts.Count > 14) return;
        var q = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(q); q.name = "Ghost";
        q.transform.position = runner.position;
        q.transform.rotation = dart.rotation;
        q.transform.localScale = new Vector3(0.7f, 0.5f, 1.1f);
        var mat = MatUnlit(new Color(1f, 0.8f, 0.35f, 0.5f));
        q.GetComponent<Renderer>().sharedMaterial = mat;
        ghosts.Add(new Ghost { tr = q.transform, mat = mat, life = 0.4f });
    }

    void UpdateGhosts(float dt)
    {
        for (int i = ghosts.Count - 1; i >= 0; i--)
        {
            var g = ghosts[i];
            g.life -= dt;
            g.tr.position += Vector3.back * dt * 6f;
            var c = g.mat.color; c.a = Mathf.Clamp01(g.life / 0.4f) * 0.5f; g.mat.color = c;
            if (g.life <= 0f) { Destroy(g.tr.gameObject); ghosts.RemoveAt(i); }
        }
    }

    // ---------------------------------------------------------------- camera
    float CamZ()
    {
        float aspect = Mathf.Max(0.35f, camComp != null ? camComp.aspect : 1.6f);
        // pull back when narrow so the tall corridor + blades stay framed
        return -9f - Mathf.Clamp((1.2f - aspect), 0f, 0.9f) * 4.5f;
    }

    void UpdateCamera(float dt)
    {
        if (camComp == null) return;
        AdjustHud();
        float targetFov = FOV + (overdrive ? 7f : 0f) + Mathf.Clamp((fwdSpeed - SPD_BASE) * 0.35f, 0f, 5f);
        camComp.fieldOfView = Mathf.Lerp(camComp.fieldOfView, targetFov, dt * 3f);

        camY = Mathf.Lerp(camY, playerY * 0.16f, 1f - Mathf.Exp(-dt * 6f));
        Vector3 want = new Vector3(0f, camY, CamZ());
        cam.position = Vector3.SmoothDamp(cam.position, want, ref camVel, 0.12f);
        Quaternion look = Quaternion.LookRotation(new Vector3(0f, playerY * 0.2f, 12f) - cam.position, Vector3.up);
        cam.rotation = look;
        if (shakeT > 0.001f)
        {
            shakeT = Mathf.Lerp(shakeT, 0f, dt * 9f);
            cam.rotation = look * Quaternion.Euler(Random.insideUnitSphere * shakeT * 2f);
        }
    }

    // ---------------------------------------------------------------- fx + hud
    void UpdateFx(float dt)
    {
        if (odFlash > 0f) odFlash = Mathf.Max(0f, odFlash - dt * 2.2f);

        // dart faces the flight arc + banks with vy
        if (dart != null)
        {
            float pitch = -Mathf.Atan2(vy, Mathf.Max(6f, fwdSpeed)) * Mathf.Rad2Deg * 0.8f;
            float spin = overdrive ? Time.time * 220f : 0f;
            dart.localRotation = Quaternion.Slerp(dart.localRotation,
                Quaternion.Euler(pitch, 0f, spin), 1f - Mathf.Exp(-dt * 12f));
        }

        // rail rims pulse; brighter on the surface the runner is currently pinned to
        float fl = gravSign > 0 ? 1f : 0.5f, cl = gravSign > 0 ? 0.5f : 1f;
        if (floorRailMat != null) floorRailMat.color = new Color(0.07f, 0.52f, 0.66f) * fl;
        if (ceilRailMat  != null) ceilRailMat.color  = new Color(0.5f, 0.12f, 0.42f) * cl;

        // overdrive golden tint (kept subtle so neon stays readable)
        float targetA = (overdrive && state != State.Over) ? 0.08f + Mathf.Sin(Time.time * 9f) * 0.02f : 0f;
        var otr = odTint.GetComponent<Renderer>();
        SetAlpha(odTint, Mathf.MoveTowards(otr.sharedMaterial.color.a, targetA, dt * 1.2f));

        // combo readout
        if (comboC >= 2 && state != State.Over)
        {
            bool portrait = camComp != null && camComp.aspect < 0.95f;
            comboText.text = (overdrive ? "OVERDRIVE x2  ·  " : "") + "GRAZE x" + comboC;
            comboText.color = overdrive ? new Color(1f, 0.82f, 0.32f) : new Color(0.75f, 1f, 0.95f);
            comboText.characterSize = ((portrait ? 0.05f : 0.078f) + odFlash * 0.028f) * hudScale;
        }
        else comboText.text = "";

        if (bannerTimer > 0f && state != State.Over)
        {
            bannerTimer -= dt;
            if (bannerTimer <= 0f) banner.text = "";
        }

        // keep boost bar synced (AdjustHud already positions it each frame)
        if (showDbg)
            dbg.text = string.Format(
                "fps {0:00}  state {1}  attract {2}\nspd {3:0.0} (surge {4:0.0})  grav {5}\ny {6:0.00}  vy {7:0.0}  lastGap {8:0.00}\nboost {9:0.00}  OD {10}  combo {11}  grazes {12}\nscore {13}  blades {14}",
                fps, state, attract, fwdSpeed, surge, gravSign,
                playerY, vy, lastGap, boost, overdrive, comboC, grazeCount,
                score, blades.Count);
    }

    void RefreshHud()
    {
        if (hudScore) hudScore.text = "SCORE  " + score + "\nSPD  " + Mathf.RoundToInt(fwdSpeed * 3.6f) + " km/h";
        if (hudBest) hudBest.text = "BEST\n" + best;
    }

    void SetAlpha(Transform t, float a)
    {
        var r = t.GetComponent<Renderer>();
        if (r == null) return;
        var c = r.sharedMaterial.color; c.a = a; r.sharedMaterial.color = c;
    }
}
