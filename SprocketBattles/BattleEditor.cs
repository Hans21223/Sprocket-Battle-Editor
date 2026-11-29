using Sprocket;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.HighDefinition;

namespace SprocketBattles;

/// The Battle Editor, opened from Edit battle in the main menu: the battle freezes, a free camera flies over the map, and
/// tanks are placed as markers (a box the size of a tank, its team's colour, a light block at its front). Keys and the
/// mouse are read directly (the game's on-screen GUI doesn't pass its own events to mods).
public sealed partial class BattleEditor : MonoBehaviour
{
    public BattleEditor(IntPtr pointer) : base(pointer) { instance = this; }

    static BattleEditor? instance;

    /// A message on screen from outside the editor (the battle's order runner), open or not.
    internal static void Tell(string text) => instance?.Say(text);

    internal static bool ReturnToMainMenu()
    {
        try
        {
            var scenes = Sprocket.SceneManagement.ISceneManager.Instance
                ?? throw new InvalidOperationException("The game's scene manager isn't ready.");
            if (!scenes.TryGetFirstScene(Sprocket.SceneManagement.SceneFlags.MainMenu, out var menu))
                throw new InvalidOperationException("The game's main menu scene wasn't found.");
            var game = Battle.Controller() ?? throw new InvalidOperationException("The game's scene controller isn't ready.");
            instance?.PrepareSceneExit();
            game.RequestSceneChange(menu);
            return true;
        }
        catch (Exception ex) { Trace.Write($"battle scene exit: {ex}"); Tell(ex.Message); return false; }
    }

    void PrepareSceneExit()
    {
        StopReplayCapture(false);
        pendingReplay = null;
        pendingPlayReturn = null;
        suspendedEditor.Clear();
        if (commanding) StopCommand();
        if (cinemaPlaying) StopCinema("Returning to the main menu.");
        if (editing) Leave();
        Puppet.ReleaseAll();
        Battle.EndScene();
        Mission.Stop();
        foreach (var action in gameInput) action?.Enable();
        gameInput.Clear(); bannerHeld = false; pausing = -1;
    }

    bool editing;
    BattleFile file = new();
    BattleUnit? selected;
    List<(string Path, string Name)> designs = new();    // the picked faction's (every one's for "All")
    List<(string Path, string Name)> allDesigns = new();
    static string faction = "All";
    static string era = "All";
    int design;
    int team;
    string status = "";
    float statusUntil;

    // What editing changed, put back on leaving.
    float timeScaleBefore = 1;
    Camera? gameCamera;
    readonly Dictionary<IntPtr, (Renderer Renderer, bool Enabled, bool RenderingOff)> hiddenRenderers = new();
    readonly List<InputAction> gameInput = new();
    readonly List<Canvas> hud = new();
    readonly List<UnityEngine.Rendering.VolumeComponent> fogs = new();
    CursorLockMode lockBefore;
    bool cursorBefore;
    // The editor's own camera: the game's follows the player's tank from a parent object, putting itself back each frame.
    Camera? view;
    UnityEngine.SceneManagement.Scene? viewScene;
    float yaw, pitch;
    string map = "";
    (Vector3 At, float Height) topView;
    float nextFill;
    int editedBattle; // the battle (game mode) the placed tanks were placed in

    static readonly Color[] TeamColours = { new(0.25f, 0.45f, 0.95f), new(0.9f, 0.3f, 0.25f) };

    void Say(string text) { status = text; statusUntil = Time.unscaledTime + 5; }

    // Performance, shown in the command view: frame time and physics steps per frame (smoothed), and the mod's own time.
    float frameMs = 16, physicsPerFrame, modMs;
    int fixedSteps;
    long modTicks;
    readonly System.Diagnostics.Stopwatch modClock = new();

    public void FixedUpdate() => fixedSteps++;

    public void LateUpdate()
    {
        // Native LOD updates can re-enable models while the editor's simulation is frozen.
        // Rendering-off suppresses those models without disabling or relocating their vehicle.
        if (editing)
        {
            foreach (var (renderer, _, _) in hiddenRenderers.Values)
                if (renderer != null && !renderer.forceRenderingOff) renderer.forceRenderingOff = true;
            foreach (var (renderer, _) in hiddenBelts) renderer.visible = false;
            foreach (var (source, _) in mutedNativeAudio) if (source != null && !source.mute) source.mute = true;
            Guard.Run("camera view preview", CameraPovTick);
            Guard.Run("replay tanks", ReplayLiveHold);
        }
        Guard.Run("Battle Editor screen", DrawScreen);
    }

    public void Update()
    {
        frameMs += (Time.unscaledDeltaTime * 1000 - frameMs) * 0.05f;
        physicsPerFrame += (fixedSteps - physicsPerFrame) * 0.05f;
        modMs += (modTicks * 1000f / System.Diagnostics.Stopwatch.Frequency - modMs) * 0.05f;
        fixedSteps = 0;
        modTicks = 0;
        modClock.Restart();
        Guard.Run("Battle Editor input", Ui.Input); // clicks, wheel, drags and typing on what was drawn last frame
        Guard.Run("Battle editor", Tick);
        Guard.Run("Time of day", TickBattleLighting);
        modTicks += modClock.ElapsedTicks;
    }

