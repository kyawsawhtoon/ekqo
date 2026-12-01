using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Ekqo.Content;
using Ekqo.Core.Content;
using Ekqo.Core.Engine;
using Ekqo.Speech;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace Ekqo.Game
{
    /// <summary>
    /// Plays one quest from the content bundle with tap answers (architecture 3, build order:
    /// "Q1 as the vertical slice played with tap answers"). The quest engine decides every step;
    /// this class only shows them: lines, listen-first teaching, say steps, review and rewards.
    /// Speech recognition plugs into the say steps later (architecture 4.2).
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class QuestPlayer : MonoBehaviour
    {
        [SerializeField] private string edition = "my";
        [SerializeField] private string questId = "q01";
        [Tooltip("The edition font (Noto Sans Myanmar). Set by Ekqo → Build Quest 1.")]
        [SerializeField] private Font font;
        [Tooltip("Used in the editor, where there is no start page to type a name.")]
        [SerializeField] private string editorPlayerName = "Su";

        private const string SaveKey = "ekqo.save.v1";
        private const string HintsKey = "ekqo.hints";

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern string EkqoPage_GetPlayerName();
#endif

        private readonly Queue<EngineEvent> _events = new Queue<EngineEvent>();
        private readonly System.Random _rng = new System.Random();
        private Bundle _bundle;
        private Quest _quest;
        private QuestEngine _engine;
        private LineText _text;
        private VoiceService _voice;
        private string _locale;
        private string _cacheBust;
        private bool _hints = true;
        private bool _restartFresh;
        private float _time;

        // Screen
        private VisualElement _root, _ui, _bubble, _hearButton, _nextButton, _hintButton;
        private Func<IEnumerator> _hint;
        private PixelWorld _world;
        private PixelSprite _child;
        private BushView _bush;
        private EkqoView _ekqo;
        private FallingLight _fall;
        private MixedText _bubbleSpeaker, _bubbleText;
        private Label _bubbleSupport, _hintToggle, _stamp;
        private bool _nextPressed;
        private Func<IEnumerator> _hearAgain;

        // Places in Grandma's garden (map pixels, from Garden.txt).
        private Vector2 _ekqoHidden, _ekqoOut, _childStart, _focus;
        private readonly HashSet<Vector2Int> _bushTiles = new HashSet<Vector2Int>();
        private const float WalkSpeed = 84;   // map pixels a second (two and a half tiles)
        private Coroutine _hintRoutine;

        // ---------- start ----------

        private void Awake()
        {
            var doc = GetComponent<UIDocument>();
            if (doc.panelSettings == null) doc.panelSettings = Resources.Load<PanelSettings>("TextTestPanel");
            _voice = gameObject.AddComponent<VoiceService>();
            if (font == null) Debug.LogError("[Quest] No font set: Burmese will not show. Use Ekqo → Build Quest 1, which sets it.");
        }

        private IEnumerator Start()
        {
            BuildScreen();
            try { _hints = PlayerPrefs.GetInt(HintsKey, 1) == 1; } catch (Exception) { _hints = true; }
            ApplyHints();

            _cacheBust = Application.buildGUID;
            var stamp = "editor";
            using (var req = UnityWebRequest.Get($"{Application.streamingAssetsPath}/build.txt?v={_cacheBust}"))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success) stamp = req.downloadHandler.text.Trim();
            }

            var url = $"{Application.streamingAssetsPath}/content/{edition}/bundle.json?v={_cacheBust}";
            using (var req = UnityWebRequest.Get(url))
            {
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    ShowError($"Could not load the game content ({req.error}). Check the internet connection and reload the page.");
                    yield break;
                }
                string parseError = null;
                try { _bundle = ContentLoader.Parse(req.downloadHandler.text); }
                catch (Exception ex) { Debug.LogException(ex); parseError = ex.Message; }
                if (parseError != null)
                {
                    ShowError("The game content could not be read. Send Claude a photo of this screen.\n" + parseError);
                    yield break;
                }
            }

            _quest = _bundle.Core.Quests.FirstOrDefault(q => q.Id == questId);
            if (_quest == null) { ShowError($"Quest {questId} is not in the content."); yield break; }
            _locale = _bundle.Edition.Edition?.Locale ?? "my-MM";
            _text = new LineText(_bundle) { PlayerName = PlayerName() };
            yield return _voice.Init(edition, _locale, _cacheBust);
            _stamp.text = $"{stamp} · content {_bundle.Version} · voice {_voice.Mode}";

            while (true)
            {
                var fresh = _restartFresh;
                _restartFresh = false;
                yield return PlayQuest(fresh);
            }
        }

        private string PlayerName()
        {
            var name = "";
#if UNITY_WEBGL && !UNITY_EDITOR
            try { name = EkqoPage_GetPlayerName(); } catch (Exception) { name = ""; }
#endif
            name = (name ?? "").Trim();
            if (name.Length > 20) name = name.Substring(0, 20);
            return name.Length > 0 ? name : editorPlayerName;
        }

        private void Update()
        {
            var dt = Time.deltaTime;
            _time += dt;
            _bush?.Tick(_time);
            if (_ekqo != null)
            {
                _ekqo.Talk = _voice != null && _voice.Speaking && _talking ? 1 : 0;
                _ekqo.Tick(_time, dt);
            }
            _world?.Layout();
            _fall?.MarkDirtyRepaint();
            // Needs rise with active play only (Q1 has none unlocked yet).
            _engine?.Tick(dt);
        }

        // ---------- one quest ----------

        private IEnumerator PlayQuest(bool fresh)
        {
            ResetStage();
            SaveSnapshot save = null;
            if (!fresh)
            {
                try { save = SaveStore.FromJson(PlayerPrefs.GetString(SaveKey, "")); } catch (Exception) { save = null; }
            }
            if (save != null) { save.CurrentQuest = null; save.StepIndex = 0; }   // quests restart from the top
            var playedBefore = save != null && save.CompletedQuests.Contains(questId);

            _engine = new QuestEngine(_bundle, save);
            _events.Clear();
            _engine.Events += _events.Enqueue;

            yield return TitleCard(playedBefore);
            _engine.StartQuest(questId);

            while (true)
            {
                while (_events.Count == 0) yield return null;
                var e = _events.Dequeue();
                Debug.Log($"[Quest] {e.GetType().Name} {e.StepId}");
                if (e is QuestCompleteEvent done) { yield return Complete(done); yield break; }
                yield return Handle(e);
            }
        }

        private IEnumerator Handle(EngineEvent e)
        {
            switch (e)
            {
                case PresentEvent p: yield return Present(p.Step); break;
                case TeachEvent t: Teach(t); break;
                case AskEvent a: yield return Ask(a); break;
                case FeedbackEvent f: yield return Feedback(f); break;
                case ReviewEvent r: yield return Review(r); break;
                case CareEvent c: _engine.CareDone(c.Action); break;   // care starts in Q2
            }
        }

        private IEnumerator TitleCard(bool playedBefore)
        {
            ClearUI();
            var box = Layer();
            box.AddToClassList("veil");
            box.style.justifyContent = Justify.Center;
            box.style.alignItems = Align.Center;
            var chapter = _bundle.Core.World.Chapters.FirstOrDefault(c => c.Quests.Contains(questId));
            box.Add(Text(chapter != null ? $"Chapter {chapter.Number} · Quest {chapter.Quests.IndexOf(questId) + 1}" : "Quest", "subtitle"));
            box.Add(Text(_quest.Title, "title"));
            if (playedBefore) box.Add(Text($"Welcome back, {_text.PlayerName}! Ekqo remembers you.", "subtitle"));
            else box.Add(Text($"Hi {_text.PlayerName}! Tap the arrow to start.", "subtitle"));
            yield return WaitNext();
        }

        // ---------- present steps ----------

        private IEnumerator Present(Step step)
        {
            switch (step.Type)
            {
                case "scene":
                    yield return Scene(step);
                    break;
                case "line":
                    ClearUI();
                    if (Contains(step.Meaning, "sleep")) _ekqo.Sleepy = true;
                    var line = _text.ForStep(_quest.Id, step);
                    yield return SayLine(step.Speaker, line.Text, line.Support, $"{_quest.Id}/{step.Id}");
                    yield return WaitNext();
                    break;
                case "discover":
                    var d = _bundle.Core.Discoveries?.Discoveries.FirstOrDefault(x => x.Id == step.Discovery);
                    yield return PanelCard(IconView.Kind.Page, "About Ekqo", d?.Meaning ?? step.Discovery, "A new page in the About Ekqo book.");
                    break;
                case "reward":
                    foreach (var a in step.Abilities)
                    {
                        var ab = _bundle.Core.World.Ekqo?.Abilities.FirstOrDefault(x => x.Id == a);
                        var isBook = a == "word_book";
                        yield return PanelCard(isBook ? IconView.Kind.WordBook : IconView.Kind.Page,
                            isBook ? "You got the word book!" : "New power!", ab?.Meaning ?? a,
                            isBook ? "Every word you learn with Ekqo goes in here." : null);
                    }
                    foreach (var i in step.Items)
                    {
                        var item = _bundle.Core.World.Items.FirstOrDefault(x => x.Id == i);
                        yield return PanelCard(i == "glow_jar" ? IconView.Kind.Jar : IconView.Kind.Page, "A present for Ekqo!", item?.Meaning ?? i, null);
                    }
                    break;
            }
            _engine.Continue();
        }

        private IEnumerator Scene(Step step)
        {
            ClearUI();
            if (step.Explore != null && step.Explore.Count > 0)
            {
                // The child walks around Grandma's garden and looks at things; the light falls
                // partway through, and the scene ends when the child looks into the bush.
                yield return Explore(step);
                ClearUI();
                yield return PanCamera(_focus);
                yield return new WaitForSeconds(0.4f);
                yield break;
            }
            yield return LightFalls(step);
            yield return WaitNext();
        }

        /// <summary>
        /// The light falls into the bush: the camera looks at it, and a narrator tells it in
        /// Burmese (the caption shows the Burmese and the English), then in English.
        /// </summary>
        private IEnumerator LightFalls(Step step)
        {
            yield return PanCamera(_focus);
            var line = _text.EditionLine(_quest.Id, step.Id);
            var burmese = line?.Text ?? "";
            var english = line?.Support ?? LineText.CleanMeaning(step.Meaning);
            var caption = new VisualElement { pickingMode = PickingMode.Ignore };
            caption.AddToClassList("caption");
            if (burmese.Length > 0)
            {
                var text = new MixedText(font, "caption__text");
                text.SetText(burmese);
                caption.Add(text);
            }
            caption.Add(Text(english, "caption__support", burmese.Length > 0 ? "hint" : "caption__support--only"));
            _ui.Add(caption);
            yield return new WaitForSeconds(0.4f);
            yield return null;
            var rb = _root.worldBound;
            var target = _bush.worldBound.center;
            _fall.From = new Vector2(0.12f, -0.02f);
            _fall.To = new Vector2((target.x - rb.x) / rb.width, (target.y - rb.y) / rb.height);
            for (var t = 0f; t < 1.3f; t += Time.deltaTime * 0.55f)
            {
                _fall.Progress = t;
                if (t > 1 && _bush.Shake < 0.5f) { _bush.Shake = 1; _ekqo.TargetGlow = 0.25f; }
                yield return null;
            }
            _fall.Progress = -1;
            if (burmese.Length > 0) yield return Speak("narrator", null, burmese);
            yield return English(english);
            yield return new WaitForSeconds(0.6f);
            caption.RemoveFromHierarchy();
        }

        // ---------- exploring Grandma's garden ----------
        // Kyaw's playtest (1 Dec): the player walks only with W A S D (or the arrow pad on a
        // tablet) and clicks things to look at them. Nothing walks the child by itself.

        /// <summary>Said and shown while exploring (tools/pipeline records them too).</summary>
        public const string ExploreTitle = "Explore Grandma's garden!";
        public const string ExploreKeys = "Walk with W A S D. Click a sparkle to look at it.";
        public const string ExplorePad = "Walk with the arrows. Tap a sparkle to look at it.";
        public const string WalkCloser = "Walk closer to look at it.";

        private Vector2Int? _tapped;
        private Vector2Int _padDirection;

        /// <summary>True on a device with a keyboard and no touch screen (a computer).</summary>
        private static bool UsesKeys => UnityEngine.InputSystem.Keyboard.current != null && UnityEngine.InputSystem.Touchscreen.current == null;

        /// <summary>The way the W A S D (or arrow) keys or the on-screen arrows point, or zero.</summary>
        private Vector2Int KeyDirection()
        {
            if (_padDirection != Vector2Int.zero) return _padDirection;
            var k = UnityEngine.InputSystem.Keyboard.current;
            if (k == null) return Vector2Int.zero;
            if (k.wKey.isPressed || k.upArrowKey.isPressed) return new Vector2Int(0, -1);     // rows go down
            if (k.sKey.isPressed || k.downArrowKey.isPressed) return new Vector2Int(0, 1);
            if (k.aKey.isPressed || k.leftArrowKey.isPressed) return Vector2Int.left;
            if (k.dKey.isPressed || k.rightArrowKey.isPressed) return Vector2Int.right;
            return Vector2Int.zero;
        }

        /// <summary>Four arrow buttons for touch screens, held down to walk.</summary>
        private VisualElement ArrowPad()
        {
            var pad = new VisualElement { pickingMode = PickingMode.Ignore };
            pad.AddToClassList("pad");
            void Arrow(string modifier, float angle, Vector2Int dir)
            {
                var b = new VisualElement();
                b.AddToClassList("pad__arrow");
                b.AddToClassList(modifier);
                var icon = new IconView(IconView.Kind.Next) { pickingMode = PickingMode.Ignore };
                icon.AddToClassList("pad__icon");
                icon.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));
                b.Add(icon);
                b.RegisterCallback<PointerDownEvent>(e => { _padDirection = dir; b.CapturePointer(e.pointerId); e.StopPropagation(); });
                b.RegisterCallback<PointerUpEvent>(e => { if (_padDirection == dir) _padDirection = Vector2Int.zero; b.ReleasePointer(e.pointerId); });
                b.RegisterCallback<PointerCancelEvent>(_ => _padDirection = Vector2Int.zero);
                pad.Add(b);
            }
            Arrow("pad__arrow--up", -90, new Vector2Int(0, -1));
            Arrow("pad__arrow--left", 180, Vector2Int.left);
            Arrow("pad__arrow--right", 0, Vector2Int.right);
            Arrow("pad__arrow--down", 90, new Vector2Int(0, 1));
            return pad;
        }

        private IEnumerator Explore(Step step)
        {
            var map = _world.Map;
            var things = new Dictionary<string, Vector2Int>();
            foreach (var (id, tile) in map.Things) things[id] = tile;
            var list = step.Explore.Where(t => things.ContainsKey(t.Id)).ToList();
            var goal = list.FirstOrDefault(t => t.Goal);
            var sparkles = new Dictionary<string, PixelSprite>();
            void Sparkle(ExploreThing t)
            {
                var tile = things[t.Id];
                var spark = new PixelSprite("sparkle");
                spark.Pos = t == goal
                    ? new Vector2(tile.x * PixelArt.Tile + 22, tile.y * PixelArt.Tile - 14)   // over the middle of the big bush
                    : new Vector2(tile.x * PixelArt.Tile + 10, tile.y * PixelArt.Tile - 12);
                _world.Place(spark);
                sparkles[t.Id] = spark;
            }
            foreach (var t in list) if (t != goal) Sparkle(t);
            var others = list.Count(t => t != goal);
            var eventAfter = Mathf.Min(step.EventAfter ?? others, others);   // all of them unless the content says fewer
            var seen = new HashSet<string>();
            var eventDone = false;
            string lookingAt = null;   // the thing whose line is in the dialogue box

            var help = UsesKeys ? ExploreKeys : ExplorePad;
            var instruction = SetInstruction(ExploreTitle, help);
            var taps = new VisualElement { pickingMode = PickingMode.Position };
            taps.AddToClassList("layer");
            taps.RegisterCallback<PointerDownEvent>(e => _tapped = TileAtScreen(e.position));
            _ui.Insert(0, taps);
            _padDirection = Vector2Int.zero;
            if (!UsesKeys) _ui.Add(ArrowPad());
            _tapped = null;
            yield return English(ExploreTitle);
            yield return English(help);

            void PutAway()
            {
                // The dialogue box goes away when the player walks off or clicks elsewhere.
                if (lookingAt == null) return;
                lookingAt = null;
                _bubble.AddToClassList("hidden");
                ShowHear(false);
                _hearAgain = null;
            }

            while (true)
            {
                foreach (var kv in sparkles)
                    kv.Value.Nudge = new Vector2(0, Mathf.Round(Mathf.Sin(_time * 4 + kv.Key.Length) * 2));

                // The light falls once everything (but the bush) has been looked at.
                if (!eventDone && seen.Count >= eventAfter)
                {
                    eventDone = true;
                    yield return new WaitForSeconds(0.6f);
                    PutAway();
                    instruction.RemoveFromHierarchy();
                    _padDirection = Vector2Int.zero;
                    yield return LightFalls(step);
                    yield return PanCamera(ChildCentre());
                    if (goal == null) yield break;
                    Sparkle(goal);
                    var after = _text.EditionLine(_quest.Id, $"{step.Id}.after_event");
                    if (after != null)
                    {
                        ShowBubbleAs(_text.PlayerName, after.Text, after.Support);
                        lookingAt = "after_event";
                        _hearAgain = () => Speak("child", null, after.Text);
                        ShowHear(true);
                        yield return Speak("child", null, after.Text);
                        yield return English(after.Support);
                    }
                    instruction = SetInstruction(ExploreTitle, help);
                    _tapped = null;
                }

                // Walking: one tile at a time while a key (or an arrow) is held.
                var dir = KeyDirection();
                if (dir != Vector2Int.zero)
                {
                    PutAway();
                    var next = TileOf(_child.Pos) + dir;
                    if (CanWalk(next)) yield return WalkTo(new HashSet<Vector2Int> { next }, true);
                    else { Face(dir); yield return null; }
                    continue;
                }

                if (_tapped == null) { yield return null; continue; }
                var tap = _tapped.Value;
                _tapped = null;

                // A click only looks at things; it never walks.
                var thing = list.FirstOrDefault(t => (t != goal || eventDone) && IsOn(tap, t, things[t.Id]));
                PutAway();
                if (thing == null) continue;
                var tiles = Footprint(thing, things[thing.Id]);
                if (!Near(tiles)) { yield return Note(WalkCloser); continue; }
                FaceTowards(tiles);
                if (sparkles.TryGetValue(thing.Id, out var sp)) { _world.Unplace(sp); sparkles.Remove(thing.Id); }
                lookingAt = thing.Id;
                yield return LookAt(step, thing);
                if (thing == goal) break;
                seen.Add(thing.Id);
            }
            foreach (var sp in sparkles.Values) _world.Unplace(sp);
            _tapped = null;
            _padDirection = Vector2Int.zero;
            yield return new WaitForSeconds(0.5f);
        }

        /// <summary>The child says something about a thing: in the dialogue box, in Burmese, then in English.</summary>
        private IEnumerator LookAt(Step step, ExploreThing thing)
        {
            var line = _text.EditionLine(_quest.Id, $"{step.Id}.{thing.Id}");
            var text = line?.Text ?? (thing.Concept != null ? _text.Word(thing.Concept) : "");
            var support = line?.Support ?? thing.Meaning;
            ShowBubbleAs(_text.PlayerName, text, support);
            _hearAgain = () => Speak("child", null, text);
            ShowHear(true);
            Burst(_child);
            yield return Speak("child", null, text);
            yield return English(support);
        }

        /// <summary>A short note under the instruction for a moment.</summary>
        private IEnumerator Note(string text)
        {
            var note = Text(text, "note");
            note.pickingMode = PickingMode.Ignore;
            _ui.Add(note);
            yield return English(text);
            yield return new WaitForSeconds(0.8f);
            note.RemoveFromHierarchy();
        }

        /// <summary>The tiles a thing covers: the big bush covers two by two.</summary>
        private List<Vector2Int> Footprint(ExploreThing thing, Vector2Int tile) =>
            thing.Goal ? _bushTiles.ToList() : new List<Vector2Int> { tile };

        /// <summary>Whether a tapped tile is on the thing, or just above it where its sparkle is.</summary>
        private bool IsOn(Vector2Int tap, ExploreThing thing, Vector2Int tile) =>
            Footprint(thing, tile).Any(t => t == tap || t == tap + new Vector2Int(0, 1));

        /// <summary>Close enough to look: within two tiles (windows are behind a low wall).</summary>
        private bool Near(List<Vector2Int> tiles)
        {
            var c = TileOf(_child.Pos);
            return tiles.Any(t => Mathf.Abs(t.x - c.x) <= 2 && Mathf.Abs(t.y - c.y) <= 2 && (Mathf.Abs(t.x - c.x) + Mathf.Abs(t.y - c.y)) <= 2);
        }

        /// <summary>Turns the child towards the nearest tile of a thing.</summary>
        private void FaceTowards(List<Vector2Int> tiles)
        {
            var c = TileOf(_child.Pos);
            var t = tiles.OrderBy(x => (x - c).sqrMagnitude).First();
            var d = t - c;
            if (d == Vector2Int.zero) return;
            Face(Mathf.Abs(d.x) >= Mathf.Abs(d.y) ? new Vector2Int(Math.Sign(d.x), 0) : new Vector2Int(0, Math.Sign(d.y)));
        }

        private Vector2 ChildCentre() => _child.Pos + new Vector2(PixelArt.Tile / 2f, PixelArt.Tile / 2f);

        private Vector2Int TileOf(Vector2 mapPos) =>
            new Vector2Int(Mathf.RoundToInt(mapPos.x / PixelArt.Tile), Mathf.RoundToInt(mapPos.y / PixelArt.Tile));

        private Vector2Int? TileAtScreen(Vector2 panelPos)
        {
            if (_world.Scale <= 0) return null;
            var local = panelPos - (Vector2)_world.worldBound.position;
            var m = (local - _world.Offset) / _world.Scale;
            return new Vector2Int(Mathf.FloorToInt(m.x / PixelArt.Tile), Mathf.FloorToInt(m.y / PixelArt.Tile));
        }

        private bool CanWalk(Vector2Int t) => _world.Map.CanWalk(t) && !_bushTiles.Contains(t);

        private static IEnumerable<Vector2Int> Neighbours(Vector2Int t)
        {
            yield return t + new Vector2Int(0, 1);   // below first (rows go down), so the child stands in front of things
            yield return t + Vector2Int.left;
            yield return t + Vector2Int.right;
            yield return t + Vector2Int.down;
        }

        /// <summary>The shortest walk on the tiles from one tile to the nearest goal, without the start.</summary>
        private List<Vector2Int> PathTo(Vector2Int from, HashSet<Vector2Int> goals)
        {
            var came = new Dictionary<Vector2Int, Vector2Int> { [from] = from };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                var t = queue.Dequeue();
                if (goals.Contains(t))
                {
                    var path = new List<Vector2Int>();
                    for (var p = t; p != from; p = came[p]) path.Add(p);
                    path.Reverse();
                    return path;
                }
                foreach (var n in Neighbours(t))
                {
                    if (came.ContainsKey(n) || !CanWalk(n)) continue;
                    came[n] = t;
                    queue.Enqueue(n);
                }
            }
            return null;
        }

        /// <summary>
        /// Walks the child tile by tile to the nearest goal, with the camera following. While
        /// exploring, a new tap stops the walk at the next tile (arrived[0] stays false).
        /// </summary>
        private IEnumerator WalkTo(HashSet<Vector2Int> goals, bool story, bool[] arrived = null)
        {
            var path = PathTo(TileOf(_child.Pos), goals);
            if (path == null) yield break;
            var steps = 0f;
            foreach (var tile in path)
            {
                if (!story && (_tapped != null || KeyDirection() != Vector2Int.zero)) yield break;
                var to = new Vector2(tile.x * PixelArt.Tile, tile.y * PixelArt.Tile);
                var dir = tile - TileOf(_child.Pos);
                var (still, step) = Face(dir);
                while (_child.Pos != to)
                {
                    _child.Pos = Vector2.MoveTowards(_child.Pos, to, WalkSpeed * Time.deltaTime);
                    steps += Time.deltaTime;
                    _child.SetSprite(Mathf.FloorToInt(steps / 0.18f) % 2 == 0 ? still : step);
                    _world.CameraFocus = _child.Pos + new Vector2(PixelArt.Tile / 2f, PixelArt.Tile / 2f);
                    yield return null;
                }
                _child.SetSprite(still);
            }
            if (arrived != null) arrived[0] = true;
        }

        /// <summary>Turns the child to look one way and returns the still and step sprites for it.</summary>
        private (string still, string step) Face(Vector2Int dir)
        {
            string still, step;
            if (dir.x != 0) { still = "child_side"; step = "child_side_step"; _child.FaceLeft(dir.x < 0); }
            else if (dir.y < 0) { still = "child_up"; step = "child_up_step"; _child.FaceLeft(false); }
            else { still = "child_down"; step = "child_down_step"; _child.FaceLeft(false); }
            _child.SetSprite(still);
            return (still, step);
        }

        private IEnumerator PanCamera(Vector2 to)
        {
            var from = _world.CameraFocus;
            for (var t = 0f; t < 1; t += Time.deltaTime * 1.2f)
            {
                _world.CameraFocus = Vector2.Lerp(from, to, Mathf.SmoothStep(0, 1, t));
                yield return null;
            }
            _world.CameraFocus = to;
        }

        // ---------- teaching ----------
        // No word screens (Kyaw's playtest, 1 Dec): they stopped the story. New words are met in
        // the conversation itself, and the hint on each question shows how to say every answer.

        private void Teach(TeachEvent e) =>
            _engine.TeachDone(e.Concepts.Select(c => new WordOutcome { Concept = c, Heard = true }).ToList());

        /// <summary>Plays a word and waits for the child to tap its picture. A wrong tap replays the word and lights up the right one.</summary>
        private IEnumerator PickPicture(string target, List<string> choices, string instruction, Action<bool> done)
        {
            ClearUI();
            var word = _text.Word(target);
            ShowBubble("ekqo", word, $"Tap the picture: {_text.Gloss(target)}");
            SetInstruction(instruction, null);
            // One row in the middle, so nothing overlaps the dialogue box or the buttons.
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("choices-row");
            _ui.Add(row);
            var cards = new Dictionary<string, VisualElement>();
            string picked = null;
            foreach (var c in choices.Distinct())
            {
                var card = new VisualElement();
                card.AddToClassList("card");
                var pic = new PictureView(c);
                pic.AddToClassList("card__picture");
                card.Add(pic);
                var concept = c;
                card.RegisterCallback<ClickEvent>(_ => picked = concept);
                row.Add(card);
                cards[c] = card;
            }
            yield return Speak("ekqo", $"word/{target}", word);
            _hearAgain = () => Speak("ekqo", $"word/{target}", word);
            ShowHear(true);
            var firstTry = true;
            ShowHint(() =>
            {
                firstTry = false;
                cards[target].AddToClassList("card--glow");   // hint glow (Q1 ability)
                return HintThen(Speak("ekqo", $"word/{target}", word));
            });

            while (true)
            {
                picked = null;
                while (picked == null) yield return null;
                var choice = picked;
                if (choice == target) break;
                StopHint();
                firstTry = false;
                cards[choice].AddToClassList("card--wrong");
                cards[target].AddToClassList("card--glow");   // hint glow (Q1 ability)
                yield return Speak("ekqo", $"word/{target}", word);
            }
            cards[target].RemoveFromClassList("card--glow");
            cards[target].AddToClassList("card--right");
            _ekqo.Happy = 1;
            Burst();
            yield return new WaitForSeconds(0.9f);
            ShowHear(false);
            done(firstTry);
        }

        private IEnumerator HintThen(IEnumerator help)
        {
            yield return help;
            _hintRoutine = null;
        }

        private IEnumerable<string> Distractors(string notThis, int count) =>
            _quest.Topics.Where(c => c != notThis && PictureView.Has(c) && !_text.EditionQuest(_quest.Id).Say.Contains(c))
                .OrderBy(_ => _rng.Next()).Take(count);

        // ---------- say steps (tap answers) ----------

        private string _lastAnswer;
        private string _lastAnswerConcept;
        private bool _askedBefore;

        private IEnumerator Ask(AskEvent e)
        {
            var step = e.Step;
            ClearUI();
            if (Contains(step.Meaning, "yawn") || Contains(step.Meaning, "sleep")) _ekqo.Sleepy = true;
            var prompt = _text.ForStep(_quest.Id, step);
            if (prompt.Text.Length > 0)
            {
                yield return SayLine(step.Speaker, prompt.Text, prompt.Support, $"{_quest.Id}/{step.Id}");
            }
            // Answer Ekqo in your own words; the cards stand in for speech until the game can
            // listen. The explanation is read out only once per play, so it doesn't repeat.
            SetInstruction(AskTitle, _askedBefore ? null : AskHelp);
            if (!_askedBefore) { yield return English(AskTitle); yield return English(AskHelp); }
            _askedBefore = true;

            var options = Shuffle(_text.Options(_quest.Id, step));
            var sides = ChoiceColumns();
            var cards = new Dictionary<TapOption, VisualElement>();
            var meanings = new Dictionary<TapOption, Label>();
            TapOption picked = null, answer = null;
            var hinted = false;
            foreach (var o in options)
            {
                var card = new VisualElement();
                card.AddToClassList("card");
                card.AddToClassList("card--phrase");
                if (o.Concept != null && PictureView.Has(o.Concept))
                {
                    var pic = new PictureView(o.Concept);
                    pic.AddToClassList("card__picture");
                    card.Add(pic);
                }
                var text = new MixedText(font, "card__text");
                text.SetText(o.Text);
                card.Add(text);
                // What it means, shown by the hint (and after a wrong tap).
                var meaning = Text(o.Support, "card__gloss", "hint", "hidden");
                card.Add(meaning);
                meanings[o] = meaning;
                var option = o;
                card.RegisterCallback<ClickEvent>(_ => picked = option);
                // Every answer has its own hint light: what it means, and how to say it.
                var bulb = new VisualElement();
                bulb.AddToClassList("card__hint");
                var bulbIcon = new IconView(IconView.Kind.Hint) { pickingMode = PickingMode.Ignore };
                bulbIcon.AddToClassList("card__hint-icon");
                bulb.Add(bulbIcon);
                bulb.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();   // a hint is not an answer
                    hinted = true;
                    StopHint();
                    _hintRoutine = StartCoroutine(HowToSay(new List<TapOption> { option }, cards, meanings));
                });
                card.Add(bulb);
                sides[cards.Count % 2].Add(card);
                cards[o] = card;
            }

            // Hint (Q1 ability hint_glow): the light on each answer card says what it means and
            // how to say it, right and wrong ones alike, so the child can answer in their own words.

            while (true)
            {
                picked = null;
                while (picked == null) yield return null;
                answer = picked;
                if (answer.Correct) break;
                // A wrong tap shows what it means, and how to say the right answer.
                StopHint();
                hinted = true;
                cards[answer].AddToClassList("card--wrong");
                meanings[answer].RemoveFromClassList("hidden");
                var right = options.First(o => o.Correct);
                cards[right].AddToClassList("card--glow");
                meanings[right].RemoveFromClassList("hidden");
                yield return English(SpokenSupport(right));
                yield return Speak(step.Speaker, right.Concept != null ? $"word/{right.Concept}" : null, right.Text);
            }
            ShowHint(null);
            foreach (var c in cards.Values) c.RemoveFromClassList("card--glow");

            cards[answer].AddToClassList("card--right");
            _lastAnswer = answer.Text;
            _lastAnswerConcept = answer.Concept;
            var matched = answer.Concept != null ? new List<string> { answer.Concept } : new List<string>();
            _engine.Answer(new AnswerResult { Verdict = Verdict.Correct, Mode = AnswerMode.Tap, Matched = matched, Hinted = hinted });
        }

        /// <summary>Said and shown at the first question (tools/pipeline records them too).</summary>
        public const string AskTitle = "Your turn! Answer Ekqo.";
        public const string AskHelp = "Say your answer out loud, then tap it. Not sure how to say it? Tap the light on an answer.";

        /// <summary>The hint for answers: each one lights up, with its meaning in English and then in Burmese.</summary>
        private IEnumerator HowToSay(List<TapOption> options, Dictionary<TapOption, VisualElement> cards, Dictionary<TapOption, Label> meanings)
        {
            _ekqo.TargetGlow = Mathf.Max(_ekqo.TargetGlow, 0.8f);
            foreach (var o in options)
            {
                meanings[o].RemoveFromClassList("hidden");
                cards[o].AddToClassList("card--glow");
                yield return English(SpokenSupport(o));
                yield return Speak("ekqo", o.Concept != null ? $"word/{o.Concept}" : null, o.Text);
                yield return new WaitForSeconds(0.3f);
                cards[o].RemoveFromClassList("card--glow");
            }
            _hintRoutine = null;
        }

        /// <summary>
        /// An answer's meaning to say aloud. The child's own name is left out ("My name is ..."),
        /// so the sentence can be recorded once for every player.
        /// </summary>
        private string SpokenSupport(TapOption o)
        {
            var s = o.Support ?? "";
            var name = _text.PlayerName;
            return !string.IsNullOrEmpty(name) && s.Contains(name) ? s.Replace(name, "...") : s;
        }

        private IEnumerator Feedback(FeedbackEvent e)
        {
            var step = _quest.Steps.FirstOrDefault(s => s.Id == e.StepId);
            ClearUI();
            if (e.Verdict == Verdict.Correct)
            {
                _ekqo.Happy = 1;
                Burst();
                if (step?.OnSuccess?.Effect == "ekqo_glow_up") yield return Emerge();
            }
            // The child's answer stays in the dialogue box for a moment, like a real reply, and
            // the conversation moves on by itself: no "say it together", no extra tap.
            if (!string.IsNullOrEmpty(_lastAnswer)) ShowBubbleAs(_text.PlayerName, _lastAnswer, null);
            yield return new WaitForSeconds(1.2f);
        }

        private IEnumerator Emerge()
        {
            _ekqo.TargetGlow = 0.8f;
            _bush.Shake = 1;
            var from = _ekqo.Pos;
            for (var t = 0f; t < 1; t += Time.deltaTime * 1.2f)
            {
                _ekqo.Pos = Vector2.Lerp(from, _ekqoOut, Mathf.SmoothStep(0, 1, t));
                yield return null;
            }
            _ekqo.Pos = _ekqoOut;
        }

        // ---------- review ----------

        private IEnumerator Review(ReviewEvent e)
        {
            var words = e.Concepts.Where(c => _text.Word(c).Length > 0 && PictureView.Has(c)).ToList();
            yield return PanelCard(IconView.Kind.WordBook, "Ekqo is sleepy...", "He is forgetting words! Help him remember.", "Listen, then tap the right picture.");
            var outcomes = new List<WordOutcome>();
            foreach (var c in words)
            {
                var others = words.Where(x => x != c).OrderBy(_ => _rng.Next()).Take(2).ToList();
                if (others.Count < 2) others.AddRange(Distractors(c, 2 - others.Count));
                others.Add(c);
                yield return PickPicture(c, Shuffle(others), "Which picture is it? Listen and tap.", _ => { });
                outcomes.Add(new WordOutcome { Concept = c, Heard = true, Tapped = true });
            }
            ClearUI();
            _engine.ReviewDone(outcomes);
        }

        // ---------- end ----------

        private IEnumerator Complete(QuestCompleteEvent e)
        {
            try
            {
                PlayerPrefs.SetString(SaveKey, SaveStore.ToJson(_engine.State));
                PlayerPrefs.Save();
            }
            catch (Exception ex) { Debug.LogWarning($"[Quest] Could not save: {ex.Message}"); }

            ClearUI();
            _ekqo.Sleepy = true;
            // A compact card that fits short, wide screens too (it was cut off at the bottom).
            var panel = new VisualElement();
            panel.AddToClassList("panel");
            panel.AddToClassList("panel--end");
            var jar = new IconView(IconView.Kind.Jar);
            jar.AddToClassList("panel__icon");
            panel.Add(jar);
            panel.Add(Text(CompleteTitle, "panel__title"));
            panel.Add(Text(CompleteText, "panel__text"));
            panel.Add(Text("Words for your word book (tap one to hear it)", "panel__text", "panel__text--small"));
            var chips = new VisualElement();
            chips.AddToClassList("panel__words");
            foreach (var c in _text.EditionQuest(_quest.Id)?.Say ?? new List<string>())
            {
                var chip = new VisualElement();
                chip.AddToClassList("chip");
                var w = new MixedText(font, "chip__text");
                w.SetText(_text.Word(c));
                chip.Add(w);
                chip.Add(Text(_text.Gloss(c), "chip__gloss", "hint"));
                var concept = c;
                chip.RegisterCallback<ClickEvent>(_ => StartCoroutine(Speak("ekqo", $"word/{concept}", _text.Word(concept))));
                chips.Add(chip);
            }
            panel.Add(chips);
            var choice = 0;
            var buttons = new VisualElement();
            buttons.AddToClassList("panel__buttons");
            var again = Text("Play again", "button");
            again.RegisterCallback<ClickEvent>(_ => choice = 1);
            buttons.Add(again);
            var reset = Text("Start over as a new player", "button", "button--quiet");
            reset.RegisterCallback<ClickEvent>(_ => choice = 2);
            buttons.Add(reset);
            panel.Add(buttons);
            _ui.Add(panel);
            Burst();
            StartCoroutine(CompleteVoice());

            while (choice == 0) yield return null;
            if (choice == 2)
            {
                try { PlayerPrefs.DeleteKey(SaveKey); PlayerPrefs.Save(); } catch (Exception) { }
                _restartFresh = true;
            }
        }

        public const string CompleteTitle = "Quest complete!";
        public const string CompleteText = "Ekqo is fast asleep in his glowing jar. Good night!";

        private IEnumerator CompleteVoice()
        {
            yield return English(CompleteTitle);
            yield return English(CompleteText);
        }

        // ---------- screen ----------

        private void BuildScreen()
        {
            var doc = GetComponent<UIDocument>();
            _root = doc.rootVisualElement;
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            _root.style.backgroundColor = Night.Sky;
            var styles = Resources.Load<StyleSheet>("QuestStyles");
            if (styles != null) _root.styleSheets.Add(styles);
            else Debug.LogError("[Quest] Resources/QuestStyles.uss is missing.");

            // Grandma's garden at night, top-down (Resources/Garden.txt and PixelArt.txt).
            var map = PixelMap.Load("Garden", true);
            _world = new PixelWorld(map);
            _root.Add(_world);
            var bushAt = map.Mark("ekqo_bush");
            _ekqoHidden = bushAt + new Vector2(6, 8);     // only his tuft shows over the bush
            _ekqoOut = bushAt + new Vector2(6, -40);      // floating above the bush
            _childStart = map.Mark("door") + new Vector2(0, PixelArt.Tile);
            // The big bush covers two tiles across and two down; the child walks around it.
            var bushTile = map.MarkTile("ekqo_bush");
            for (var dx = 0; dx < 2; dx++)
                for (var dy = 0; dy < 2; dy++) _bushTiles.Add(bushTile + new Vector2Int(dx, dy));
            _focus = map.Mark("focus") + new Vector2(PixelArt.Tile / 2f, PixelArt.Tile / 2f);

            _child = new PixelSprite("child_side");
            _child.style.unityBackgroundImageTintColor = Night.Character;
            _world.Place(_child);
            _ekqo = new EkqoView();
            _world.Place(_ekqo.Halo);
            _world.Place(_ekqo);
            _bush = new BushView(bushAt);
            _world.Place(_bush);

            _fall = new FallingLight();
            _root.Add(_fall);

            _ui = Layer();
            _root.Add(_ui);

            _bubble = new VisualElement();
            _bubble.AddToClassList("bubble");
            _bubbleSpeaker = new MixedText(font, "bubble__speaker");
            _bubbleSpeaker.AddToClassList("bubble__name");
            _bubble.Add(_bubbleSpeaker);
            _bubbleText = new MixedText(font, "bubble__text");
            _bubbleText.AddToClassList("bubble__line");
            _bubble.Add(_bubbleText);
            _bubbleSupport = Text("", "bubble__support", "hint");
            _bubble.Add(_bubbleSupport);
            _root.Add(_bubble);

            _hearButton = RoundButton(IconView.Kind.Speaker, "round--hear");
            _hearButton.RegisterCallback<ClickEvent>(_ => { if (_hearAgain != null) StartCoroutine(_hearAgain()); });
            _root.Add(_hearButton);
            _hintButton = RoundButton(IconView.Kind.Hint, "round--hint");
            _hintButton.RegisterCallback<ClickEvent>(_ =>
            {
                if (_hintRoutine != null) return;   // already helping
                var help = _hint?.Invoke();
                if (help != null) _hintRoutine = StartCoroutine(help);
            });
            _root.Add(_hintButton);
            _nextButton = RoundButton(IconView.Kind.Next, "round--next");
            _nextButton.RegisterCallback<ClickEvent>(_ => _nextPressed = true);
            _root.Add(_nextButton);

            _hintToggle = Text("", "hint-toggle");
            _hintToggle.RegisterCallback<ClickEvent>(_ =>
            {
                _hints = !_hints;
                try { PlayerPrefs.SetInt(HintsKey, _hints ? 1 : 0); PlayerPrefs.Save(); } catch (Exception) { }
                ApplyHints();
            });
            _root.Add(_hintToggle);
            _stamp = Text("loading...", "stamp");
            _stamp.pickingMode = PickingMode.Ignore;
            _root.Add(_stamp);
            ClearUI();
        }

        private void ResetStage()
        {
            _ekqo.Sleepy = false;
            _ekqo.Glow = _ekqo.TargetGlow = 0.12f;
            _ekqo.Pos = _ekqoHidden;
            // The child starts at Grandma's door and walks out in the opening scene.
            _child.Pos = _childStart;
            _child.FaceLeft(false);
            _child.SetSprite("child_down");
            _world.CameraFocus = _childStart + new Vector2(PixelArt.Tile / 2f, PixelArt.Tile / 2f);
            _fall.Progress = -1;
        }

        private void ApplyHints()
        {
            _root.EnableInClassList("no-hints", !_hints);
            _hintToggle.text = _hints ? "English help: on" : "English help: off";
        }

        private void ClearUI()
        {
            _ui.Clear();
            _bubble.AddToClassList("hidden");
            ShowHear(false);
            ShowHint(null);
            _nextButton.AddToClassList("hidden");
            _hearAgain = null;
        }

        private VisualElement Layer()
        {
            var layer = new VisualElement { pickingMode = PickingMode.Ignore };
            layer.AddToClassList("layer");
            if (_ui != null) _ui.Add(layer);
            return layer;
        }

        private static Label Text(string text, params string[] classes)
        {
            var label = new Label(text);
            foreach (var c in classes) label.AddToClassList(c);
            return label;
        }

        private static VisualElement RoundButton(IconView.Kind kind, string modifier)
        {
            var b = new VisualElement();
            b.AddToClassList("round");
            b.AddToClassList(modifier);
            var icon = new IconView(kind);
            icon.AddToClassList("round__icon");
            b.Add(icon);
            return b;
        }

        private void ShowBubble(string speaker, string text, string support) =>
            ShowBubbleAs(speaker != null ? _text.Name(speaker) : "", text, support);

        private void ShowBubbleAs(string name, string text, string support)
        {
            _bubble.RemoveFromClassList("hidden");
            _bubbleSpeaker.SetText(name);
            _bubbleSpeaker.EnableInClassList("hidden", string.IsNullOrEmpty(name));
            _bubbleText.SetText(text);
            _bubbleText.EnableInClassList("hidden", string.IsNullOrEmpty(text));
            _bubbleSupport.text = support ?? "";
            _bubbleSupport.style.display = string.IsNullOrEmpty(support)
                ? new StyleEnum<DisplayStyle>(DisplayStyle.None)
                : new StyleEnum<DisplayStyle>(StyleKeyword.Null);
        }

        /// <summary>Two columns for tap choices, left and right of Ekqo, so he stays in view.</summary>
        private VisualElement[] ChoiceColumns()
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("choices");
            var left = new VisualElement { pickingMode = PickingMode.Ignore };
            var right = new VisualElement { pickingMode = PickingMode.Ignore };
            left.AddToClassList("choices__side");
            right.AddToClassList("choices__side");
            row.Add(left);
            row.Add(right);
            _ui.Add(row);
            return new[] { left, right };
        }

        private void ShowHear(bool on) => _hearButton.EnableInClassList("hidden", !on);

        /// <summary>Shows the hint button (a light) while help is available; null hides it.</summary>
        private void ShowHint(Func<IEnumerator> help)
        {
            if (help == null) StopHint();
            _hint = help;
            _hintButton.EnableInClassList("hidden", help == null);
        }

        /// <summary>Stops a hint that is still talking, when the child answers or the screen changes.</summary>
        private void StopHint()
        {
            if (_hintRoutine == null) return;
            StopCoroutine(_hintRoutine);
            _hintRoutine = null;
            _voice.Stop();
            _talking = false;
        }

        /// <summary>What to do now, for the child, plus an English hint for the grown-up.</summary>
        private VisualElement SetInstruction(string forChild, string hint)
        {
            var box = new VisualElement { pickingMode = PickingMode.Ignore };
            box.AddToClassList("instruction");
            box.Add(Text(forChild, "instruction__main"));
            if (!string.IsNullOrEmpty(hint)) box.Add(Text(hint, "instruction__hint", "hint"));
            _ui.Add(box);
            return box;
        }

        private IEnumerator PanelCard(IconView.Kind icon, string title, string text, string note)
        {
            ClearUI();
            var panel = new VisualElement();
            panel.AddToClassList("panel");
            var i = new IconView(icon);
            i.AddToClassList("panel__icon");
            panel.Add(i);
            panel.Add(Text(title, "panel__title"));
            panel.Add(Text(text, "panel__text"));
            if (!string.IsNullOrEmpty(note)) panel.Add(Text(note, "panel__text"));
            _ui.Add(panel);
            Burst();
            yield return English(title);
            yield return English(text);
            yield return WaitNext();
        }

        private void ShowError(string message)
        {
            ClearUI();
            var panel = new VisualElement();
            panel.AddToClassList("panel");
            panel.Add(Text("Something went wrong", "panel__title"));
            panel.Add(Text(message, "panel__text"));
            _ui.Add(panel);
        }

        // ---------- speaking and waiting ----------

        private bool _talking;

        /// <summary>Shows a character's line in the bubble and plays it.</summary>
        private IEnumerator SayLine(string speaker, string text, string support, string voiceKey)
        {
            ShowBubble(speaker, text, support);
            _hearAgain = () => Speak(speaker, voiceKey, text);
            yield return Speak(speaker, voiceKey, text);
            yield return English(support);
        }

        /// <summary>Reads an English hint aloud when "English help" is on.</summary>
        private IEnumerator English(string text)
        {
            if (_hints && !string.IsNullOrEmpty(text)) yield return _voice.SayEnglish(text);
        }

        private IEnumerator Speak(string speaker, string key, string text)
        {
            if (string.IsNullOrEmpty(text) && key == null) yield break;
            _talking = speaker == "ekqo";
            yield return _voice.Say(key, text, speaker);
            _talking = false;
        }

        /// <summary>Shows ▶ (and 🔊 when there is something to hear again) and waits for ▶.</summary>
        private IEnumerator WaitNext()
        {
            _nextPressed = false;
            _nextButton.RemoveFromClassList("hidden");
            ShowHear(_hearAgain != null);
            while (!_nextPressed) yield return null;
            _nextPressed = false;
            _voice.Stop();
            _nextButton.AddToClassList("hidden");
            ShowHear(false);
        }

        private void Burst() => Burst(_ekqo);

        private void Burst(VisualElement at)
        {
            var rb = _root.worldBound;
            var c = at.worldBound.center;
            if (rb.width <= 0) return;
            _fall.From = _fall.To = new Vector2((c.x - rb.x) / rb.width, (c.y - rb.y) / rb.height);
            StartCoroutine(BurstAnim());
        }

        private IEnumerator BurstAnim()
        {
            for (var t = 1f; t < 1.3f; t += Time.deltaTime * 0.6f) { _fall.Progress = t; yield return null; }
            _fall.Progress = -1;
        }

        private List<T> Shuffle<T>(IEnumerable<T> items) => items.OrderBy(_ => _rng.Next()).ToList();

        private static bool Contains(string text, string word) =>
            text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
