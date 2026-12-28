using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Host.Render;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;
using ReducedArt = KatamariReroll.Host.Render.ReducedArt;
using RenderHost = KatamariReroll.Host.Render.NativeRenderHost;

namespace KatamariReroll.Host;

/// Quick menu on the Home Planet and Earth (Chef's choice; off in Original
/// REROLL, Settings → Play). Select/Back opens a list of every place the
/// current save has opened, nested by REROLL's own groups. Its names say what
/// you do there, in all six languages (HomeName and the rest below):
///
///   Home Planet ▸ its six spots (Presents, View Constellations, Collection,
///                 Sound, Save and Load, Controls)
///   Make a Star ▸ Make a Star 1-9, Make the Moon              (Earth's mission spots)
///   Make a Constellation ▸ Make Cancer ... Make the North Star (Earth's mission spots)
///   Eternal ▸ Eternal 1-3 (Make a Star 4, 8 and the Moon in Eternal)
///   Moon Memorial                                    (Earth's X)
///   Ending                                           (Earth's ending spot)
///
/// Browsing moves the Prince: highlighting a row turns the planet under him
/// so he walks (or, on Earth, swims) quickly to that spot, and REROLL's own
/// triggers pick it up (its title, light and icon). Entering a group on the
/// other planet flies him there first by REROLL's own L1/R1 route. Confirm is
/// REROLL's own confirm at that spot (OujiStarCharacter.Update,
/// EarchRotator.StartSelectScene, Earth's X for the Moon), so unlock state,
/// the King's talk, saves and results stay REROLL's; Eternal rows open
/// REROLL's Eternal/Normal question on Eternal.
///
/// Unlocks come from the live scene, never a table: Earth lists the mission
/// colliders EarchRotator.Start enabled (REROLL's own unlock rule), Eternal
/// what GlobalManager.IsEternal allows, the Moon Memorial REROLL's X rule
/// (Make the Moon cleared) and the ending spot only when it is shown.
///
/// Select/Back is free on both planets: REROLL reads it only on the pause and
/// options screens. The Space Mushroom (VS) has no menu.
public static class PlanetQuickMenu
{
    // ---- state read by REROLL's hooks ----

    /// REROLL's planet input is held: the menu is open, or a button that
    /// closed it is still down, or it is carrying the Prince to a place.
    public static bool Blocking => open || holdUntilRelease || OpeningThisFrame();

    // OujiStarCharacter can update before StartsMover. Reserve the opening
    // edge so a simultaneous confirm or Start cannot open the spot or Quit.
    // A click on the Menu prompt is itself a confirm to REROLL.
    static bool OpeningThisFrame()
    {
        if (lastTick == U.Time.frameCount || !Enabled || Setup.SettingsOverlay.IsOpen) return false;
        var input = SingletonMonoBehaviour<InputController>.Instance;
        if (input == null || !(hintClicked || input.Pad().IsDown(KeyMap.Back))) return false;
        var mover = U.Object.FindObjectOfType<StartsMover>();
        return mover != null && mover.isActiveAndEnabled && Ready(mover);
    }

    /// The Prince is being carried to a spot (walk/swim animation).
    public static bool Walking { get; private set; }

    public static bool HasEarthAction => (pendingEarth != null || pendingMoon) && U.Time.frameCount <= pendingUntil;

    /// OujiStarCharacter.Update: true once, when the menu confirmed this spot.
    public static bool TakeConfirm(OujiStarRotator.OBJECT_TYPE type)
    {
        if (pendingHome == null || U.Time.frameCount > pendingUntil) { pendingHome = null; return false; }
        bool match = pendingHome == type;
        pendingHome = null;
        return match;
    }

    /// EarchRotator: true once, when the menu confirmed this spot.
    public static bool TakeConfirm(EarchObject spot)
    {
        if (pendingEarth == null) return false;
        bool match = pendingEarth == spot && U.Time.frameCount <= pendingUntil;
        pendingEarth = null;
        if (!match) pendingEternal = false;
        return match;
    }

    public static bool TakeMoon()
    {
        bool moon = pendingMoon && U.Time.frameCount <= pendingUntil;
        pendingMoon = false;
        return moon;
    }

    /// StartsMover: travel to a planet by REROLL's own L1/R1 route (UpdateStarKind):
    /// L1 when it is the next planet, R1 otherwise, at normal speed.
    static void Travel(StartsMover mover, StartsMover.STAR_KIND kind)
    {
        var here = mover.PortStarKind;
        if (kind == here || !mover.PortCanTravel) return;
        var next = here + 1 >= StartsMover.STAR_KIND.MAX ? StartsMover.STAR_KIND.EARCH : here + 1;
        mover.PortSetSpeed(fastest: false, rate: 1f);
        mover.PortSetRoute(next == kind ? KeyMap.L1 : KeyMap.R1, here, kind);
        mover.PortUpdatePlayList();
    }