    void Tick()
    {
        Battle.StepSceneLifetime();
        // A persistent editor component must release its view when the native battle scene goes away.
        if ((editing || commanding || cinemaPlaying || view != null) && viewScene is { } owned
            && (!owned.IsValid() || !owned.isLoaded))
        { Menu.Cancel(); PrepareSceneExit(); }
        QueueRestartCompletion();
        Battle.PlaceSpawned();
        Battle.RunOrders();
        if (Battle.Mode != null) Battle.ThrottleSight();
        Guard.Run("mission", Mission.Tick);
        Guard.Run("free-for-all", FreeForAll.Tick);
        Guard.Run("gauntlet", Gauntlet.Tick);
        Guard.Run("force control", Puppet.Update);
        Guard.Run("cinematic", CinemaTick);
        Guard.Run("menu", MenuLaunch);
        Guard.Run("replay recording", ReplayTick);
        Guard.Run("replay tanks", ReplayLiveTick);
        if (pausing >= 0 && !editing && !commanding)
        {
            // Left with Esc: the battle stays still under the pause menu; if no pause menu came, it goes on as before.
            if (UnityEngine.SceneManagement.SceneManager.GetSceneByName("PauseMenu").isLoaded) pausing = -1;
            else if (Time.unscaledTime - pausing > 0.6f) { pausing = -1; Time.timeScale = timeScaleBefore; }
        }
        ResumeTick();
        // Started from the Battle Editor's menu: open once the battle's tanks are in (with the battle picked there).
        if (Menu.EditNext && !editing)
        {
            if (Battle.Mode is { } started)
            {
                if (Battle.Spawned(started) && MapBridge.Call("MapNotReadyReason", Battle.Map(started)) == null)
                {
                    Menu.EditNext = false;
                    Enter(started);
                    if (Menu.Opening is { } picked)
                    {
                        Menu.Opening = null;
                        if (picked.Cinema?.Replay == null) replayReturn = null; // a replay opened from a battle keeps the way back
                        SetEditorFile(picked, Tab.Tanks);
                        if (selectAfterOpen is { } id) { selectAfterOpen = null; Select(file.Units.FirstOrDefault(u => u.Id == id)); }
                        Say(string.Equals(picked.Map, map, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(picked.Map)
                            ? $"Editing {picked.Name} on {map}." : $"{picked.Name} was made on {picked.Map}, but the game started {map}. Saving keeps it on {map}.");
                    }
                }
            }
            else FillTeams();
        }
        if (editing || commanding || Mission.Banner != null) { GameInputOff(); ShowCursor(); bannerHeld = !editing && !commanding; }
        else
        {
            if (bannerHeld && !cinemaPlaying) { foreach (var a in gameInput) a?.Enable(); gameInput.Clear(); } // the banner's gone
            bannerHeld = false;
            if (!cinemaPlaying) PhotoPointer();
        }
        var keys = Keyboard.current;
        if (keys == null) return;
        if (Plugin.EditorKeyDown(keys))
        {
            if (recordingReplay != null) StopReplayCapture(true);
            else if (previewing) StopPreview();
            else if (editing && ReplayBack != null) BackToBattle(); // a replay's own battle isn't one to play
            else if (editing) Leave(allowReturn: true);
            else if (cinemaPlaying) { StopCinema("stopped"); ResumeEditor(); }
            else ResumeEditor();
            return;
        }
        if (recordingReplay != null) return; // its strip's buttons answer through the Ui kit
        if (Mission.Banner != null && !editing) return;
        if (cinemaPlaying)
        {
            if (keys.escapeKey.wasPressedThisFrame || Plugin.CommandKeyDown(keys)) StopCinema("stopped");
            return;
        }
        if (Plugin.CommandKeyDown(keys) && !editing)
        {
            if (commanding) StopCommand();
            else if (Battle.Mode is { } battle) StartCommand(battle);
        }
        if (commanding) { CommandUpdate(keys); return; }
        if (!editing) return;
        var mouse = Mouse.current;
        bool overPanel = Ui.Over || Ui.Clicked; // the map doesn't act on what the panels took
        if (previewing) { Preview(keys); return; }
        if (Ui.Busy) return; // typing, or a dropdown list is open
        if (savedList != null) { if (keys.escapeKey.wasPressedThisFrame) savedList = null; return; } // waits for a pick
        if (replayList != null) { if (keys.escapeKey.wasPressedThisFrame) replayList = null; return; }
        if (tab == Tab.Cinema && mouse != null && CameraMoving(mouse, overPanel)) return;
        FlyCamera(keys, mouse, overPanel);
        EditKeys(keys);
        switch (tab)
        {
            case Tab.Mission: MissionMap(mouse, overPanel); break;
            case Tab.Cinema: TimelineInput(mouse); CinemaMap(mouse, overPanel); break;
            default: EditTanks(mouse, overPanel); break;
        }
    }

    bool waitingForRestart;

    void QueueRestartCompletion()
    {
        if (!Battle.RestartQueued || waitingForRestart) return;
        waitingForRestart = true;
        try { BepInEx.Unity.IL2CPP.Utils.MonoBehaviourExtensions.StartCoroutine(this, FinishRestartAtEndOfFrame()); }
        catch { waitingForRestart = false; throw; }
    }

    System.Collections.IEnumerator FinishRestartAtEndOfFrame()
    {
        var endOfFrame = new WaitForEndOfFrame();
        try
        {
            while (Battle.RestartQueued)
            {
                yield return endOfFrame;
                Guard.Run("Battle restart", () => Battle.StepRestart(editing || commanding || view != null
                    || hiddenRenderers.Count != 0 || gameInput.Count != 0 || hud.Count != 0 || fogs.Count != 0));
            }
        }
        finally { waitingForRestart = false; }
    }

    bool bannerHeld; // the game's controls are off for the mission's end banner (not the editor's or command view's)

    // The editor's three parts: placing tanks and their orders, the mission, the cinematic.
    enum Tab { Tanks, Mission, Cinema }
    Tab tab;

    /// The Battle Editor's menu and the battle it's starting.
    static string? mapLoadFailure;

    static void MenuLaunch()
    {
        // Consume failure before a recovery carrier can briefly expose its native running battle.
        // Its tanks are only initialized so the game's scene loader can safely return to the menu.
        if (MapBridge.Call("TakeLoadFailure") is { } failure)
        {
            mapLoadFailure = failure;
            Menu.Cancel();
            NativeDesigner.AbortMapLoad();
            instance?.PrepareSceneExit();
            MainMenu.Uncover();
        }
        if (mapLoadFailure is { } reason)
        {
            if (instance != null) instance.replayToOpen = null;
            MainMenu.Update();
            if (Menu.HasCurrentCustomBattleButton && !Menu.Busy)
            {
                mapLoadFailure = null;
                MainMenu.Open();
                MainMenu.Tell(reason);
            }
            return;
        }
        Menu.Step();
        MainMenu.Update();
        instance?.ReplayMenuTick();
        instance?.DesignMenuTick();
    }

    void SwitchTab(Tab to)
    {
        if (file.Cinema?.Replay != null && to != Tab.Cinema) return;
        if (tab == Tab.Cinema) ClearCameraTools();
        tab = to; tool = Tool.Tanks; missionTool = MissionTool.None; drag = Drag.None;
        Rebuild();
    }

    void Enter(DeathmatchGameMode mode)
    {
        suspendedEditor.Clear();
        if (MapBridge.Call("MapNotReadyReason", Battle.Map(mode)) is { } unavailable)
        { Say(unavailable); return; }
        if (!Battle.Spawned(mode)) { Say("The battle is still loading. Open the editor after its tanks are ready."); return; }
        // An interrupted/repeated opening must restore the original renderer states before taking another snapshot.
        if (editing) Leave();
        else RestoreTanks();
        if (cinemaPlaying) StopCinema("the editor opened");
        Mission.Stop();
        Puppet.ReleaseAll();
        editing = true;
        map = Battle.Map(mode);
        timeScaleBefore = Time.timeScale;
        Time.timeScale = 0; // the battle waits
        OpenView();
        MuteNativeAudio();
        // Only hide the battle's tank renderers: moving a live tank invalidates the tracks' cached world-space state.
        // Its bodies and colliders stay at their native poses while the frozen map shows only the editor's markers.
        var tanks = Battle.Tanks(mode);
        topView = TopView(tanks.Select(t => t.transform.position).ToList(), view!.transform.position);
        // A version 4 replay's own tanks stay visible: the replay poses them (ReplayLiveAt).
        bool replayTanks = (Menu.Opening ?? file).Cinema?.Replay is { VisualVersion: >= 4 };
        if (!replayTanks) foreach (var t in tanks)
        {
            HideInstancedBelts(t);
            foreach (var renderer in VehicleVisualRenderers(t))
            {
                if (renderer == null) continue;
                if (hiddenRenderers.TryAdd(renderer.Pointer, (renderer, renderer.enabled, renderer.forceRenderingOff)))
                { renderer.forceRenderingOff = true; renderer.enabled = false; }
            }
        }
        allDesigns = Files.Designs();
        ShowFaction();
        // A new battle starts empty (Load saved brings the saved one back); returning to the same editor keeps placements.
        if (file.Map != map || mode.GetInstanceID() != editedBattle || file.Units.Count == 0)
        {
            if (Battle.Playing != null && Battle.Playing.Map == map && Battle.Playing.Units.Count > 0)
                file = Battle.Playing;
            else if (file.Map != map || mode.GetInstanceID() != editedBattle)
                file = new BattleFile { Map = map };
        }
        editedBattle = mode.GetInstanceID();
        selected = null;
        Rebuild();
        ToTopView();
        Trace.Write($"editor open on '{map}': {file.Units.Count} tanks placed, {tanks.Count} of the battle's hidden ({hiddenRenderers.Count} renderers), {designs.Count} designs, " +
                    $"{gameInput.Count} game controls, {hud.Count} HUD canvases, {fogs.Count} fogs off, camera over {topView.At} at {topView.Height:0} m");
        Say($"Battle Editor on {map}. Click the ground to place a tank, {Plugin.EditorKey} to leave.");
    }

    internal void SwitchToEditMode()
    {
        if (editing) return;
        if (Gauntlet.IsCurrent(Battle.Playing)) return;
        Mission.Dismiss();
        if (commanding) StopCommand();
        if (Battle.Mode is { } mode)
        {
            Enter(mode);
            Say($"Editing {BattleName}.");
        }
    }

    /// The view from above, for the editor and the command view: its own camera instead of the game's (set up as the
    /// game's is, HDRP settings too; the game's follows the player's tank), the mouse pointer free, and the game's
    /// controls (the right mouse button would aim and open the command wheel), tank HUD and fog off. CloseView puts
    /// it all back.
    void OpenView(bool cinematic = false)
    {
        viewScene = Battle.Mode?.gameObject.scene;
        gameCamera = Camera.main;
        view = new GameObject("Battle Editor camera").AddComponent<Camera>();
        if (gameCamera != null)
        {
            view.CopyFrom(gameCamera);
            if (gameCamera.GetComponent<HDAdditionalCameraData>() is { } hd) hd.CopyTo(view.gameObject.AddComponent<HDAdditionalCameraData>());
            yaw = gameCamera.transform.eulerAngles.y;
            gameCamera.enabled = false;
        }
        view.fieldOfView = 60; // not the gunner's zoom
        lockBefore = Cursor.lockState; cursorBefore = Cursor.visible;
        if (cinematic) Cursor.visible = false; // a cinematic keeps the game's fog and shows nothing but the shot
        else { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
        GameInputOff();
        var ui = UnityEngine.SceneManagement.SceneManager.GetSceneByName("VehicleControlUI");
        if (ui.IsValid() && ui.isLoaded)
            foreach (var root in ui.GetRootGameObjects())
                foreach (var c in root.GetComponentsInChildren<Canvas>())
                    if (c.enabled) { c.enabled = false; hud.Add(c); }
        if (!cinematic) FogsOff();
    }

    /// The editor's view is kept clear of fog (it looks down from far up); a preview and the battle show it again.
    void FogsOff()
    {
        foreach (var v in FindObjectsOfType<UnityEngine.Rendering.Volume>())
        {
            var profile = v.HasInstantiatedProfile() ? v.profile : v.sharedProfile;
            var parts = profile?.components;
            if (parts != null)
                for (int i = 0; i < parts.Count; i++)
                    if (parts[i] != null && parts[i].active && parts[i].TryCast<UnityEngine.Rendering.HighDefinition.Fog>() != null) { parts[i].active = false; fogs.Add(parts[i]); }
        }
    }
    void FogsOn()
    {
        foreach (var f in fogs) if (f != null) f.active = true;
        fogs.Clear();
    }

    void CloseView()
    {
        foreach (var a in gameInput) a?.Enable();
        gameInput.Clear();
        foreach (var c in hud) if (c != null) c.enabled = true;
        hud.Clear();
        FogsOn();
        if (gameCamera != null) gameCamera.enabled = true;
        if (view != null) Destroy(view.gameObject);
        view = null;
        viewScene = null;
        Cursor.lockState = lockBefore; Cursor.visible = cursorBefore;
    }

    void RestoreTanks()
    {
        RestoreInstancedBelts();
        foreach (var (renderer, enabled, renderingOff) in hiddenRenderers.Values)
            if (renderer != null) { renderer.enabled = enabled; renderer.forceRenderingOff = renderingOff; }
        hiddenRenderers.Clear();
    }

    /// The mouse pointer, which the game hides and locks every frame while you're in a tank: shown again every frame,
    /// and last thing in the frame (from OnGUI) too.
    static void ShowCursor()
    {
        if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
        if (!Cursor.visible) Cursor.visible = true;
    }

    // Photo mode leaves the mouse pointer on screen, in the way of the shot: it hides after 1.5 s without the mouse
    // moving (and while a button turns the camera), and comes back when the mouse moves, for the photo mode panel.
    bool pointerHidden;
    float pointerMoved;

    void PhotoPointer()
    {
        bool photo = UnityEngine.SceneManagement.SceneManager.GetSceneByName("PhotomodeOverlay").isLoaded;
        var mouse = Mouse.current;
        if (!photo || mouse == null)
        {
            if (pointerHidden) { pointerHidden = false; Cursor.visible = true; }
            return;
        }
        bool turning = mouse.rightButton.isPressed || mouse.middleButton.isPressed;
        bool moved = mouse.delta.ReadValue().sqrMagnitude > 0.5f || mouse.leftButton.isPressed || mouse.scroll.ReadValue().y != 0;
        if (moved && !turning) pointerMoved = Time.unscaledTime;
        pointerHidden = turning || Time.unscaledTime - pointerMoved > 1.5f;
        if (Cursor.visible == pointerHidden) Cursor.visible = !pointerHidden;
    }

    /// Every game control that's on, off until leaving (the game may switch some back on, so every frame).
    void GameInputOff()
    {
        // The game's pause key is left on whenever Esc has nothing else to do, so Esc brings up the game's pause menu from
        // the editor (EditKeys), the command view (CommandUpdate) and under the mission's end banner. Off while Esc puts
        // down a tool, a pick, a name being typed, a preview, a selection or a tank under your control. (Switching the
        // game's pause key off and on again is the likely cause of a crash on leaving a battle for the main menu.)
        bool escPauses = editing ? !Ui.Busy && !previewing && savedList == null && replayList == null && tool == Tool.Tanks && missionTool == MissionTool.None && keyPick == KeyPick.None
                       : commanding ? chosen.Count == 0 && puppet == null
                       : true;
        var on = InputSystem.ListEnabledActions();
        for (int i = 0; i < on.Count; i++)
        {
            if (escPauses && on[i].name == "TogglePause") continue;
            on[i].Disable(); gameInput.Add(on[i]);
        }
        if (escPauses) foreach (var a in gameInput) if (a != null && a.name == "TogglePause" && !a.enabled) a.Enable();
    }

    /// On the Custom Battle screen opened by the Battle Editor button: a team with no tanks gets a validated loading tank
    /// (the screen won't start without), written into the battle setup the screen checks. Checked twice a second while
    /// the screen is up, as the screen sets its teams up after it shows. The tank is hidden in the editor.
    void FillTeams()
    {
        if (Time.unscaledTime < nextFill) return;
        nextFill = Time.unscaledTime + 0.5f;
        var edit = FindObjectOfType<Sprocket.CustomBattles.CustomBattleCreation>()?.ConfigEdit;
        var teams = edit?.Config?.Teams;
        if (edit == null || teams == null) return;
        if (!teams.Any(t => t != null && t.UnitCount == 0)) return;
        if (Battle.LoadingVehicle() is not { } loading)
        { Say("No usable loading tank found. Check game files or fix a design's tracks before opening the editor."); return; }
        int filled = 0;
        for (int t = 0; t < teams.Length; t++)
            if (teams[t] != null && teams[t].UnitCount == 0)
            {
                teams[t].Units.Add(loading.Unit, new Sprocket.CustomBattles.UnitInstanceInfo { Count = 1 });
                filled++;
            }
        if (filled == 0) return;
        edit.RaiseDirtyFlags(Sprocket.CustomBattles.BattleConfigDirtyFlags.Everything);
        Trace.Write($"setup screen: {filled} empty teams given validated loading vehicle {loading.Path}");
        Say($"Battle Editor: empty teams got a temporary loading tank. Pick the map and start; it won't be in your battle.");
    }

    /// Straight down over the middle of `spots`, high enough to see them all (over `fallback` if there are none).
    static (Vector3 At, float Height) TopView(List<Vector3> spots, Vector3 fallback)
    {
        spots = spots.Where(p => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z)).ToList(); // a tank thrown out of the world
        if (spots.Count == 0) return (fallback, 150);
        var middle = spots.Aggregate(Vector3.zero, (s, p) => s + p) / spots.Count;
        float spread = spots.Max(p => Vector3.Distance(new Vector3(p.x, middle.y, p.z), middle));
        return (middle, Math.Clamp(spread * 1.6f, 120, 800));
    }

    /// Looking straight down on the placed tanks, all of them; with none placed, on where the battle's own spawned.
    void ToTopView()
    {
        if (view == null) return;
        var over = file.Units.Count > 0 ? TopView(file.Units.Select(u => Files.Vector(u.Position)).ToList(), topView.At) : topView;
        pitch = 89;
        view.transform.SetPositionAndRotation(over.At + Vector3.up * over.Height, Quaternion.Euler(pitch, yaw, 0));
    }

    void ClearAll()
    {
        if (file.Units.Count == 0) return;
        Say($"Cleared {file.Units.Count} tanks (Load saved brings back the last saved battle).");
        file.Units.Clear();
        Select(null);
    }

    float pausing = -1; // left for the pause menu: when, until it shows (the battle stays still meanwhile)

    void Leave(bool forPause = false, bool allowReturn = false)
    {
        if ((forPause || allowReturn) && Battle.Mode is { } owner)
        {
            suspendedEditor.Suspend(owner.GetInstanceID(), owner.gameObject.scene.handle, timeScaleBefore);
            suspendedView = view != null ? (view.transform.position, view.transform.rotation, view.fieldOfView) : null;
        }
        else { suspendedEditor.Clear(); suspendedView = null; }
        editing = false;
        tool = Tool.Tanks;
        drag = Drag.None;
        foreach (var (_, root) in markers) Drop(root);
        markers.Clear();
        foreach (var o in lines) Drop(o);
        lines.Clear();
        ClearMarks();
        pickable.Clear();
        previewing = false;
        ClearCameraTools();
        replayList = null;
        ClearReplayVisuals();
        RestoreTanks();
        RestoreNativeAudio();
        CloseView();
        if (forPause) pausing = Time.unscaledTime; // the pause menu keeps the battle still and starts it again itself
        else Time.timeScale = timeScaleBefore;
        Trace.Write($"editor closed at frame {Time.frameCount}, physics time {Time.fixedTime:0.000}: native visibility, controls and camera restored");
        Plugin.ModLog.LogInfo("EDITOR closed");
    }

    // ---------- camera ----------

    Vector3? grab; // the ground point the middle mouse button holds while panning

    /// Mouse: right button drag looks around, middle button drag pans (the ground stays under the mouse), the wheel
    /// zooms toward the mouse. Keys: W A S D, R / F fly, Shift faster. All faster the higher up.
    void FlyCamera(Keyboard keys, Mouse? mouse, bool overPanel)
    {
        var cam = view;
        if (cam == null) return;
        var at = cam.transform.position;
        float speed = Math.Max(20, Math.Abs(at.y - topView.At.y)) * (keys.shiftKey.isPressed ? 2f : 0.7f) * Time.unscaledDeltaTime;
        if (mouse != null && mouse.rightButton.isPressed)
        {
            var d = mouse.delta.ReadValue() * 0.15f;
            yaw += d.x; pitch = Math.Clamp(pitch - d.y, -89, 89);
        }
        var flat = Quaternion.Euler(0, yaw, 0);
        var move = Vector3.zero;
        if (keys.wKey.isPressed) move += flat * Vector3.forward;
        if (keys.sKey.isPressed) move -= flat * Vector3.forward;
        if (keys.dKey.isPressed) move += flat * Vector3.right;
        if (keys.aKey.isPressed) move -= flat * Vector3.right;
        if (keys.rKey.isPressed) move += Vector3.up;
        if (keys.fKey.isPressed) move -= Vector3.up;
        at += move * speed;
        if (mouse != null)
        {
            var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (mouse.middleButton.wasPressedThisFrame && !overPanel) grab = Ground(ray) ?? Flat(ray, topView.At.y);
            if (!mouse.middleButton.isPressed) grab = null;
            if (grab is { } held && Flat(ray, held.y) is { } under) at += new Vector3(held.x - under.x, 0, held.z - under.z);
            float wheel = mouse.scroll.ReadValue().y;
            if (wheel != 0 && !overPanel && (Ground(ray) ?? Flat(ray, topView.At.y)) is { } target)
            {
                float d = Vector3.Distance(at, target);
                at += ray.direction * Math.Min(d * 0.2f * Math.Sign(wheel), d - 5); // never through the ground
            }
        }
        cam.transform.SetPositionAndRotation(at, Quaternion.Euler(pitch, yaw, 0));
    }

    /// Where `ray` meets the level `y`, if it goes that way.
    static Vector3? Flat(Ray ray, float y)
    {
        if (Math.Abs(ray.direction.y) < 1e-4f) return null;
        float t = (y - ray.origin.y) / ray.direction.y;
        return t > 0 ? ray.origin + ray.direction * t : null;
    }

    // ---------- tanks ----------

    /// Keys for what the panels' buttons do. Tab and 1 / 2 pick the design and team of the next tank placed.
    void EditKeys(Keyboard keys)
    {
        bool shift = keys.shiftKey.isPressed, ctrl = keys.ctrlKey.isPressed;
        if (file.Cinema?.Replay == null && keys.tabKey.wasPressedThisFrame && designs.Count > 0) PickDesign((design + (shift ? designs.Count - 1 : 1)) % designs.Count);
        if (file.Cinema?.Replay == null && keys.digit1Key.wasPressedThisFrame) team = 0;
        if (file.Cinema?.Replay == null && keys.digit2Key.wasPressedThisFrame) team = 1;
        if (file.Cinema?.Replay == null && keys.qKey.wasPressedThisFrame) { if (tab == Tab.Mission) TurnObstacle(shift ? -1 : -15); else Turn(shift ? -1 : -15); }
        if (file.Cinema?.Replay == null && keys.eKey.wasPressedThisFrame) { if (tab == Tab.Mission) TurnObstacle(shift ? 1 : 15); else Turn(shift ? 1 : 15); }
        if (keys.deleteKey.wasPressedThisFrame || keys.backspaceKey.wasPressedThisFrame) { if (tab == Tab.Mission) RemoveMissionPick(); else if (tab == Tab.Cinema) DeleteKey(); else Remove(); }
        if (file.Cinema?.Replay == null && keys.pKey.wasPressedThisFrame) Drive();
        if (ctrl && keys.sKey.wasPressedThisFrame) Save();
        if (ctrl && keys.lKey.wasPressedThisFrame) LoadSaved();
        if (keys.tKey.wasPressedThisFrame) ToTopView();
        if (keys.escapeKey.wasPressedThisFrame)
        {
            // Esc: a tool or a pick in hand put down; with none, out of the editor and into the game's pause menu (the game
            // opens it on the same Esc, its pause key left on while editing).
            if (tool != Tool.Tanks || missionTool != MissionTool.None || keyPick != KeyPick.None) { tool = Tool.Tanks; missionTool = MissionTool.None; keyPick = KeyPick.None; }
            else Leave(forPause: true);
        }
        if (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame) Play();
    }

    // What the left mouse button does on the map: work on tanks; add points to the selected tank's path; or pick the
    // selected tank's main target.
    enum Tool { Tanks, Path, Target }
    Tool tool;
    enum Drag { None, Move, Turn, Point }
    Drag drag;
    int dragPoint;

    /// Mouse on the map. Click the ground to place a tank (keep holding and drag to point it), click a tank to pick it
    /// (drag to move it), drag the tip of a tank's arrow to turn it, drag a path point to move it.
    void EditTanks(Mouse? mouse, bool overPanel)
    {
        var cam = view;
        if (mouse == null || cam == null) return;
        var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
        if (mouse.leftButton.wasPressedThisFrame && !overPanel) Press(ray);
        if (!mouse.leftButton.isPressed) drag = Drag.None;
        if (drag == Drag.None || selected == null || Ground(ray) is not { } to) return;
        var at = Files.Vector(selected.Position);
        switch (drag)
        {
            case Drag.Move when Vector3.Distance(to, at) > 0.2f:
                selected.Position = Files.Array(to);
                selected.AtSpawn = false;
                Place(selected);
                DrawLines();
                break;
            case Drag.Turn when Vector2.Distance(new Vector2(to.x, to.z), new Vector2(at.x, at.z)) > 1.5f:
                selected.Yaw = (Mathf.Atan2(to.x - at.x, to.z - at.z) * Mathf.Rad2Deg + 360) % 360;
                Place(selected);
                break;
            case Drag.Point when dragPoint < selected.Path.Count && Vector3.Distance(to, Files.Vector(selected.Path[dragPoint])) > 0.2f:
                var point = selected.Path[dragPoint];
                (point[0], point[1], point[2]) = (to.x, to.y, to.z);
                DrawLines();
                break;
        }
    }

    void Press(Ray ray)
    {
        var hit = Pick(ray);
        if (tool == Tool.Path && selected != null)
        {
            if (hit is { Part: Part.Point } p && p.Unit == selected) { drag = Drag.Point; dragPoint = p.Index; }
            else if (hit is { Part: Part.Body, Unit: { } other }) { tool = Tool.Tanks; Select(other); }
            else if (Ground(ray) is { } at) { selected.AddPoint(Files.Array(at)); DrawLines(); }
            return;
        }
        if (tool == Tool.Target && selected != null)
        {
            tool = Tool.Tanks;
            if (hit is not { Part: Part.Body, Unit: { } enemy } || enemy == selected) Say("No target picked.");
            else if (!file.FreeForAll && enemy.Team == selected.Team) Say($"{enemy.Id} is on the same team: pick a tank of the other team.");
            else
            {
                selected.SetTarget(enemy.Id, selected.Attack?.Engage ?? "stopToFire");
                DrawLines();
                Say($"{selected.Id} goes for {enemy.Id} once its path is done.");
            }
            return;
        }
        switch (hit?.Part)
        {
            case Part.Body: Select(hit.Unit); drag = Drag.Move; break;
            case Part.Tip: Select(hit.Unit); drag = Drag.Turn; break;
            case Part.Point: Select(hit.Unit); drag = Drag.Point; dragPoint = hit.Index; break;
            case Part.Zone or Part.Mine or Part.Obstacle or Part.CamKey: break;
            default:
                if (Ground(ray) is not { } spot || designs.Count == 0) break;
                var placed = new BattleUnit { Id = file.NewId(), Team = team, Blueprint = designs[design].Path, Position = Files.Array(spot), Yaw = selected?.Yaw ?? yaw };
                file.Units.Add(placed);
                Select(placed);
                drag = Drag.Turn; // keep holding and drag to point it
                break;
        }
    }

    void Select(BattleUnit? unit)
    {
        if (unit != selected) tool = Tool.Tanks;
        selected = unit;
        Rebuild();
    }

    void StartPath()
    {
        if (selected == null) return;
        tool = tool == Tool.Path ? Tool.Tanks : Tool.Path;
        if (tool == Tool.Path) Say($"Path for {selected.Id}: click the ground to add points, drag a point to move it. Done (or Esc) to finish.");
    }

    void StartTarget()
    {
        if (selected == null) return;
        tool = tool == Tool.Target ? Tool.Tanks : Tool.Target;
        if (tool == Tool.Target) Say($"Main target for {selected.Id}: click {(file.FreeForAll ? "any other tank" : "a tank of the other team")}.");
    }

    /// The factions to pick designs from: all of them, then each in the list's order (yours first, the game's last).
    string[] Factions() => new[] { "All" }.Concat(allDesigns.Select(d => Files.FactionOf(d.Path)).Distinct()).ToArray();

    /// The eras to pick designs from: all, then the game's (its own and custom ones), oldest first.
    static string[] EraNames() => new[] { "All" }.Concat(Files.EraList().Select(e => e.Name)).ToArray();

    /// The design list cut to the picked faction, era and search (the design in hand kept if it's in it), each with
    /// the note its row shows: its faction when all are listed, else its era (read here once, not every frame).
    void ShowFaction()
    {
        var holding = designs.ElementAtOrDefault(design).Path;
        if (faction != "All" && !allDesigns.Any(d => Files.FactionOf(d.Path) == faction)) faction = "All";
        if (!EraNames().Contains(era)) era = "All";
        designs = allDesigns.Where(d => (faction == "All" || Files.FactionOf(d.Path) == faction) && (era == "All" || Files.EraOf(d.Path) == era)
            && (designSearch.Length == 0 || d.Name.Contains(designSearch, StringComparison.OrdinalIgnoreCase))).ToList();
        designNotes.Clear();
        foreach (var d in designs) designNotes[d.Path] = faction == "All" ? Files.FactionOf(d.Path) : Files.EraOf(d.Path);
        design = Math.Max(0, designs.FindIndex(d => d.Path == holding));
        Ui.ScrollTop("designs");
        PickDesign(design);
    }

    void PickDesign(int index)
    {
        design = index;
        Ui.ShowRow("designs", design, 8);
    }

    void Turn(float by)
    {
        if (selected == null) return;
        selected.Yaw = (selected.Yaw + by + 360) % 360;
        Place(selected);
    }

    void Remove()
    {
        if (selected == null) return;
        // A camera following it keeps its keys where they were, around where the tank stood.
        var gone = selected;
        foreach (var c in file.Cinema?.Cameras ?? new())
            if (c.Follow == gone.Id) Cinema.Refollow(c, null, id => id == gone.Id ? (Files.Vector(gone.Position), gone.Yaw) : null);
        file.Remove(selected);
        Select(null);
    }

    /// The selected tank is the one you drive, or no longer.
    void Drive()
    {
        if (selected == null) return;
        bool mine = selected.Control != "player";
        foreach (var u in file.Units) if (u.Control == "player") u.Control = "ai";
        selected.Control = mine ? "player" : "ai";
        Rebuild();
    }

    // Load saved: the battles saved on this map, to pick one from (null: the list is closed).
    List<(BattleFile Battle, string When)>? savedList;

    void LoadSaved()
    {
        replayList = null;
        bool replayEdits = file.Cinema?.Replay != null;
        savedList = Files.SavedBattles().Where(b => !b.Battle.Locked && string.Equals(b.Battle.Map, map, StringComparison.OrdinalIgnoreCase))
            .Where(b => (b.Battle.Cinema?.Replay != null) == replayEdits)
            .Select(b => (b.Battle, File.GetLastWriteTime(b.Path).ToString("d MMM HH:mm"))).ToList();
        Ui.ScrollTop("saved battles");
        if (savedList.Count == 0) { savedList = null; Say(replayEdits ? "No saved replay edits on this map yet." : $"No battles saved on {map} yet (Save makes one)."); }
    }

    void LoadBattle(BattleFile saved)
    {
        savedList = null;
        if (saved.Cinema?.Replay == null) replayReturn = null;
        SetEditorFile(saved, tab);
        Say(file.Cinema?.Replay != null ? $"Loaded replay edits: {BattleName}." : $"Loaded {BattleName}: {file.Units.Count} tanks");
    }

    // ---------- markers ----------

    // What a click can land on: a tank's body, the tip of its arrow (turns it), or one of its path points.
    enum Part { Body, Tip, Point, Zone, Mine, Obstacle, CamKey }
    sealed record Hit(BattleUnit? Unit, Part Part, int Index);
    readonly Dictionary<IntPtr, Hit> pickable = new();
    readonly List<(BattleUnit Unit, GameObject Root)> markers = new();
    readonly List<GameObject> lines = new();

    /// The marker, arrow tip or path point under the mouse, if any.
    Hit? Pick(Ray ray)
    {
        foreach (var h in Physics.RaycastAll(ray, 5000).OrderBy(h => h.distance))
            if (h.collider != null && pickable.TryGetValue(h.collider.gameObject.Pointer, out var hit) && !LockedAt(hit)) return hit;
        return null;
    }

    /// The ground under the mouse: the first thing hit that isn't the editor's or a tank.
    Vector3? Ground(Ray ray)
    {
        foreach (var h in Physics.RaycastAll(ray, 5000).OrderBy(h => h.distance))
        {
            if (h.collider == null || pickable.ContainsKey(h.collider.gameObject.Pointer)) continue;
            if (h.collider.attachedRigidbody != null) continue;
            if (h.collider.GetComponentInParent<Sprocket.Vehicles.VehicleObject>() != null) continue;
            if (h.collider.GetComponentInParent<Sprocket.Vehicles.VehicleBehaviour>() != null) continue;
            return h.point;
        }
        return null;
    }

    void Rebuild()
    {
        foreach (var (_, root) in markers) Drop(root);
        markers.Clear();
        pickable.Clear();
        if (!ReplayMarkers()) foreach (var unit in file.Units) if (!Hidden(unit)) markers.Add((unit, Marker(unit)));
        if (file.Cinema?.Replay == null) DrawLines();
        else { foreach (var o in lines) Drop(o); lines.Clear(); }
        ClearMarks();
        if (tab == Tab.Mission) MissionMarks();
        if (tab == Tab.Cinema) CinemaMarks();
        Physics.SyncTransforms();
    }

    /// A tank's marker: the design's shape (Shapes: once a tank of it has been in a battle; a box the size of a tank
    /// till then) in its team's colour (lighter when picked), a yellow plate (on the box's front, or over the shape)
    /// when you drive it, and an arrow over it showing where it points, with a ball at the tip to turn it by.
    GameObject Marker(BattleUnit unit)
    {
        bool picked = unit == selected;
        var colour = unit.Reserve ? Color.Lerp(TeamColours[unit.Team % 2], Color.black, 0.55f) : TeamColours[unit.Team % 2];
        var body = picked ? Color.Lerp(colour, Color.white, 0.5f) : colour;
        var root = new GameObject("Battle Editor tank " + unit.Id);
        float front = 3.25f, top = 2.2f;
        if (Shapes.Of(unit.Blueprint) is { } shape)
        {
            var o = new GameObject("Battle Editor tank shape");
            o.transform.SetParent(root.transform, false);
            o.AddComponent<MeshFilter>().sharedMesh = shape;
            o.AddComponent<MeshRenderer>();
            Colour(o, body);
            var bounds = shape.bounds;
            var box = o.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = bounds.size;
            pickable[o.Pointer] = new Hit(unit, Part.Body, 0);
            front = Math.Max(1, bounds.max.z); top = bounds.max.y;
            if (unit.Control == "player") Block(root, new Vector3(bounds.center.x, top + 0.1f, bounds.center.z), new Vector3(1.6f, 0.15f, 1.6f), Color.yellow);
        }
        else
        {
            Block(root, new Vector3(0, 1.1f, 0), new Vector3(3.2f, 2.2f, 6.5f), body, new Hit(unit, Part.Body, 0));
            Block(root, new Vector3(0, 1.4f, 3.26f), new Vector3(1.6f, 0.6f, 0.15f), unit.Control == "player" ? Color.yellow : Color.white);
        }
        // From the middle to past the front, over the top.
        var arrow = picked ? Color.white : Color.Lerp(colour, Color.white, 0.6f);
        float y = top + 0.25f;
        Block(root, new Vector3(0, y, (front + 3.75f) / 2), new Vector3(0.45f, 0.12f, front + 3.75f), arrow);
        Block(root, new Vector3(-0.77f, y, front + 2.83f), new Vector3(0.45f, 0.12f, 2.4f), arrow, turn: 40);
        Block(root, new Vector3(0.77f, y, front + 2.83f), new Vector3(0.45f, 0.12f, 2.4f), arrow, turn: -40);
        Block(root, new Vector3(0, y, front + 4.35f), Vector3.one * 1.3f, picked ? Color.yellow : Color.white, new Hit(unit, Part.Tip, 0), PrimitiveType.Sphere);
        // A cyan disc over a tank the player picks the design of.
        if (unit.Pick && unit.Team == 0) Block(root, new Vector3(0, top + 1.6f, 0), new Vector3(2.4f, 0.08f, 2.4f), PickColour, shape: PrimitiveType.Cylinder);
        root.transform.SetPositionAndRotation(Files.Vector(unit.Position), Quaternion.Euler(0, unit.Yaw, 0));
        return root;
    }

    void Block(GameObject root, Vector3 at, Vector3 size, Color colour, Hit? hit = null, PrimitiveType shape = PrimitiveType.Cube, float turn = 0)
    {
        var o = GameObject.CreatePrimitive(shape);
        o.transform.SetParent(root.transform, false);
        o.transform.localPosition = at;
        o.transform.localRotation = Quaternion.Euler(0, turn, 0);
        o.transform.localScale = size;
        Colour(o, colour);
        if (hit != null) pickable[o.Pointer] = hit;
        else NoCollider(o);
    }

    void Place(BattleUnit unit)
    {
        foreach (var (u, root) in markers)
            if (u == unit) root.transform.SetPositionAndRotation(Files.Vector(unit.Position), Quaternion.Euler(0, unit.Yaw, 0));
        // The battle is frozen, so physics never catches up by itself: without this, clicks find the markers where they were made.
        Physics.SyncTransforms();
    }

    /// Every tank's path (a line through its points, a post at each) and its main target (a red line from the end of
    /// its path to the target). The picked tank's are brighter.
    void DrawLines()
    {
        foreach (var o in lines) Drop(o);
        lines.Clear();
        foreach (var key in pickable.Where(p => p.Value.Part == Part.Point).Select(p => p.Key).ToList()) pickable.Remove(key);
        foreach (var unit in file.Units)
        {
            if (Hidden(unit)) continue;
            bool picked = unit == selected;
            var colour = Color.Lerp(TeamColours[unit.Team % 2], picked ? Color.white : Color.black, picked ? 0.35f : 0.25f);
            var from = Files.Vector(unit.Position);
            var path = unit.Path;
            for (int i = 0; i < path.Count; i++)
            {
                var to = Files.Vector(path[i]);
                lines.Add(Line(from, to, 0.6f, picked ? 0.5f : 0.3f, colour));
                var post = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                post.name = "Battle Editor path point";
                post.transform.SetPositionAndRotation(to + Vector3.up * 0.6f, Quaternion.identity);
                post.transform.localScale = new Vector3(1.6f, 0.6f, 1.6f);
                Colour(post, picked ? Color.white : colour);
                pickable[post.Pointer] = new Hit(unit, Part.Point, i);
                lines.Add(post);
                from = to;
            }
            if (unit.Attack?.Target is { } id && file.Units.FirstOrDefault(u => u.Id == id) is { } enemy)
                lines.Add(Line(from, Files.Vector(enemy.Position), 2.8f, picked ? 0.4f : 0.2f, new Color(1f, 0.2f, 0.1f)));
        }
        Physics.SyncTransforms();
    }

    GameObject Line(Vector3 a, Vector3 b, float up, float width, Color colour)
    {
        var o = GameObject.CreatePrimitive(PrimitiveType.Cube);
        o.name = "Battle Editor line";
        var d = b - a;
        o.transform.SetPositionAndRotation((a + b) / 2 + Vector3.up * up, d.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(d) : Quaternion.identity);
        o.transform.localScale = new Vector3(width, width * 0.4f, d.magnitude);
        NoCollider(o);
        Colour(o, colour);
        return o;
    }

    /// Off at once (a destroyed object's collider stays in the physics scene until the frame ends), then gone.
    static void NoCollider(GameObject o) { var c = o.GetComponent<Collider>(); c.enabled = false; Destroy(c); }

    static void Drop(GameObject? o) { if (o == null) return; o.SetActive(false); Destroy(o); }

    /// A flat colour the game's renderer can draw (a new object's own material is one it can't: pink), one per colour.
    static void Colour(GameObject o, Color c)
    {
        var r = o.GetComponent<Renderer>();
        if (!Materials.TryGetValue(c, out var m) || m == null)
        {
            markerShader ??= Shader.Find("HDRP/Unlit") ?? Shader.Find("HDRP/Lit");
            if (markerShader == null) return;
            m = new Material(markerShader);
            m.SetColor("_UnlitColor", c);
            m.SetColor("_BaseColor", c);
            Materials[c] = m;
        }
        r.sharedMaterial = m;
    }

    static Shader? markerShader;
    static readonly Dictionary<Color, Material> Materials = new();

    // ---------- files ----------

    /// The battle's name: as named, or the map's.
    string BattleName => string.IsNullOrWhiteSpace(file.Name) ? map : file.Name;

    static string PathFor(string name) => Files.BattlePath(name);

    void Save()
    {
        file.FreeForAllSpawns = null; // An edited battle always keeps its placed spawn positions.
        file.Map = map;
        if (string.IsNullOrWhiteSpace(file.Name)) file.Name = map;
        Directory.CreateDirectory(Files.Battles);
        SavedFiles.Write(PathFor(file.Name), file.ToJson());
        Trace.Write($"editor saved {PathFor(file.Name)}: {file.Units.Count} tanks");
        Say("Saved: " + PathFor(file.Name));
    }

    /// Save, then play: the battle restarts with these tanks where they were placed.
    void Play()
    {
        if (file.Cinema?.Replay != null) { Save(); StartPreview(); return; }
        Trace.Write($"editor play requested '{BattleName}' on {map}: {file.Units.Count} tanks");
        void Stop(string reason)
        {
            Trace.Write($"editor play stopped: {reason}");
            Say(reason);
        }
        if (file.Units.Count == 0) { Stop("Place some tanks first."); return; }
        if (file.Units.All(u => u.Reserve)) { Stop("Every tank is a reserve: at least one has to start on the map."); return; }
        file.FreeForAllSpawns = null; // Also discard inherited launcher settings before validation.
        if (Battle.CannotPlay(file) is { } why) { Stop(why); return; }
        var mode = Battle.Mode;
        if (mode == null) { Stop("The battle is gone."); return; }
        Save();
        // Prepare the native spawn plan while the editor keeps the map frozen. A rejected plan must leave the
        // editor visible instead of resuming the loading bridge's tanks at their default positions.
        if (Battle.Play(mode, file) is { } error) { Stop(error); return; }
        Trace.Write($"editor play accepted '{BattleName}': native positions prepared before physics");
        var returnScene = mode.gameObject.scene.handle;
        float returnSpeed = timeScaleBefore;
        Leave(allowReturn: true);
        pendingPlayReturn = (file, returnScene, returnSpeed, Time.unscaledTime);
        Say($"Playing: {Plugin.EditorKey} returns to this editor. {Plugin.CommandKey} opens commands.");
    }

    // ---------- on screen ----------

    static readonly Color PickColour = new(0.2f, 0.85f, 0.95f);
    const float Bar = 48, Side = 340, Inspector = 360;
    string designSearch = "";
    readonly Dictionary<string, string> designNotes = new();

    /// The game hides and locks the pointer every frame while you're in a tank: shown again last thing in the frame.
    public void OnGUI()
    {
        if (pointerHidden || cinemaPlaying) { if (Cursor.visible) Cursor.visible = false; }
        else if (editing || commanding || Mission.Banner != null) ShowCursor();
    }

    /// Every frame (from LateUpdate): the editor's or command view's screen, the mission's messages and banner, the
    /// replay recording strip and the message line, drawn with the Ui kit.
    void DrawScreen()
    {
        if (!Ui.Begin()) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            if (cinemaPlaying) return; // nothing over the shot
            if (editing) Guard.Run("Battle editor panels", Panels);
            if (commanding) Guard.Run("Command view panels", CommandPanels);
            if (!editing) Guard.Run("mission overlay", MissionOverlay);
            if (recordingReplay != null) Guard.Run("replay recording", ReplayRecordingPanel);
            Guard.Run("Battle Editor menu", MainMenu.Draw);
            if (Time.unscaledTime < statusUntil && !string.IsNullOrEmpty(status))
            {
                float width = Math.Min(Ui.W - 40, Math.Max(360, Ui.Width(status) + 40));
                Ui.Box(new Rect((Ui.W - width) / 2f, editing ? Bar + 10 : 16, width, 34), status);
            }
        }
        finally
        {
            Ui.End();
            modTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
        }
    }

    void Panels()
    {
        if (previewing) { PreviewPanel(); return; }
        TopBar();
        if (savedList != null) { SavedPanel(); return; }
        if (replayList != null) { ReplayListPanel(); return; }
        HierarchyPanel(tab == Tab.Cinema || file.Cinema?.Replay != null ? Ui.H * 0.3f
            : tab == Tab.Tanks && selected != null ? Ui.H * 0.34f : Ui.H - Bar - 54);
        if (file.Cinema?.Replay != null) { CinemaPanels(); return; }
        switch (tab)
        {
            case Tab.Mission:
                if (MissionLimitsPanel()) RulesPanel();
                else MissionPanels();
                HintBar();
                break;
            case Tab.Cinema: CinemaPanels(); break;
            default: TankPanels(); HintBar(); break;
        }
    }

    /// Across the top of every tab: the battle's name and map, the tabs, and what applies to the whole battle.
    void TopBar()
    {
        var bar = new Rect(0, 0, Ui.W, Bar);
        Ui.Fill(bar, Ui.Back, square: true, blocks: true);
        Ui.Fill(new Rect(0, Bar - 1, Ui.W, 1), Ui.Edge, square: true);
        Ui.Block(bar);
        var r = bar.Inset(10, 8);
        bool replay = file.Cinema?.Replay != null;
        Ui.TextBox(r.TakeLeft(280), "battle name", file.Name, v => file.Name = v, replay ? "Name these replay edits" : "Name this battle",
            tip: "Save writes the battle under this name (My Games\\Sprocket\\Battles)");
        Ui.Label(r.TakeLeft(210), $"{Short(map, 22)} · {file.Units.Count} tanks", Ui.Small, Ui.Dim);
        if (replay) Ui.Label(r.TakeLeft(180), "Replay editor", Ui.Heading, Ui.Amber, bold: true);
        else Ui.Tabs(r.TakeLeft(360).Inset(0, -8), new[] { "Tanks", "Mission", "Cinematic" }, (int)tab, i => SwitchTab((Tab)i));
        Ui.Label(r.TakeRight(150), !replay || ReplayBack != null ? $"{Plugin.EditorKey}: back to the battle" : $"{Plugin.EditorKey}: leave the editor",
            Ui.Small, Ui.Dim, Ui.Right);
        Ui.Button(r.TakeRight(110), replay ? "Preview" : "Play", Play, Ui.Look.Primary,
            tip: replay ? "Save, then watch the replay through your cameras (Enter)" : "Save, then play this battle (Enter)");
        Ui.Button(r.TakeRight(84), "Save", Save, tip: "Save this battle (Ctrl+S)");
        Ui.Button(r.TakeRight(84), "Open", LoadSaved, tip: replay ? "Open saved replay edits on this map (Ctrl+L)" : $"Open a battle saved on {map} (Ctrl+L)");
        Ui.Button(r.TakeRight(96), "Top view", ToTopView, Ui.Look.Quiet, tip: "Look straight down on the tanks (T)");
    }