    /// The Earth's mission spots that EarchRotator.Start opens (enables their
    /// colliders), by its rule over Awake's table: each row's missions are listed,
    /// and its openings too once one of them is cleared; the first row with none
    /// cleared ends the walk. The ending spot joins when it is showing.
    static List<EarchObject> EarthSpots(EarchRotator earth)
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var opened = new HashSet<int>();
        foreach (var (terms, opening) in earth.PortMissionTable())
        {
            foreach (var mission in terms) opened.Add((int)mission);
            if (!terms.Any(mission => work.siMission[(int)mission].u16ClearCount > 0)) break;
            foreach (var mission in opening) opened.Add((int)mission);
        }
        var spots = new List<EarchObject>();
        foreach (var go in earth.PortMissionSpots)
        {
            var spot = go == null ? null : go.GetComponent<EarchObject>();
            if (spot != null && opened.Contains((int)spot.missionNo)) spots.Add(spot);
        }
        var ending = earth.PortEndingSpot;
        if (ending != null && ending.activeSelf && ending.GetComponentInChildren<EarchObject>() is EarchObject endingSpot) spots.Add(endingSpot);
        return spots;
    }

    /// EarchRotator.Update while the menu is open: the swim and idle drift stay
    /// still and the Prince swims while carried. A confirm runs REROLL's own
    /// confirm at the spot (StartSelectScene), or its X to the Moon.
    public static void HoldEarth(EarchRotator earth)
    {
        earth.PortStill();
        if (Walking != earth.PortWalking)
        {
            earth.PortWalking = Walking;
            earth.PortPrince.speed = Walking ? 0.7f : 0.1f;
        }
        if (!earth.PortCanSelect) return;
        if (TakeMoon() && SingletonMonoBehaviour<GlobalWork>.Instance.siMission[10].u16ClearCount >= 1)
        {
            // As Update's X: leave the spot, clear the prompts and play the trip to the Moon.
            earth.TriggerExit(null);
            earth.PortUi.Clear();
            earth.PortMoonAnimator.SetRot(earth.PortCharacter.rotation.eulerAngles.y);
            earth.PortMoonAnimator.gameObject.SetActive(true);
            earth.PortPrince.gameObject.SetActive(false);
            earth.PortGoMoon();
        }
        else if (TakeConfirm(earth.PortSelected) && earth.PortSelected != null)
        {
            earth.PortCanSelectMission = false;
            earth.StartCoroutine(earth.PortSelectScene());
        }
    }

    /// OujiStarRotator.Update while the menu is open: the stick walk and idle
    /// stroll stay still; the Prince walks while carried and stands on arrival.
    public static void HoldOujiStar(OujiStarRotator planet)
    {
        planet.PortStill();
        if (Walking == planet.PortWalking) return;
        planet.PortWalking = Walking;
        planet.PortPrince.Play(Walking ? "walk" : "stop1");
        planet.PortPrince.speed = 1f;
    }

    /// EarchRotator.StartSelectScene: the Eternal question starts on Eternal.
    public static bool TakeEternal()
    {
        bool eternal = pendingEternal;
        pendingEternal = false;
        return eternal;
    }

    static bool open, holdUntilRelease;
    static OujiStarRotator.OBJECT_TYPE? pendingHome;
    static EarchObject pendingEarth;
    static bool pendingMoon, pendingEternal;
    static int pendingUntil;

    // ---- menu model ----

    sealed class Item
    {
        public string Label;
        public StartsMover.STAR_KIND Planet;
        public OujiStarObject Home;
        public EarchObject Earth;
        public bool Moon, Eternal;
        public List<Item> Children;
        public bool IsGroup => Children != null;
    }

    static List<Item> top;
    static List<Item> rows;
    static Item group;
    static int cursor, topCursor;
    static Item confirmed;
    static Vector2 shape;
    static int arrivedFrames, repeatFrames, holdKey;

    static bool Enabled => Platform.GameSettings.PlanetMenu;

    static int Language(GlobalWork work) => (int)work.language is var l && l >= 0 && l < 6 ? l : 1;

    static string Text(GlobalWork work, string id) => work.localKingText.GetLocaliseText(id, (int)work.language)?.Replace("\n", " ").Replace("  ", " ").Trim() ?? id;

    /// StartsMover.Update, every frame on the planets.
    public static void Tick(StartsMover mover)
    {
        SaveFlow.PlanetTick(mover);
        if (!Enabled) return;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var input = SingletonMonoBehaviour<InputController>.Instance;
        if (work == null || input == null || mover == null) return;
        var pad = input.Pad();
        lastTick = U.Time.frameCount;
        Watch();
        Slide(mover);
        int state = PadPrompts.StateThisFrame(0, input.Language);
        bool promptsChanged = iconType != pad.IconType || promptState != state || keysDrawn != MacKeycaps.Drawn;
        iconType = pad.IconType;
        promptState = state;
        // The window took another shape: REROLL's own prompts have moved, and so do these.
        var before = shape;
        if (Engine.GetMainLoop() is SceneTree tree) shape = tree.Root.GetVisibleRect().Size;
        bool reshaped = shape != before;
        if (keysDrawn != MacKeycaps.Drawn) { keysDrawn = MacKeycaps.Drawn; cropped.Clear(); }
        if (holdUntilRelease && !open)
        {
            if (!pad.IsPush(KeyMap.A) && !pad.IsPush(KeyMap.B) && !pad.IsPush(KeyMap.Back) && !input.IsSelectDown() && !input.IsChancelDown()) holdUntilRelease = false;
        }
        if (!open)
        {
            bool ready = !holdUntilRelease && !Setup.SettingsOverlay.IsOpen && Ready(mover);
            if (ready && (pad.IsDown(KeyMap.Back) || hintClicked)) Open(mover, work);
            hintClicked = false;
            if (promptsChanged || reshaped) Hint(false, work);
            Hint(ready && !open, work);
            return;
        }
        if (!GodotObject.IsInstanceValid(layer)) { Close(); return; }
        if (pad.IsDown(KeyMap.Back)) { Sound(SoundData.eClipGroup.CommonBank, 0, 1f); Close(); return; }
        // The travel animation finishes without another navigation event.
        if (planetTitle != PlanetTitle(mover) && mover.PortCanTravel)
        {
            Arrive(mover);
        }
        if (reshaped) { layer.QueueFree(); Show(work); }
        else if (promptsChanged) RenderFooter(work);
        // On the way there Cancel takes the choice back; a row clicked meanwhile is not to be chosen after it.
        if (confirmed != null) clicked = -1;
        if (confirmed != null && input.IsChancelDown())
        {
            Sound(SoundData.eClipGroup.CommonBank, 0, 1f);
            confirmed = null; arrivedFrames = 0; Render(work);
            return;
        }
        if (confirmed != null) { Carry(mover, confirmed, finishing: true); return; }

        // Navigation: d-pad / left stick (with repeat), confirm, cancel, Back closes.
        int move = 0, key = HeldWay(pad);
        if (key != 0)
        {
            if (key != holdKey) { move = key; repeatFrames = 18; }
            else if (--repeatFrames <= 0) { move = key; repeatFrames = 5; }
        }
        holdKey = key;
        if (move != 0 && rows.Count > 0)
        {
            cursor = (cursor + move + rows.Count) % rows.Count;
            arrivedFrames = 0;
            Sound(SoundData.eClipGroup.CommonBank, 2, 2f);
            Render(work);
        }
        bool right = pad.IsDown(KeyMap.Right) || pad.IsDown(KeyMap.StickLeftRight);
        bool left = pad.IsDown(KeyMap.Left) || pad.IsDown(KeyMap.StickLeftLeft);
        bool click = clicked >= 0 && clicked < rows.Count;
        if (click) { cursor = clicked; arrivedFrames = 0; Render(work); }
        clicked = -1;
        if (click || input.IsSelectDown(0, isMouse: false) || (right && rows.Count > 0 && rows[cursor].IsGroup))
        {
            var item = rows[cursor];
            Sound(SoundData.eClipGroup.CommonBank, 1, 2f);
            if (item.IsGroup) { topCursor = cursor; group = item; rows = item.Children; cursor = 0; arrivedFrames = 0; Render(work); }
            else { confirmed = item; Render(work); }
            return;
        }
        if (input.IsChancelDown() || (left && group != null))
        {
            Sound(SoundData.eClipGroup.CommonBank, 0, 1f);
            if (group == null) { Close(); return; }
            group = null; rows = top; cursor = topCursor; arrivedFrames = 0; Render(work);
            return;
        }
        if (rows.Count > 0) Carry(mover, rows[cursor], finishing: false);
        else Walking = false;
    }

    /// The window took another shape under a stopped game, which doesn't tick (UnityHost.WindowChanged).
    internal static void Still()
    {
        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root.GetVisibleRect().Size is var size && size == shape) return;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (open && GodotObject.IsInstanceValid(layer)) { shape = size; layer.QueueFree(); Show(work); }
        else if (GodotObject.IsInstanceValid(hintLayer)) { shape = size; Hint(false, work); Hint(true, work); }
    }

    /// The second press of a double click whose first one chose a row: a page that opened at once is not to act on it.
    internal static bool Took(InputEventMouseButton press) =>
        press is { DoubleClick: true, ButtonIndex: MouseButton.Left } && Time.GetTicksMsec() - clickedAt < 1000;
    static ulong clickedAt;

    static int HeldWay(InputPadBase pad) =>
        pad.IsPush(KeyMap.Up) || pad.IsPush(KeyMap.StickLeftUp) ? -1 : pad.IsPush(KeyMap.Down) || pad.IsPush(KeyMap.StickLeftDown) ? 1 : 0;

    static bool Ready(StartsMover mover)
    {
        if (!mover.PortCanTravel || U.Time.timeScale == 0f) return false;
        return mover.PortStarKind switch
        {
            StartsMover.STAR_KIND.OUJI_STAR => mover.PortOujiStar.PortMenuReady,
            StartsMover.STAR_KIND.EARCH => mover.PortEarth.isActiveAndEnabled && mover.PortEarth.PortCanSelect,
            _ => false,
        };
    }

    // ---- carrying the Prince ----

    /// Takes the Prince toward the item's spot. With finishing, hands the
    /// item to REROLL once he is there (or, for the Moon, once on Earth).
    static void Carry(StartsMover mover, Item item, bool finishing)
    {
        Item target = item.IsGroup ? null : item;
        var planet = item.IsGroup ? item.Children.FirstOrDefault()?.Planet ?? mover.PortStarKind : item.Planet;
        if (planet != mover.PortStarKind)
        {
            Walking = false;
            if (mover.PortCanTravel) Travel(mover, planet);
            return;
        }
        if (!mover.PortCanTravel) { Walking = false; return; }
        if (target == null || target.Moon) { Walking = false; if (finishing && target != null && mover.PortEarth.PortCanSelect) Dispatch(target); return; }

        U.Transform sphere, prince, spot;
        bool selected;
        if (planet == StartsMover.STAR_KIND.EARCH)
        {
            var earth = mover.PortEarth;
            if (!earth.isActiveAndEnabled) { Walking = false; return; }
            sphere = earth.PortSphere; prince = earth.PortCharacter; spot = target.Earth.transform;
            selected = earth.PortSelected == target.Earth;
        }
        else
        {
            var rotator = mover.PortOujiStarRotator;
            if (!rotator.isActiveAndEnabled || !mover.PortOujiStar.PortMenuReady) { Walking = false; return; }
            sphere = rotator.PortSphere; prince = rotator.PortCharacter; spot = target.Home.transform;
            selected = mover.PortOujiStar.GetSelectedObjectType() == target.Home.type;
        }
        U.Vector3 center = sphere.position;
        U.Vector3 point = Center(spot);
        U.Vector3 from = point - center, to = prince.position - center;
        float angle = U.Vector3.Angle(from, to);
        // Stop at the spot's centre, or a little after REROLL has picked the
        // spot up. On the Home Planet the centre is inside the thing itself:
        // he stops in front of it, as with the stick.
        if (selected) arrivedFrames++; else arrivedFrames = 0;
        float step = Math.Max(120f, angle * 7f) * U.Time.deltaTime;
        bool wall = planet == StartsMover.STAR_KIND.OUJI_STAR && Wall(prince, from, to, ref step);
        bool there = angle < 0.5f || arrivedFrames > 8 || wall && selected;
        if (!wall) wallFrames = 0;
        // REROLL looks for spots every other frame: give it a moment. A wall where it sees none is another thing's, on the
        // way, or a side on which the spot begins only inside it (the tree's far side): he goes on until it is picked up.
        else if (!there && angle < 45f && ++wallFrames <= 6) { Walking = true; return; }
        if (!there)
        {
            if (wall) step = Math.Max(120f, angle * 7f) * U.Time.deltaTime;
            var delta = angle <= step ? U.Quaternion.FromToRotation(from, to) : U.Quaternion.AngleAxis(step, U.Vector3.Cross(from, to).normalized);
            sphere.rotation = delta * sphere.rotation;
            Face(mover, prince, from, to);
        }
        Walking = !there;
        if (finishing && there && selected) Dispatch(target);
        else if (finishing && there && ++unselectedFrames > 60)
        {
            // REROLL never picked the spot up: leave the Prince there.
            U.Debug.Log($"[planet-menu] {target.Label}: arrived but not selected");
            Close();
        }
        if (!there) unselectedFrames = 0;
    }

    static int unselectedFrames, wallFrames;

    /// Something solid is right in front of the Prince, by the ball that OujiStarRotator.LateUpdate sends ahead of him.
    /// Until then the step ends in front of it.
    static bool Wall(U.Transform prince, U.Vector3 from, U.Vector3 to, ref float step)
    {
        const float feet = 0.1f, back = 0.1f, gap = 0.03f;
        var up = to.normalized;
        var ahead = U.Vector3.ProjectOnPlane(from, up).normalized;
        var start = prince.position - up * feet - ahead * back;
        float reach = to.magnitude - feet;
        U.Physics.SyncTransforms(); // the planet has turned since the last physics step
        if (!U.Physics.CapsuleCast(start, start, 0.05f, ahead, out var hit, back + gap + step * U.Mathf.Deg2Rad * reach,
            U.Physics.DefaultRaycastLayers, U.QueryTriggerInteraction.Ignore)) return false;
        float free = (hit.distance - back - gap) / reach * U.Mathf.Rad2Deg;
        if (free < 0.5f) return true;
        step = Math.Min(step, free);
        return false;
    }

    static U.Vector3 Center(U.Transform spot)
    {
        var collider = spot.GetComponent<U.Collider>();
        if (collider != null && collider.bounds.extents.sqrMagnitude > 0f) return collider.bounds.center;
        return spot.position;
    }

    static readonly FieldInfo earthDrift = typeof(EarchRotator).GetField("_beforeInput", BindingFlags.Instance | BindingFlags.NonPublic),
        homeDrift = typeof(OujiStarRotator).GetField("_beforeInput", BindingFlags.Instance | BindingFlags.NonPublic);

    /// Turns the Prince toward the spot he is heading for, as REROLL's stick
    /// walk does (a turn about his local up), and leaves its last direction to
    /// match, so the idle drift goes on the way he faces. from and to: the
    /// spot and the Prince from the planet's centre.
    static void Face(StartsMover mover, U.Transform prince, U.Vector3 from, U.Vector3 to)
    {
        var parent = prince.parent;
        if (parent == null) return;
        // Along the ground only: a spot's height would turn him aside near it.
        U.Vector3 local = parent.InverseTransformDirection(U.Vector3.ProjectOnPlane(from, to));
        local.y = 0f;
        if (local.sqrMagnitude < 1e-8f) return;
        local = local.normalized;
        bool earth = mover.PortStarKind == StartsMover.STAR_KIND.EARCH;
        // REROLL's swim points him the way the globe turns under him, and his model there is turned half round.
        if (earth) local = -local;
        prince.localRotation = U.Quaternion.LookRotation(local);
        // The stick that gives this facing: right is his +X on Earth and his -X on the Home Planet.
        if (earth) earthDrift?.SetValue(mover.PortEarth, new U.Vector2(local.x, local.z));
        else homeDrift?.SetValue(mover.PortOujiStarRotator, new U.Vector2(-local.x, local.z));
    }

    /// Hands the confirmed item to REROLL's own confirm and closes the menu.
    static void Dispatch(Item item)
    {
        pendingUntil = U.Time.frameCount + 10;
        if (item.Moon) pendingMoon = true;
        else if (item.Earth != null) { pendingEarth = item.Earth; pendingEternal = item.Eternal; }
        else if (item.Home != null) pendingHome = item.Home.type;
        U.Debug.Log($"[planet-menu] confirm {item.Label}");
        Close();
    }

    // ---- building the lists from the live scene ----

    static void Open(StartsMover mover, GlobalWork work)
    {
        top = Build(mover, work);
        if (top.Count == 0) return;
        pendingHome = null; pendingEarth = null; pendingMoon = false; pendingEternal = false;
        rows = top; group = null; confirmed = null; arrivedFrames = 0; unselectedFrames = 0;
        // A direction still held from the walk moves nothing here until it is pressed again.
        holdKey = HeldWay(SingletonMonoBehaviour<InputController>.Instance.Pad());
        repeatFrames = int.MaxValue;
        // Start on the group for the planet the Prince is on.
        cursor = Math.Max(0, top.FindIndex(i => i.IsGroup && i.Children[0].Planet == mover.PortStarKind));
        topCursor = cursor;
        open = true;
        Arrive(mover);
        holdUntilRelease = true;
        Sound(SoundData.eClipGroup.SELECT, 11, 1f);
        Show(work);
        U.Debug.Log($"[planet-menu] open on {mover.PortStarKind}: {string.Join(", ", top.Select(i => i.Label + (i.IsGroup ? $"({i.Children.Count})" : "")))}");
    }

    // The rotators only change animation on a Walking transition. Entering
    // the menu or landing on a group can inherit a previous walk or swim.
    static void Arrive(StartsMover mover)
    {
        planetTitle = PlanetTitle(mover);
        if (mover.PortStarKind == StartsMover.STAR_KIND.OUJI_STAR)
            mover.PortOujiStarRotator.StopWalk();
        else if (mover.PortEarth.PortCharacter.GetComponentInChildren<U.Animator>() is { } swimmer)
            swimmer.speed = 0.1f; // EarchRotator's stationary peter_pan speed
    }

    static void Close()
    {
        open = false;
        Walking = false;
        confirmed = null;
        rows = top = null;
        group = null;
        holdUntilRelease = true;
        if (GodotObject.IsInstanceValid(layer)) layer.QueueFree();
        layer = null;
    }

    static readonly OujiStarRotator.OBJECT_TYPE[] HomeOrder =
    {
        OujiStarRotator.OBJECT_TYPE.PRESENT, OujiStarRotator.OBJECT_TYPE.STAR, OujiStarRotator.OBJECT_TYPE.TREE,
        OujiStarRotator.OBJECT_TYPE.SOUND, OujiStarRotator.OBJECT_TYPE.HOME, OujiStarRotator.OBJECT_TYPE.BIRD,
    };

    // The menu's own names, in Work's language order (Japanese, English, French,
    // German, Italian, Spanish). REROLL's titles for these places are capitals,
    // and "Star" or "DATA" in a list doesn't say what you do there.
    // The words are REROLL's: its missions are "Make a Star 1".
    static readonly string[]
        HomeName = { "王子星", "Home Planet", "Planète d'origine", "Heimatplanet", "Il tuo pianeta", "Planeta natal" },
        PresentsName = { "プレゼント", "Presents", "Cadeaux", "Geschenke", "Regali", "Regalos" },
        SkyName = { "星空を見る", "View Constellations", "Voir les constellations", "Sternbilder ansehen", "Vedi costellazioni", "Ver constelaciones" },
        CollectionName = { "素敵コレクション", "Collection", "Collection", "Sammlung", "Collezione", "Colección" },
        SoundName = { "サウンド", "Sound", "Son", "Ton", "Audio", "Sonido" },
        SaveName = { "セーブとロード", "Save and Load", "Sauvegarder et charger", "Speichern und laden", "Salva e carica", "Guardar y cargar" },
        ControlsName = { "操作設定", "Controls", "Commandes", "Steuerung", "Comandi", "Controles" },
        StarName = { "星をつくる", "Make a Star", "Faire une étoile", "Erschaffe einen Stern", "Crea una stella", "Crea una estrella" },
        ConstellationName = { "星座をつくる", "Make a Constellation", "Faire une constellation", "Erschaffe ein Sternbild", "Crea una costellazione", "Crea una constelación" },
        MoonName = { "月へ", "Moon Memorial", "Mémorial de la Lune", "Mond-Denkmal", "Memoriale della Luna", "Monumento a la Luna" },
        EndingName = { "エンディング", "Ending", "Fin", "Abspann", "Finale", "Final" };

    static string HomeLabel(GlobalWork work, OujiStarRotator.OBJECT_TYPE type) => type switch
    {
        OujiStarRotator.OBJECT_TYPE.PRESENT => PresentsName[Language(work)],
        OujiStarRotator.OBJECT_TYPE.STAR => SkyName[Language(work)],
        OujiStarRotator.OBJECT_TYPE.TREE => CollectionName[Language(work)],
        OujiStarRotator.OBJECT_TYPE.SOUND => SoundName[Language(work)],
        OujiStarRotator.OBJECT_TYPE.HOME => SaveName[Language(work)],
        OujiStarRotator.OBJECT_TYPE.BIRD => ControlsName[Language(work)],
        _ => type.ToString(),
    };

    static int TextOrder(EarchObject spot) => int.TryParse(new string((spot.textID ?? "").Where(char.IsDigit).ToArray()), out int n) ? n : 999;

    static List<Item> Build(StartsMover mover, GlobalWork work)
    {
        var list = new List<Item>();
        var home = new Item { Label = HomeName[Language(work)], Children = new() };
        var homeSpots = mover.PortOujiStarRotator.PortSphere.GetComponentsInChildren<OujiStarObject>(true);
        foreach (var type in HomeOrder)
            if (homeSpots.FirstOrDefault(s => s.type == type) is { } spot)
                home.Children.Add(new Item { Label = HomeLabel(work, type), Planet = StartsMover.STAR_KIND.OUJI_STAR, Home = spot });

        var spots = EarthSpots(mover.PortEarth);
        Item Earth(EarchObject spot, string label = null, bool eternal = false) =>
            new() { Label = label ?? Text(work, spot.textID), Planet = StartsMover.STAR_KIND.EARCH, Earth = spot, Eternal = eternal };
        var stars = new Item { Label = StarName[Language(work)], Children = spots
            .Where(s => s.missionNo >= GAMEINFO_MIS.GAMEINFO_MIS_01 && s.missionNo <= GAMEINFO_MIS.GAMEINFO_MIS_10)
            .OrderBy(TextOrder).Select(s => Earth(s)).ToList() };
        var constellations = new Item { Label = ConstellationName[Language(work)], Children = spots
            .Where(s => s.missionNo >= GAMEINFO_MIS.GAMEINFO_MIS_11 && s.missionNo <= GAMEINFO_MIS.GAMEINFO_MIS_21)
            .OrderBy(TextOrder).Select(s => Earth(s)).ToList() };
        // Eternal 1-3: Make a Star 4, Make a Star 8 and Make the Moon in Eternal (EarchRotator.StartSelectScene).
        var eternals = new Item { Label = Text(work, "UI_ERT_003"), Children = new() };
        foreach (var (mission, id) in new[] { (GAMEINFO_MIS.GAMEINFO_MIS_03, "UI_ERT_030"), (GAMEINFO_MIS.GAMEINFO_MIS_08, "UI_ERT_031"), (GAMEINFO_MIS.GAMEINFO_MIS_10, "UI_ERT_032") })
            if (GlobalManager.IsEternal(work, mission) && spots.FirstOrDefault(s => s.missionNo == mission) is { } spot)
                eternals.Children.Add(Earth(spot, Text(work, id), eternal: true));

        foreach (var g in new[] { home, stars, constellations, eternals })
            if (g.Children.Count > 0) list.Add(g);
        if (work.siMission[10].u16ClearCount >= 1)
            list.Add(new Item { Label = MoonName[Language(work)], Planet = StartsMover.STAR_KIND.EARCH, Moon = true });
        if (spots.FirstOrDefault(s => s.missionNo == GAMEINFO_MIS.GAMEINFO_MIS_ENDING) is { } ending)
            list.Add(Earth(ending, EndingName[Language(work)]));
        return list;
    }

    // ---- drawing (a Godot layer over the game) ----

    static CanvasLayer layer;
    static VBoxContainer rowBox;
    static float rowWidth;
    static Label title, kicker;
    static GridContainer footer;
    static float footerRoom;
    static IconType iconType;
    static int keysDrawn, promptState;
    static CanvasLayer hintLayer;
    static bool hintClicked;

    // The look: the Home Planet's blue and green bands inside a white edge, REROLL's hub font in
    // white, and the chosen row in dark ink on a solid white pill. The first
    // look, a translucent black box, was lost against the black sky.
    static readonly Color Chosen = new(0.03f, 0.31f, 0.33f), Unchosen = Colors.White, Heading = Colors.White,
        Place = new(0.80f, 0.95f, 0.94f), Pill = Colors.White, Going = new(1f, 0.86f, 0.3f), Edge = new(1f, 1f, 1f, 0.94f);
    /// Dark enough for white text on every band; heights in 720-line pixels.
    static readonly (Color Color, float Height)[] Bands =
    {
        (Color.Color8(12, 104, 112), 30), (Color.Color8(10, 112, 72), 26), (Color.Color8(14, 88, 120), 32), (Color.Color8(12, 104, 112), 22),
        (Color.Color8(8, 116, 66), 29), (Color.Color8(12, 96, 116), 31), (Color.Color8(10, 108, 86), 20), (Color.Color8(14, 92, 118), 28),
    };
    /// Where a row's name starts on its pill, in 720-line pixels: well inside the title above it.
    const float Indent = 28;
    /// How far the rest of the screen steps back while the menu is open.
    const float Dimmed = 0.27f;
    /// The closed menu's prompt, the same grey-white as before.
    static readonly Color HintColor = new(0.86f, 0.86f, 0.86f);
    static CanvasLayer dimLayer;
    static ColorRect dim;
    static Godot.Font font;

    /// REROLL's hub font (the planet title, UICommon._text_title).
    static Godot.Font GameFont()
    {
        if (font != null && GodotObject.IsInstanceValid(font)) return font;
        var common = U.Object.FindObjectOfType<UICommon>();
        var text = typeof(UICommon).GetField("_text_title", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(common) as U.UI.Text;
        return font = text?.font?.godotFont;
    }

    static StyleBoxFlat Box(Color bg, float radius, float padX, float padY)
    {
        var box = new StyleBoxFlat { BgColor = bg, AntiAliasing = true };
        box.SetCornerRadiusAll((int)radius);
        box.ContentMarginLeft = box.ContentMarginRight = padX;
        box.ContentMarginTop = box.ContentMarginBottom = padY;
        return box;
    }

    /// The bands, cut to the panel's rounded shape, then its white edge (which
    /// also covers the cut's steps).
    static void DrawBands(PanelContainer panel, float radius, float s)
    {
        var size = panel.Size;
        // What a rounded corner takes off each side at a height.
        float Inset(float y)
        {
            float d = Math.Max(radius - y, y - (size.Y - radius));
            return d <= 0f ? 0f : radius - MathF.Sqrt(Math.Max(0f, radius * radius - d * d));
        }
        float top = 0f;
        for (int band = 0; top < size.Y; band++)
        {
            var (color, height) = Bands[band % Bands.Length];
            float bottom = Math.Min(size.Y, top + height * s);
            // Straight stretches need one piece, the corners one a pixel.
            for (float y = top; y < bottom;)
            {
                bool corner = y < radius || y >= size.Y - radius;
                float next = Math.Min(bottom, corner ? y + 1f : Math.Max(y + 1f, size.Y - radius));
                float inset = corner ? Math.Max(Inset(y), Inset(next)) : 0f;
                panel.DrawRect(new Rect2(inset, y, size.X - 2f * inset, next - y), color);
                y = next;
            }
            top = bottom;
        }
        var edge = new StyleBoxFlat { DrawCenter = false, BorderColor = Edge, AntiAliasing = true };
        edge.SetCornerRadiusAll((int)radius);
        edge.SetBorderWidthAll(Math.Max(2, (int)MathF.Round(2.5f * s)));
        panel.DrawStyleBox(edge, new Rect2(Vector2.Zero, size));
    }

    /// Dims the screen behind the menu, in step with the planet's slide.
    static void Dim(float blend)
    {
        if (blend <= 0f)
        {
            if (GodotObject.IsInstanceValid(dimLayer)) dimLayer.QueueFree();
            dimLayer = null; dim = null;
            return;
        }
        if (!GodotObject.IsInstanceValid(dimLayer))
        {
            if (Engine.GetMainLoop() is not SceneTree tree) return;
            dimLayer = new CanvasLayer { Name = "RockAndRerollPlanetMenuDim", Layer = 89 };
            dim = new ColorRect { MouseFilter = Control.MouseFilterEnum.Ignore };
            dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            dimLayer.AddChild(dim);
            tree.Root.AddChild(dimLayer);
        }
        dim.Color = new Color(0f, 0f, 0f, Dimmed * blend);
    }

    static readonly string[] HintLabel = { "メニュー", "Menu", "Menu", "Menü", "Menu", "Menú" };

    static void Sound(SoundData.eClipGroup groupId, int index, float volume) =>
        SingletonMonoBehaviour<SoundController>.Instance?.Play(SoundController.eChannel.SE, groupId, index, loop: false, volume, 0f, 1f, 0uL);

    /// 1 at 720 lines; a little smaller on screens narrower than 16:9 (4:3),
    /// where REROLL's centre titles start further left.
    static float Scale
    {
        get
        {
            if ((Engine.GetMainLoop() as SceneTree)?.Root.GetVisibleRect().Size is not { } size || size.Y <= 0) return 1f;
            return size.Y / 720f * Math.Clamp(size.X / size.Y / (16f / 9f), 0.8f, 1f);
        }
    }

    /// REROLL lays its planet HUD out in a 16:9 area; on narrower screens
    /// (4:3) that area is centred, so Quit Game sits lower than the top.
    static float UiTop(Vector2 screen) => Math.Max(0f, (screen.Y - screen.X * 9f / 16f) / 2f);

    static Texture2D Icon(KeyMap key) => SingletonMonoBehaviour<InputController>.Instance?.GetIconTexture(0, key)?.godotTexture;

    /// REROLL's prompt textures hold the glyph in part of a larger image
    /// (KeyImageCheck draws a sprite rect of it); draw just the used pixels.
    /// Their rows are in Unity's bottom-up order, so the copy is flipped.
    static readonly Dictionary<Texture2D, (Texture2D Glyph, ReducedArt Reduced)> cropped = new();

    static (Texture2D Glyph, ReducedArt Reduced) Crop(Texture2D texture)
    {
        if (texture == null) return default;
        if (cropped.TryGetValue(texture, out var done)) return done;
        (Texture2D, ReducedArt) result = (texture, null);
        try
        {
            using var image = texture.GetImage();
            if (image != null)
            {
                if (image.IsCompressed()) image.Decompress();
                var used = image.GetUsedRect();
                if (used.Size.X > 0 && used.Size.Y > 0)
                {
                    using var glyph = image.GetRegion(used);
                    glyph.FlipY();
                    var shown = ImageTexture.CreateFromImage(glyph);
                    result = (shown, new(shown.GetImage));
                }
            }
        }
        catch (Exception e) { U.Debug.Log($"[planet-menu] icon crop: {e.Message}"); }
        return cropped[texture] = result;
    }

    static Label MakeLabel(string text, int size, Color color, bool outline = true)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        if (GameFont() is { } f) label.AddThemeFontOverride(EngineValues.Keep("font"), f);
        label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), size);
        label.AddThemeColorOverride(EngineValues.Keep("font_color"), color);
        if (outline)
        {
            label.AddThemeColorOverride(EngineValues.Keep("font_outline_color"), new Color(0, 0, 0, .8f));
            label.AddThemeConstantOverride(EngineValues.Keep("outline_size"), Math.Max(2, size / 7));
        }
        return label;
    }

    static TextureRect MakeIcon(KeyMap key, float size)
    {
        var (texture, reduced) = Crop(Icon(key));
        // Give the cropped keycap the same height as a pad button. Enter
        // and the touchpad need more horizontal space than a square key.
        float aspect = texture == null || texture.GetHeight() == 0 ? 1f : (float)texture.GetWidth() / texture.GetHeight();
        var icon = new TextureRect
        {
            Texture = texture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            CustomMinimumSize = new Vector2(Mathf.Ceil(size * aspect), Mathf.Ceil(size)), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        // A single bilinear sample loses the thin strokes at footer sizes.
        reduced?.Follow(icon, texture);
        return icon;
    }

    static void Show(GlobalWork work)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        clicked = -1; // a second click while the Prince was on his way
        float s = Scale;
        var screen = tree.Root.GetVisibleRect().Size;
        layer = new CanvasLayer { Name = "RockAndRerollPlanetMenu", Layer = 90 };
        // The left third, below REROLL's Quit prompt. The planet slides to the
        // middle of the space to its right (Slide).
        float left = 30 * s;
        float width = Math.Min(380 * s, screen.X / 3 - left);
        // The menu has the left third: the planet centres in the other two.
        panelClear = (Math.Max(left + width, screen.X / 3f) + screen.X) / 2f / screen.X;
        var panel = new PanelContainer { Position = new Vector2(left, UiTop(screen) + 52 * s), CustomMinimumSize = new Vector2(width, 0) };
        // The box under the bands gives the padding and a soft shadow.
        var box = Box(Bands[0].Color, 22 * s, 14 * s, 12 * s);
        box.ShadowColor = new Color(0, 0, 0, .5f);
        box.ShadowSize = (int)(8 * s);
        box.ShadowOffset = new Vector2(0, 3 * s);
        panel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), box);
        panel.Draw += () => DrawBands(panel, (int)(22 * s), s);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride(EngineValues.Keep("separation"), (int)(4 * s));
        kicker = MakeLabel("", (int)(16 * s), Place);
        title = MakeLabel("", (int)(24 * s), Heading);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var head = new MarginContainer();
        head.AddThemeConstantOverride(EngineValues.Keep("margin_left"), (int)(4 * s));
        var headBox = new VBoxContainer();
        headBox.AddThemeConstantOverride(EngineValues.Keep("separation"), 0);
        headBox.AddChild(kicker); headBox.AddChild(title);
        head.AddChild(headBox);
        column.AddChild(head);
        // The title stands over its rows: a thin line, and the rows set in (Indent).
        var ruleBox = new MarginContainer();
        ruleBox.AddThemeConstantOverride(EngineValues.Keep("margin_left"), (int)(4 * s));
        ruleBox.AddThemeConstantOverride(EngineValues.Keep("margin_right"), (int)(4 * s));
        ruleBox.AddThemeConstantOverride(EngineValues.Keep("margin_bottom"), (int)(3 * s));
        ruleBox.AddChild(new ColorRect { Color = new Color(1f, 1f, 1f, 0.45f), CustomMinimumSize = new Vector2(0, Math.Max(1, (int)MathF.Round(1.5f * s))), MouseFilter = Control.MouseFilterEnum.Ignore });
        column.AddChild(ruleBox);
        rowBox = new VBoxContainer();
        rowBox.AddThemeConstantOverride(EngineValues.Keep("separation"), (int)(1 * s));
        column.AddChild(rowBox);
        rowWidth = width - 28 * s - (14 + Indent) * s;
        var footMargin = new MarginContainer();
        footMargin.AddThemeConstantOverride(EngineValues.Keep("margin_left"), (int)(4 * s));
        footMargin.AddThemeConstantOverride(EngineValues.Keep("margin_top"), (int)(6 * s));
        footerRoom = width - 28 * s - 4 * s;
        footer = new GridContainer();
        footer.AddThemeConstantOverride(EngineValues.Keep("v_separation"), (int)(4 * s));
        footMargin.AddChild(footer);
        column.AddChild(footMargin);
        panel.AddChild(column);
        layer.AddChild(panel);
        tree.Root.AddChild(layer);
        Render(work);
    }

    /// The row a mouse click chose, until the next Tick; a right click goes back, as on REROLL's screens.
    static int clicked = -1;

    static void Render(GlobalWork work)
    {
        if (!GodotObject.IsInstanceValid(layer)) return;
        float s = Scale;
        // The group's own planet: a group opened while the Prince flies
        // there (or before he lands) must not name the planet he left.
        kicker.Text = group?.Children[0].Planet == StartsMover.STAR_KIND.EARCH ? Text(work, "UI_PRN_045") : "";
        kicker.Visible = kicker.Text != "";
        title.Text = group == null ? HintLabel[Language(work)] : group.Label;
        foreach (var child in rowBox.Children()) { rowBox.RemoveChild(child); child.QueueFree(); }
        // Long groups scroll: up to 10 rows around the cursor.
        int visible = 10, first = Math.Clamp(cursor - visible / 2, 0, Math.Max(0, rows.Count - visible));
        for (int i = first; i < Math.Min(rows.Count, first + visible); i++)
        {
            bool here = i == cursor, going = confirmed == rows[i];
            var item = rows[i];
            var pill = new PanelContainer();
            var pillBox = Box(going ? Going : here ? Pill : new Color(0, 0, 0, 0), 18 * s, 14 * s, 3 * s);
            pillBox.ContentMarginLeft = Indent * s;
            pill.AddThemeStyleboxOverride(EngineValues.Keep("panel"), pillBox);
            var row = new HBoxContainer();
            row.AddThemeConstantOverride(EngineValues.Keep("separation"), (int)(8 * s));
            bool onPill = here || going;
            var color = onPill ? Chosen : Unchosen;
            int size = (int)(21 * s);
            // A single long word (e.g. Steuerungseinstellungen) can exceed
            // the column. Fit it down before breaking it.
            string note = item.IsGroup ? ">>" : "";
            var f = GameFont();
            float available = rowWidth - (note.Length > 0 && f != null ? f.GetStringSize(note, fontSize: (int)(17 * s)).X + 8 * s : 0);
            if (f != null)
                foreach (string word in item.Label.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    while (size > (int)(15 * s) && f.GetStringSize(word, fontSize: size).X > available) size--;
            var label = MakeLabel(item.Label, size, color, outline: !onPill);
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(label);
            if (note.Length > 0) row.AddChild(MakeLabel(note, (int)(17 * s), color, outline: !onPill));
            pill.AddChild(row);
            int index = i;
            // Not the second press of a double click: the first one has opened the group, and another row is under the pointer.
            pill.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, DoubleClick: false }) { clicked = index; clickedAt = Time.GetTicksMsec(); } };
            rowBox.AddChild(pill);
        }
        RenderFooter(work);
    }

    /// The buttons on one line, a little smaller or closer together if they need
    /// it, else two and two in columns (a group's four, in most languages).
    static void RenderFooter(GlobalWork work)
    {
        foreach (var (text, gap) in new[] { (17, 16), (17, 10), (16, 10), (15, 8), (14, 7) })
        {
            if (text == 14 && group != null) break; // four sit better two and two than this small; three would leave one alone
            RenderFooter(work, text, gap, columns: 4);
            if (footer.GetCombinedMinimumSize().X <= footerRoom) return;
        }
        RenderFooter(work, 17, 16, columns: 2);
    }

    static void RenderFooter(GlobalWork work, int text, int gap, int columns)
    {
        float s = Scale;
        footer.Columns = columns;
        footer.AddThemeConstantOverride(EngineValues.Keep("h_separation"), (int)(gap * s));
        foreach (var child in footer.Children()) { footer.RemoveChild(child); child.QueueFree(); }
        void Hint(string id, params KeyMap[] keys)
        {
            var action = new HBoxContainer();
            action.AddThemeConstantOverride(EngineValues.Keep("separation"), (int)(5 * s));
            foreach (var key in keys) action.AddChild(MakeIcon(key, (text + 5) * s));
            action.AddChild(MakeLabel(Text(work, id), (int)(text * s), Colors.White));
            footer.AddChild(action);
        }
        Hint("UI_SYS_031", KeyMap.Up, KeyMap.Down);
        Hint("UI_SYS_032", KeyMap.Enter);
        if (group != null) Hint("UI_SYS_034", KeyMap.Cancel);
        Hint("UI_SYS_036", KeyMap.Back);
    }

    static string PlanetTitle(StartsMover mover) => PlanetTitle(mover.PortStarKind);

    static string PlanetTitle(StartsMover.STAR_KIND kind) =>
        kind == StartsMover.STAR_KIND.EARCH ? "UI_ERT_001" : "UI_PRN_001";

    static string planetTitle;
    static int lastTick;
    static bool watching;

    static void Reset()
    {
        if (open) Close();
        holdUntilRelease = false;
        pendingHome = null;
        pendingEarth = null;
        pendingMoon = pendingEternal = false;
        Hint(false, null);
        RenderHost.ShiftBlend = 0f;
        Dim(0f);
        RenderHost.ShiftCamera = null;
        foreach (var rect in followed.Keys.ToArray()) Unfollow(rect);
        shiftCamera = null;
    }

    // ---- the planet slides right while the panel is open ----

    static U.Camera shiftCamera;
    static float panelClear;

    /// Eases the planet's camera picture right (render-side only) until the
    /// planet's left edge clears the panel, and back when the menu closes.
    static void Slide(StartsMover mover)
    {
        float target = open ? 1f : 0f, blend = RenderHost.ShiftBlend;
        blend += (target - blend) * Math.Min(1f, U.Time.unscaledDeltaTime * 9f);
        if (Math.Abs(target - blend) < 0.003f) blend = target;
        RenderHost.ShiftBlend = blend;
        Dim(blend);
        if (blend <= 0f)
        {
            RenderHost.ShiftCamera = null;
            foreach (var rect in followed.Keys.ToArray()) Unfollow(rect);
            return;
        }
        bool earth = mover.PortStarKind == StartsMover.STAR_KIND.EARCH;
        var sphere = earth ? mover.PortEarth?.PortSphere : mover.PortOujiStarRotator?.PortSphere;
        if (sphere == null) return;
        if (shiftCamera == null || !shiftCamera.isActiveAndEnabled || (shiftCamera.cullingMask & (1 << sphere.gameObject.layer)) == 0)
            shiftCamera = PlanetCamera(sphere);
        RenderHost.ShiftCamera = shiftCamera;
        RenderHost.ShiftTarget = panelClear;
        Follow(earth ? mover.PortEarth : null, earth ? null : U.Object.FindObjectOfType<UIOujiStar>());
    }

    /// REROLL's centre labels (the spot name on the Home Planet, the mission
    /// name and size on Earth) follow the planet: offset by the slide last
    /// drawn and put back as it eases out. REROLL never moves them itself.
    static readonly Dictionary<U.RectTransform, float> followed = new();
    static readonly string[] HomeLabels = { "_text_menuTitle" }, EarthLabels = { "_text_content", "_text_contentDetail", "_text_contentKumaOusi" };

    static void Follow(EarchRotator earth, UIOujiStar home)
    {
        var labels = new List<U.UI.Text>();
        object owner = earth != null ? Field<UICommon>(earth, "_uiCommon") : home;
        foreach (var name in earth != null ? EarthLabels : HomeLabels)
            if (owner != null && owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(owner) is U.UI.Text t && t) labels.Add(t);
        // Labels of the other planet go back first.
        foreach (var (rect, applied) in followed.ToArray())
            if (rect == null || !labels.Exists(t => t.rectTransform == rect)) Unfollow(rect);
        float fraction = RenderHost.ShiftCamera == null ? 0f : RenderHost.ShiftFraction;
        foreach (var text in labels)
        {
            var rect = text.rectTransform;
            var canvas = text.canvas?.rootCanvas;
            if (canvas == null || rect.parent == null) continue;
            var root = (U.RectTransform)canvas.transform;
            float world = fraction * root.rect.width * root.lossyScale.x;
            float wanted = rect.parent.InverseTransformVector(new U.Vector3(world, 0f, 0f)).x;
            followed.TryGetValue(rect, out float done);
            if (Math.Abs(wanted - done) < 1e-4f) continue;
            var p = rect.localPosition; p.x += wanted - done; rect.localPosition = p;
            if (wanted == 0f) followed.Remove(rect); else followed[rect] = wanted;
        }
    }

    static void Unfollow(U.RectTransform rect)
    {
        if (followed.TryGetValue(rect, out float done) && rect != null) { var p = rect.localPosition; p.x -= done; rect.localPosition = p; }
        followed.Remove(rect);
    }

    static T Field<T>(object o, string name) where T : class =>
        o?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(o) as T;

    /// The perspective camera that draws the planet (its layer, in view).
    static U.Camera PlanetCamera(U.Transform sphere)
    {
        U.Camera best = null;
        foreach (var c in U.Camera.allCameras)
        {
            if (!c.isActiveAndEnabled || c.orthographic || (c.cullingMask & (1 << sphere.gameObject.layer)) == 0) continue;
            var v = c.WorldToViewportPoint(sphere.position);
            if (v.z <= 0f || v.x < 0f || v.x > 1f || v.y < 0f || v.y > 1f) continue;
            if (best == null || c.depth > best.depth) best = c;
        }
        U.Debug.Log($"[planet-menu] planet camera {best?.name ?? "none"} for {sphere.name}");
        return best;
    }

    /// Removes the layers when the planets' screen is gone (a mission, the
    /// Moon, the title): StartsMover.Update no longer ticks the menu.
    static void Watch()
    {
        if (watching || Engine.GetMainLoop() is not SceneTree tree) return;
        watching = true;
        void Check()
        {
            if (U.Time.frameCount - lastTick <= 2 && Enabled) return;
            tree.ProcessFrame -= Check;
            watching = false;
            Reset();
        }
        tree.ProcessFrame += Check;
    }

    /// The closed menu's hint, under REROLL's "Quit Game" at the top left.
    static void Hint(bool show, GlobalWork work)
    {
        if (!show)
        {
            if (GodotObject.IsInstanceValid(hintLayer)) hintLayer.QueueFree();
            hintLayer = null;
            return;
        }
        if (GodotObject.IsInstanceValid(hintLayer) || Engine.GetMainLoop() is not SceneTree tree) return;
        float s = Scale;
        hintLayer = new CanvasLayer { Name = "RockAndRerollPlanetMenuHint", Layer = 90 };
        // Drawn like REROLL's own "Quit Game" prompt just above it.
        var row = new HBoxContainer { Position = new Vector2(38 * s, UiTop(tree.Root.GetVisibleRect().Size) + 50 * s) };
        row.AddThemeConstantOverride(EngineValues.Keep("separation"), (int)(6 * s));
        row.AddChild(MakeIcon(KeyMap.Back, 24 * s));
        row.AddChild(MakeLabel(HintLabel[Language(work)], (int)(21 * s), HintColor));
        row.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) hintClicked = true; };
        hintLayer.AddChild(row);
        tree.Root.AddChild(hintLayer);
    }
}