    /// One line along the bottom: what the mouse does now, and the camera.
    void HintBar()
    {
        string hint = tab == Tab.Mission
            ? missionTool == MissionTool.None ? "Click a zone, mine or obstacle to pick it, drag to move it · pick a tool to add one"
                : missionTool == MissionTool.Erase ? "Click a zone, mine or obstacle to remove it · Esc puts the tool down"
                : "Click the ground to place it · Esc puts the tool down"
            : tool switch
            {
                Tool.Path => "Click the ground to add path points · drag a point to move it · Esc or Done finishes",
                Tool.Target => "Click a tank to make it the target · Esc cancels",
                _ => "Click the ground to place a tank (drag to aim it) · click a tank to pick it, drag to move · drag the arrow tip to turn · Q / E turn",
            };
        var strip = new Rect(0, Ui.H - 30, Ui.W, 30);
        Ui.Fill(strip, new Color(0, 0, 0, 0.55f), square: true);
        Ui.Label(strip.Inset(14, 0), hint, Ui.Small, Ui.Ink);
        Ui.Label(strip.Inset(14, 0), "Right drag: look · Middle drag: pan · Wheel: zoom · W A S D, R / F: fly", Ui.Small, Ui.Dim, Ui.Right);
    }

    void TankPanels()
    {
        Tags();
        AddTanksPanel();
        if (selected != null) SelectedTankPanel(selected);
    }

    /// Names over the tanks, and the picked tank's path points numbered with about when it gets there.
    void Tags()
    {
        if (view == null) return;
        void Tag(Vector3 at, string text, bool strong)
        {
            var s = view.WorldToScreenPoint(at);
            if (s.z <= 0) return;
            var p = Ui.ToLogical(new Vector2(s.x, s.y));
            float width = Ui.Width(text, Ui.Small) + 14;
            var r = new Rect(p.x - width / 2, p.y - 11, width, 22);
            Ui.Fill(r, new Color(0, 0, 0, strong ? 0.72f : 0.5f));
            Ui.Label(r, text, Ui.Small, strong ? Ui.Ink : Ui.Dim, Ui.Center);
        }
        foreach (var (unit, root) in markers)
            Tag(root.transform.position + Vector3.up * 4, $"{unit.Id} {System.IO.Path.GetFileNameWithoutExtension(unit.Blueprint)}"
                + (unit.Control == "player" ? " (you)" : "") + (unit.Pick && unit.Team == 0 ? " (player picks)" : ""), unit == selected);
        if (selected == null) return;
        // Its orders start 2 s in (Battle.StartOrders).
        var path = selected.Path;
        var from = Files.Vector(selected.Position);
        float heading = selected.Yaw, when = 2;
        for (int i = 0; i < path.Count; i++)
        {
            var to = Files.Vector(path[i]);
            var takes = Travel.Seconds(selected.Blueprint, from, heading, to);
            when += takes ?? 0;
            Tag(to + Vector3.up * 2.5f, takes == null ? $"{i + 1}" : $"{i + 1}  ~{when:0} s", true);
            var way = to - from; way.y = 0;
            if (way.sqrMagnitude > 0.01f) heading = Travel.Heading(way);
            from = to;
        }
    }

    /// The left panel: which team and design the next tank is, and the battle's own settings.
    void AddTanksPanel()
    {
        var box = Ui.Panel(new Rect(12, Bar + 12, Side, Ui.H - Bar - 12 - 42));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Label(head, "Add tanks", Ui.Heading, bold: true);
        Ui.Label(head, $"{file.Units.Count} placed", Ui.Small, Ui.Dim, Ui.Right);
        bool ffa = file.FreeForAll;
        Ui.Segments(r.TakeTop(Ui.Row), ffa ? new[] { "Blue group", "Red group" } : new[] { "Blue team", "Red team" }, team, t => team = t,
            new[] { Ui.Blue, Ui.Red }, ffa ? "Free for all: everyone fights everyone; the groups only share spawn areas (keys 1 and 2)"
                : "The team the next tank you place joins (keys 1 and 2)");
        var battle = r.TakeBottom(26 + 4 * Ui.Row + 4 * Ui.Gap, Ui.Gap + 4);
        if (allDesigns.Count == 0)
            Ui.Label(r.TakeTop(70), "No designs yet. Save a tank in the game's vehicle designer (My Games\\Sprocket\\Factions), then open the editor again.",
                Ui.Body, Ui.Dim, wrap: true);
        else
        {
            Ui.TextBox(r.TakeTop(Ui.Row), "design search", designSearch, v => { designSearch = v; ShowFaction(); }, "Search designs",
                tip: "Shows designs whose name has this in it");
            var filters = r.TakeTop(Ui.Row).Columns(2);
            var factions = Factions();
            Ui.Dropdown(filters[0], "faction", faction == "All" ? "All factions" : faction, factions.Select(f => f == "All" ? "All factions" : f).ToList(),
                Array.IndexOf(factions, faction), i => { faction = factions[i]; ShowFaction(); }, "Show one faction's designs");
            var eras = EraNames();
            Ui.Dropdown(filters[1], "era", era == "All" ? "All eras" : era, eras.Select(e => e == "All" ? "All eras" : e).ToList(),
                Array.IndexOf(eras, era), i => { era = eras[i]; ShowFaction(); }, "Show designs dated in one era");
            if (designs.Count == 0) Ui.Label(r.TakeTop(44), "No designs match. Clear the search or choose All.", Ui.Body, Ui.Dim, wrap: true);
            Ui.List(r, "designs", designs.Count, 30, (i, row) =>
            {
                int pick = i;
                Ui.Item(row, designs[i].Name, designNotes.TryGetValue(designs[i].Path, out var note) ? note : null, i == design, () => design = pick,
                    "The next tank you place is this design (Tab picks the next one)");
            });
        }
        Ui.Fill(new Rect(battle.x, battle.y - 6, battle.width, 1), Ui.Edge, square: true);
        Ui.Label(battle.TakeTop(26), "Battle", Ui.Body, Ui.Dim, bold: true);
        var modes = new[] { "Team battle", "Free for all" };
        var mode = battle.TakeTop(Ui.Row);
        Ui.Label(mode.TakeLeft(96), "Mode", Ui.Body, Ui.Dim);
        Ui.Dropdown(mode, "mode", modes[ffa ? 1 : 0], modes, ffa ? 1 : 0, i => SetFreeForAll(i == 1),
            "Team battle: blue against red. Free for all: every tank for itself, up to 8 tanks.");
        var time = battle.TakeTop(Ui.Row);
        Ui.Label(time.TakeLeft(96), "Time of day", Ui.Body, Ui.Dim);
        var times = BattleTimeOfDay.Names;
        int now = Math.Max(0, times.ToList().FindIndex(t => string.Equals(t, file.TimeOfDay, StringComparison.OrdinalIgnoreCase)));
        Ui.Dropdown(time, "time of day", times[now], times, now, i => { file.TimeOfDay = times[i]; Say($"Time of day: {times[i]}. Save keeps it."); },
            "Map default keeps the map's own light");
        var fog = battle.TakeTop(Ui.Row);
        Ui.Label(fog.TakeLeft(96), "Fog", Ui.Body, Ui.Dim);
        var fogs = BattleFog.Names;
        int fogNow = Math.Max(0, fogs.ToList().IndexOf(file.Fog));
        Ui.Dropdown(fog, "fog", fogs[fogNow], fogs, fogNow, i => { file.Fog = fogs[i]; Say($"Fog: {fogs[i]}. It shows in the battle; the editor keeps the view clear."); },
            "How far you can see in the battle. None is a clear view.");
        Ui.Button(battle.TakeTop(Ui.Row), "Clear all tanks", ClearAll, Ui.Look.Danger, enabled: file.Units.Count > 0,
            tip: "Remove every tank. Open brings back the last saved battle.");
    }

    void SetFreeForAll(bool on)
    {
        if (file.FreeForAll == on) return;
        file.FreeForAll = on;
        Say(on ? "Free for all: every tank is an enemy, up to 8 tanks. Blue and red only group spawn areas and player positions."
            : "Team battle: tanks on the same team are allies.");
        Rebuild();
    }

    /// The right panel: the picked tank, its design, team, facing, who drives it, what its AI may do and its orders.
    void SelectedTankPanel(BattleUnit chosen)
    {
        const float line = 28;
        bool options = Ui.IsOpen("tank options"), orders = Ui.IsOpen("tank orders");
        float height = 2 * Ui.Pad + 26 + 4 * (Ui.Row + Ui.Gap) + 2 * (line + Ui.Gap) + Ui.Row
            + (options ? 4 * (line + Ui.Gap) : 0) + (orders ? 2 * (Ui.Row + Ui.Gap) + (chosen.Attack != null ? Ui.Row + Ui.Gap : 0) + 40 + Ui.Gap : 0) + Ui.Gap;
        var box = Ui.Panel(new Rect(Ui.W - 12 - Inspector, rightTop, Inspector, Math.Min(height, Ui.H - rightTop - 42)));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(26);
        Ui.Close(head.TakeRight(26, 0), () => Select(null), "Done: deselect it");
        Ui.Label(head, $"{chosen.Id} · {System.IO.Path.GetFileNameWithoutExtension(chosen.Blueprint)}", Ui.Heading, bold: true);
        var design2 = r.TakeTop(Ui.Row).Columns(2);
        Ui.Button(design2[0], "Edit design", () => EditDesign(chosen),
            tip: "Open this tank in the game's vehicle designer on this map. Save there to bring the change back here.");
        bool other = designs.Count > 0 && designs[design].Path != chosen.Blueprint;
        Ui.Button(design2[1], "Use list design", () => { chosen.Blueprint = designs[design].Path; Rebuild(); }, enabled: other,
            tip: other ? $"Make it a {designs[design].Name}" : "Pick another design in the left list first");
        bool ffa = file.FreeForAll;
        var teamRow = r.TakeTop(Ui.Row);
        Ui.Label(teamRow.TakeLeft(78), ffa ? "Group" : "Team", Ui.Body, Ui.Dim);
        Ui.Segments(teamRow, ffa ? new[] { "Blue group", "Red group" } : new[] { "Blue", "Red" }, chosen.Team % 2,
            t => { chosen.Team = t; Rebuild(); }, new[] { Ui.Blue, Ui.Red });
        var facing = r.TakeTop(Ui.Row);
        Ui.Label(facing.TakeLeft(78), "Facing", Ui.Body, Ui.Dim);
        Ui.Button(facing.TakeLeft(52), "-15°", () => Turn(-15), tip: "Q (Shift+Q turns 1°)");
        Ui.Button(facing.TakeRight(52), "+15°", () => Turn(15), tip: "E (Shift+E turns 1°)");
        Ui.NumberBox(facing, "facing", chosen.Yaw, v => { chosen.Yaw = (v % 360 + 360) % 360; Place(chosen); }, 0, 360, "0",
            "Compass heading, 0 to 359: drag the arrow tip on the map to turn it too", "°");
        var driver = r.TakeTop(Ui.Row);
        Ui.Label(driver.TakeLeft(78), "Driver", Ui.Body, Ui.Dim);
        Ui.Segments(driver, new[] { "AI", "You" }, chosen.Control == "player" ? 1 : 0, i => { if ((i == 1) != (chosen.Control == "player")) Drive(); },
            tip: "You: the battle starts with you in this tank (P)");
        if (Ui.Section(r.TakeTop(line), "tank options", "What its AI may do"))
        {
            Ui.Check(r.TakeTop(line), chosen.Reserve, "Reserve", () => { chosen.Reserve = !chosen.Reserve; Rebuild(); },
                "Off the map until a mission rule brings its team's reserves");
            Ui.Check(r.TakeTop(line), chosen.Pick && chosen.Team == 0, "Player picks its design", () => { chosen.Pick = !chosen.Pick; Rebuild(); },
                chosen.Team == 0 ? "At Play the player chooses their own design for this place" : "Only blue (Team 1) tanks can be player choices",
                enabled: chosen.Team == 0);
            var guns = r.TakeTop(line).Columns(2);
            Ui.Check(guns[0], !chosen.NoTurret, "Turret turns", () => chosen.NoTurret = !chosen.NoTurret, "Off: its turret stays where it points");
            Ui.Check(guns[1], !chosen.NoFire, "Shoots", () => chosen.NoFire = !chosen.NoFire, "Off: it never fires");
            Ui.Check(r.TakeTop(line), chosen.ForceStopped, "Hold position", () => chosen.ForceStopped = !chosen.ForceStopped,
                "No AI movement; it still aims and fires. A move or attack command releases it.");
        }
        if (Ui.Section(r.TakeTop(line), "tank orders", "Orders"))
        {
            var path = r.TakeTop(Ui.Row);
            Ui.Label(path.TakeLeft(96), chosen.Path.Count == 0 ? "No path" : $"Path: {chosen.Path.Count}", Ui.Body, Ui.Dim);
            var pathButtons = path.Columns(3, 4);
            Ui.Button(pathButtons[0], tool == Tool.Path ? "Done" : "Add points", StartPath, on: tool == Tool.Path,
                tip: "Then click the ground to add points; drag a point to move it");
            Ui.Button(pathButtons[1], "Undo", () => { chosen.RemoveLastPoint(); DrawLines(); }, enabled: chosen.Path.Count > 0, tip: "Remove the last point");
            Ui.Button(pathButtons[2], "Clear", () => { chosen.ClearPath(); DrawLines(); }, Ui.Look.Danger, enabled: chosen.Path.Count > 0);
            var target = r.TakeTop(Ui.Row);
            Ui.Label(target.TakeLeft(96), chosen.Attack?.Target is { } id ? $"Target: {id}" : "No target", Ui.Body, Ui.Dim);
            var targetButtons = target.Columns(2, 4);
            Ui.Button(targetButtons[0], tool == Tool.Target ? "Cancel" : "Pick target", StartTarget, on: tool == Tool.Target,
                tip: "Then click a tank of the other team: it goes for it once its path is done");
            Ui.Button(targetButtons[1], "Clear", () => { chosen.SetTarget(null); DrawLines(); }, Ui.Look.Danger, enabled: chosen.Attack != null);
            if (chosen.Attack is { } attack)
                Ui.Segments(r.TakeTop(Ui.Row), new[] { "Stops to fire", "Fires moving" }, attack.Engage == "fireOnTheMove" ? 1 : 0,
                    i => attack.Engage = i == 1 ? "fireOnTheMove" : "stopToFire", tip: "How it attacks its target");
            Ui.Label(r.TakeTop(40), chosen.ForceStopped ? "Held in place until a move or attack command."
                : chosen.Path.Count == 0 ? chosen.Attack == null ? "No path: it holds its ground and fires at enemies." : "No path: it goes for its target."
                : chosen.Attack == null ? "It drives its path, then fights whatever it meets." : "It drives its path, then goes for its target.",
                Ui.Small, Ui.Dim, wrap: true);
        }
        Ui.Button(r.TakeBottom(Ui.Row), "Remove tank", Remove, Ui.Look.Danger, tip: "Delete or Backspace");
    }

    /// The battles saved on this map, newest first, over everything else until one is picked or it's closed.
    void SavedPanel()
    {
        var list = savedList!;
        Ui.Shade();
        float height = Math.Min(Ui.H - 160, 560);
        var box = Ui.Panel(new Rect((Ui.W - 640) / 2f, (Ui.H - height) / 2f, 640, height));
        var r = box.Inset(Ui.Pad);
        var head = r.TakeTop(28);
        Ui.Close(head.TakeRight(28, 0), () => savedList = null, "Close (Esc)");
        Ui.Label(head, file.Cinema?.Replay != null ? $"Saved replay edits on {map}" : $"Battles saved on {map}", Ui.Heading, bold: true);
        r.TakeTop(4);
        Ui.List(r, "saved battles", list.Count, 34, (i, row) =>
        {
            var (b, when) = list[i];
            int rules = b.Mission?.Rules.Count ?? 0;
            string lineup = b.FreeForAll ? $"FFA, {b.Units.Count} tanks" : $"{b.Units.Count(u => u.Team == 0)} vs {b.Units.Count(u => u.Team == 1)}";
            string extra = (rules > 0 ? $" · {rules} rules" : "") + (b.Cinema?.Cameras.Count > 0 ? " · cinematic" : "");
            Ui.Item(row, b.Name, $"{lineup}{extra} · {when}", false, () => LoadBattle(b), "Open it (what's placed now is replaced)");
        });
    }
}
