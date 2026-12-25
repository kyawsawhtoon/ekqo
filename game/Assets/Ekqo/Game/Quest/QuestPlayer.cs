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
    /// In Quest 1 the child also says the answer they tap (QuestPlayer.TapAndTalk.cs). Speech
    /// recognition plugs into the say steps later (architecture 4.2).
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed partial class QuestPlayer : MonoBehaviour
    {
        [SerializeField] private string edition = "my";
        [SerializeField] private string questId = "q01";
        [Tooltip("The edition font (Noto Sans Myanmar). Set by Ekqo → Build Quest 1.")]
        [SerializeField] private Font font;
        [Tooltip("Used in the editor, where there is no start page to type a name.")]
        [SerializeField] private string editorPlayerName = "Su";

        private const string SaveKey = "ekqo.save.v1";
        private const string HintsKey = "ekqo.hints";          // English text on screen
        private const string VoiceHintsKey = "ekqo.hints.voice";   // English read aloud
        private const string ScriptKey = "ekqo.script";            // Burmese text on screen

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
        private bool _hints = true;        // English text (meanings, captions) on screen
        private bool _voiceHints = true;   // English read aloud
        private bool _script = true;       // Burmese text on screen (the Burmese voice always plays)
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
        private Label _bubbleSupport, _stamp, _scriptSwitch, _hintSwitch, _voiceSwitch;
        private VisualElement _settings;
        private bool _nextPressed;
        private Func<IEnumerator> _hearAgain;

        // Places in Grandma's garden (map pixels, from Garden.txt).
        private Vector2 _ekqoHidden, _ekqoOut, _childStart, _focus;
        private readonly HashSet<Vector2Int> _bushTiles = new HashSet<Vector2Int>();

        // Chapter 1 (Q2-Q4): the room, the family in it, and Ekqo going along with the child.
        private readonly Dictionary<string, PixelSprite> _npcs = new Dictionary<string, PixelSprite>();
        private readonly HashSet<Vector2Int> _blocked = new HashSet<Vector2Int>();   // where people stand
        private bool _ekqoFollows;
        private bool _night = true;
        private VisualElement _dark;      // the light turned off at bedtime
        private string _speaker;          // who is talking now (their sprite bobs)
        private float _npcHop;            // people hop: everyone laughing, or one being introduced
        private string _hopOnly;          // only this person hops (null: everyone)
        private string _nextQuest;        // "Next quest" on the complete card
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
            try { _voiceHints = PlayerPrefs.GetInt(VoiceHintsKey, 1) == 1; } catch (Exception) { _voiceHints = true; }
            try { _script = PlayerPrefs.GetInt(ScriptKey, 1) == 1; } catch (Exception) { _script = true; }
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

            if (!_bundle.Core.Quests.Any(q => q.Id == questId)) { ShowError($"Quest {questId} is not in the content."); yield break; }
            _locale = _bundle.Edition.Edition?.Locale ?? "my-MM";
            _text = new LineText(_bundle) { PlayerName = PlayerName() };
            yield return _voice.Init(edition, _locale, _cacheBust);
            _stamp.text = $"{stamp} · content {_bundle.Version} · voice {_voice.Mode}";

            while (true)
            {
                // Chapter 1 test (Kyaw, 7 Dec): the chapter map first, or straight on to the next quest.
                if (_nextQuest != null) { questId = _nextQuest; _nextQuest = null; }
                else yield return ChapterMap();
                _quest = _bundle.Core.Quests.FirstOrDefault(q => q.Id == questId);
                if (_quest == null) { ShowError($"Quest {questId} is not in the content."); yield break; }
                var fresh = _restartFresh;
                _restartFresh = false;
                yield return PlayQuest(fresh);
            }
        }

        public const string ChooseQuest = "Choose a quest.";

        /// <summary>
        /// The chapter map: the chapter's quests in order, each one open once the one before it is
        /// done. Done quests can be played again.
        /// </summary>
        private IEnumerator ChapterMap()
        {
            ClearUI();
            SaveSnapshot save = null;
            try { save = SaveStore.FromJson(PlayerPrefs.GetString(SaveKey, "")); } catch (Exception) { save = null; }
            var done = save?.CompletedQuests ?? new List<string>();
            var chapters = _bundle.Core.World.Chapters;
            var chapter = chapters.FirstOrDefault(c => c.Quests.Contains(questId)) ?? chapters.FirstOrDefault();
            if (chapter == null) yield break;
            var panel = new VisualElement();
            panel.AddToClassList("panel");
            panel.AddToClassList("panel--map");
            panel.Add(Text($"Chapter {chapter.Number}: {chapter.Title}", "panel__title"));
            panel.Add(Text(ChooseQuest, "panel__text"));
            string picked = null;
            for (var i = 0; i < chapter.Quests.Count; i++)
            {
                var id = chapter.Quests[i];
                var q = _bundle.Core.Quests.FirstOrDefault(x => x.Id == id);
                if (q == null) continue;
                var open = i == 0 || done.Contains(chapter.Quests[i - 1]);
                var state = done.Contains(id) ? "done, play again" : open ? "play" : "locked";
                var b = Text($"{i + 1}. {q.Title}  ({state})", "button", "map__quest");
                if (!open) b.AddToClassList("map__quest--locked");
                if (done.Contains(id)) b.AddToClassList("map__quest--done");
                var quest = id;
                if (open) b.RegisterCallback<ClickEvent>(_ => picked = quest);
                panel.Add(b);
            }
            _ui.Add(panel);
            yield return English(ChooseQuest);
            while (picked == null) yield return null;
            questId = picked;
            ClearUI();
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
            if (_ekqoFollows && _ekqo != null && _child != null)
            {
                // Ekqo floats along beside the child (Chapter 1, after Q1).
                var target = _child.Pos + new Vector2(24, 28 - _ekqo.Size.y);   // his feet level with the child's
                _ekqo.Pos = Vector2.Lerp(_ekqo.Pos, target, 1 - Mathf.Exp(-dt * 4));
            }
            _npcHop = Mathf.MoveTowards(_npcHop, 0, dt * 0.5f);
            foreach (var kv in _npcs)
            {
                var talking = _voice != null && _voice.Speaking && kv.Key == NpcFor(_speaker);
                var hop = _hopOnly == null || _hopOnly == kv.Key ? Mathf.Abs(Mathf.Sin(_time * 9 + kv.Key.Length)) * 8 * _npcHop : 0;
                var talk = talking ? Mathf.Abs(Mathf.Sin(_time * 12)) * 2 : 0;
                kv.Value.Nudge = new Vector2(0, -Mathf.Round(hop + talk));
            }
            if (_ekqo != null)
            {
                _ekqo.Talk = _voice != null && _voice.Speaking && _talking ? 1 : 0;
                _ekqo.Tick(_time, dt);
            }
            _world?.Layout();
            KeepApart();
            UpdatePointers();
            _fall?.MarkDirtyRepaint();
            // Needs rise with active play only (Q1 has none unlocked yet).
            _engine?.Tick(dt);
        }

        // ---------- one quest ----------

        private IEnumerator PlayQuest(bool fresh)
        {
            SaveSnapshot save = null;
            if (!fresh)
            {
                try { save = SaveStore.FromJson(PlayerPrefs.GetString(SaveKey, "")); } catch (Exception) { save = null; }
            }
            if (save != null) { save.CurrentQuest = null; save.StepIndex = 0; }   // quests restart from the top
            var playedBefore = save != null && save.CompletedQuests.Contains(questId);
            ResetStage();

            _engine = new QuestEngine(_bundle, save);
            _events.Clear();
            _engine.Events += _events.Enqueue;
            _spokeBefore = (_engine.State.Speaking.Answers, _engine.State.Speaking.Spoke);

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
                case CareEvent c: yield return Care(c); break;   // feeding (Q2), the towel (Q3), bedtime (Q4)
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
                case "stage":
                    yield return Grow(step);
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
                        yield return PanelCard(i == "glow_jar" ? IconView.Kind.Jar : IconView.Kind.Page, "A present for Ekqo!", item?.Meaning ?? i, null, ItemSprite(i));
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
                // Chapter 1: Ekqo sits down where the scene goes on (a chair, the bath).
                if (_world.Map.HasMark("ekqo_after"))
                {
                    _ekqoFollows = false;
                    yield return MoveEkqo(EkqoAt("ekqo_after"));
                }
                yield return PanCamera(_focus);
                yield return new WaitForSeconds(0.4f);
                yield break;
            }
            ShowEkqo(true);
            if (!string.IsNullOrEmpty(step.Effect)) yield return Narrate(step, step.Effect);
            else yield return LightFalls(step);
            yield return WaitNext();
        }

        /// <summary>Where Ekqo floats over a named tile of the map: centred, his feet on it.</summary>
        private Vector2 EkqoAt(string mark) =>
            _world.Map.Mark(mark) + new Vector2((PixelArt.Tile - _ekqo.Size.x) / 2f, PixelArt.Tile - _ekqo.Size.y - 2);

        private IEnumerator MoveEkqo(Vector2 to)
        {
            var from = _ekqo.Pos;
            for (var t = 0f; t < 1; t += Time.deltaTime * 1.3f)
            {
                _ekqo.Pos = Vector2.Lerp(from, to, Mathf.SmoothStep(0, 1, t));
                yield return null;
            }
            _ekqo.Pos = to;
        }

        /// <summary>The caption at the top: the Burmese line (when there is one) and its English.</summary>
        private VisualElement Caption(string burmese, string english)
        {
            var caption = new VisualElement { pickingMode = PickingMode.Ignore };
            caption.AddToClassList("caption");
            if (burmese.Length > 0)
            {
                var text = new MixedText(font, "caption__text");
                text.AddToClassList("script");
                text.SetText(burmese);
                caption.Add(text);
            }
            caption.Add(Text(english, "caption__support", burmese.Length > 0 ? "hint" : "caption__support--only"));
            TopStack().Add(caption);
            return caption;
        }

        /// <summary>
        /// A narrated moment (Chapter 1): the narrator tells it in Burmese, then in English, while
        /// it happens on screen (Ekqo's tummy rumbles, bubbles, humming...).
        /// </summary>
        private IEnumerator Narrate(Step step, string effect)
        {
            var line = _text.EditionLine(_quest.Id, step.Id);
            var burmese = line?.Text ?? "";
            var english = line?.Support ?? LineText.CleanMeaning(step.Meaning);
            var caption = Caption(burmese, english);
            StartCoroutine(Effect(effect, step));
            if (burmese.Length > 0)
            {
                _hearAgain = () => Speak("narrator", null, burmese);
                yield return Speak("narrator", null, burmese);
            }
            yield return English(english);
            yield return new WaitForSeconds(0.6f);
            caption.RemoveFromHierarchy();
        }

        private IEnumerator Effect(string effect, Step step)
        {
            switch (effect)
            {
                case "rumble":   // Ekqo's tummy rumbles (Q2)
                    for (var i = 0; i < 3; i++) { _ekqo.Shake = 1; yield return new WaitForSeconds(0.8f); }
                    break;
                case "bath":     // Mom runs the bath (Q3)
                    _hopOnly = "mom"; _npcHop = 0.6f;
                    yield return Floaters("bubble", 6, 2f, _world.Map.HasMark("ekqo_after") ? _world.Map.Mark("ekqo_after") + new Vector2(16, 8) : _ekqo.Pos);
                    break;
                case "bubbles":  // Ekqo goes wild for soap bubbles (Q3)
                    _ekqo.Happy = 1;
                    yield return Floaters("bubble", 16, 3.5f, null);
                    break;
                case "shy":      // Ekqo is shy at dinner (Q4)
                    _ekqo.TargetGlow = 0.45f;
                    yield return new WaitForSeconds(2.5f);
                    _ekqo.TargetGlow = 0.8f;
                    break;
                case "joke":     // everyone laughs at Grandpa's joke (Q4)
                    _hopOnly = null; _npcHop = 1;
                    _ekqo.Happy = 1;
                    yield return new WaitForSeconds(1f);
                    _ekqo.Happy = 1;
                    break;
                case "hum":      // Ekqo hums while he eats (Q4)
                    yield return Floaters("note", 8, 3.5f, null);
                    break;
                case "upside_down":   // and sleeps upside down (Q4)
                    _ekqo.Sleepy = true;
                    for (var t = 0f; t < 1; t += Time.deltaTime * 1.2f)
                    {
                        _ekqo.style.rotate = new Rotate(new Angle(180 * Mathf.SmoothStep(0, 1, t), AngleUnit.Degree));
                        yield return null;
                    }
                    _ekqo.style.rotate = new Rotate(new Angle(180, AngleUnit.Degree));
                    break;
                case "grow":     // all the kind words make Ekqo grow (end of Chapter 1)
                    _ekqo.TargetGlow = 1;
                    var stage = step.Stage ?? _ekqo.Stage + 1;
                    var bigger = EkqoView.SizeAt(stage).x / _ekqo.Size.x;
                    for (var t = 0f; t < 1; t += Time.deltaTime * 0.6f)
                    {
                        _ekqo.Growing = Mathf.Lerp(1, bigger, Mathf.SmoothStep(0, 1, t));
                        yield return null;
                    }
                    _ekqo.SetStage(stage);
                    Burst();
                    break;
            }
        }

        /// <summary>Little sprites (bubbles, music notes) that float up from Ekqo, or from a spot, and fade.</summary>
        private IEnumerator Floaters(string sprite, int count, float seconds, Vector2? at)
        {
            var c = at ?? _ekqo.Pos + _ekqo.Size * 0.5f;
            var list = new List<(PixelSprite s, Vector2 from, float delay, float sway)>();
            for (var i = 0; i < count; i++)
            {
                var s = new PixelSprite(sprite) { Pos = c };
                s.style.visibility = Visibility.Hidden;
                _world.Place(s);
                list.Add((s, c + new Vector2(_rng.Next(-30, 30), _rng.Next(-10, 16)), (float)_rng.NextDouble() * seconds * 0.5f, (float)_rng.NextDouble() * 6));
            }
            for (var t = 0f; t < seconds; t += Time.deltaTime)
            {
                foreach (var (s, from, delay, sway) in list)
                {
                    var k = Mathf.Clamp01((t - delay) / Mathf.Max(0.1f, seconds - delay));
                    s.style.visibility = t < delay ? Visibility.Hidden : Visibility.Visible;
                    s.Pos = from + new Vector2(Mathf.Sin(t * 3 + sway) * 6, -60 * k);
                    s.style.opacity = 1 - k;
                }
                yield return null;
            }
            foreach (var item in list) _world.Unplace(item.s);
        }

        /// <summary>Ekqo grows (a stage step): the narrator says it, he gets bigger, then a card.</summary>
        private IEnumerator Grow(Step step)
        {
            ClearUI();
            yield return Narrate(step, "grow");
            var line = _text.EditionLine(_quest.Id, step.Id);
            yield return PanelCard(IconView.Kind.Page, GrewTitle, line?.Support ?? LineText.CleanMeaning(step.Meaning), null, _ekqo.Portrait, false);
        }

        public const string GrewTitle = "Ekqo grew!";

        /// <summary>
        /// Kyaw (3 Dec): Ekqo stays fully hidden in the bush, with no glow and no tuft showing,
        /// until the child looks into the bush.
        /// </summary>
        private void ShowEkqo(bool show)
        {
            var v = show ? Visibility.Visible : Visibility.Hidden;
            _ekqo.style.visibility = v;
            _ekqo.Halo.style.visibility = v;
        }

        /// <summary>
        /// The light falls into the bush: the camera looks at it, and a narrator tells it in
        /// Burmese (the caption shows the Burmese and the English), then in English.
        /// </summary>
        private IEnumerator LightFalls(Step step, Vector2? landing = null)
        {
            // It lands on the grass (Q1: the dent at the start of the trail), or in the bush.
            var spot = landing ?? _focus;
            yield return PanCamera(spot);
            var line = _text.EditionLine(_quest.Id, step.Id);
            var burmese = line?.Text ?? "";
            var english = line?.Support ?? LineText.CleanMeaning(step.Meaning);
            var caption = Caption(burmese, english);
            yield return new WaitForSeconds(0.4f);
            yield return null;
            var rb = _root.worldBound;
            var target = landing.HasValue || _bush == null ? (Vector2)_world.worldBound.position + _world.ToScreen(spot) : _bush.worldBound.center;
            _fall.From = new Vector2(0.12f, -0.02f);
            _fall.To = new Vector2((target.x - rb.x) / rb.width, (target.y - rb.y) / rb.height);
            for (var t = 0f; t < 1.3f; t += Time.deltaTime * 0.55f)
            {
                _fall.Progress = t;
                if (t > 1 && !landing.HasValue && _bush != null && _bush.Shake < 0.5f) { _bush.Shake = 1; _ekqo.TargetGlow = 0.25f; }
                yield return null;
            }
            _fall.Progress = -1;
            if (burmese.Length > 0) yield return Speak("narrator", null, burmese);
            yield return English(english);
            yield return new WaitForSeconds(0.6f);
            caption.RemoveFromHierarchy();
        }

        // ---------- exploring Grandma's garden ----------
        // Kyaw's playtests: the player taps the ground to walk and taps a thing to walk up to it
        // and look at it. The story never walks the child by itself.

        /// <summary>Said and shown while exploring (tools/pipeline records them too).</summary>
        public const string ExploreTitle = "Explore Grandma's garden!";

        /// <summary>The banner while exploring each place (tools/pipeline records them too).</summary>
        private string ExploreTitleFor(Quest q) => q.Location switch
        {
            "house.kitchen" => "Explore the kitchen!",
            "house.bathroom" => "Explore the bathroom!",
            "house.living_room" => "Explore the living room!",
            _ => ExploreTitle,
        };
        public const string ExploreHelp = "Tap to walk. Tap a sparkle to look at it.";

        private Vector2Int? _tapped;

        public const string TrailTitle = "Follow the trail!";
        public const string TrailHelp = "Look for clues on the ground.";

        /// <summary>
        /// Exploring Grandma's garden, in two parts. First the child looks at things (with a
        /// sparkle) until the light falls. Then the clues: each one shows up when the one before
        /// it has been looked at, from the dent where the light landed to the bush (the goal).
        /// </summary>
        private IEnumerator Explore(Step step)
        {
            var map = _world.Map;
            var tiles = new Dictionary<string, Vector2Int>();
            foreach (var (id, tile) in map.Things) tiles[id] = tile;
            var list = step.Explore.Where(t => tiles.ContainsKey(t.Id)).ToList();
            var goal = list.FirstOrDefault(t => t.Goal);
            var things = list.Where(t => !t.Goal && !t.IsClue).ToList();
            var shown = new HashSet<ExploreThing>();
            var marks = new Dictionary<string, PixelSprite>();      // sparkles over things to look at
            var targets = new Dictionary<string, PixelSprite>();    // what the edge arrows point to
            _sparkles = targets;
            _pointers = new VisualElement { pickingMode = PickingMode.Ignore };
            _pointers.AddToClassList("layer");
            _ui.Add(_pointers);

            Vector2 TileCentre(string id) => new Vector2(tiles[id].x * PixelArt.Tile + PixelArt.Tile / 2f, tiles[id].y * PixelArt.Tile + PixelArt.Tile / 2f);
            void Reveal(ExploreThing t)
            {
                if (!shown.Add(t)) return;
                var tile = tiles[t.Id];
                if (t.IsClue)
                {
                    // A clue is a picture on the ground; the glowing ones stay bright at night.
                    var clue = new PixelSprite(t.Picture) { Pos = new Vector2(tile.x * PixelArt.Tile, tile.y * PixelArt.Tile) };
                    if (!PixelArt.IsLit(t.Picture)) clue.style.unityBackgroundImageTintColor = Night.Character;
                    _world.Place(clue, true);
                    _clueSprites.Add(clue);
                    if (t.Clue == "trail") targets[t.Id] = clue;
                    return;
                }
                var spark = new PixelSprite("sparkle");
                spark.Pos = t == goal && _bush != null
                    ? new Vector2(tile.x * PixelArt.Tile + 22, tile.y * PixelArt.Tile - 14)   // over the middle of the big bush
                    : new Vector2(tile.x * PixelArt.Tile + 10, tile.y * PixelArt.Tile - 12);
                _world.Place(spark);
                marks[t.Id] = spark;
                targets[t.Id] = spark;
            }
            foreach (var t in things) Reveal(t);
            var eventAfter = Mathf.Min(step.EventAfter ?? things.Count, things.Count);   // all of them unless the content says fewer
            var seen = new HashSet<string>();
            var eventDone = false;
            string lookingAt = null;   // the thing whose line is in the dialogue box

            var exploreTitle = ExploreTitleFor(_quest);
            var instruction = SetInstruction(exploreTitle, ExploreHelp);
            StartCoroutine(FadeAway(instruction, BannerSeconds));
            var taps = new VisualElement { pickingMode = PickingMode.Position };
            taps.AddToClassList("layer");
            taps.RegisterCallback<PointerDownEvent>(e => _tapped = TileAtScreen(e.position));
            _ui.Insert(0, taps);
            _tapped = null;
            yield return English(exploreTitle);
            yield return English(ExploreHelp);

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
                foreach (var kv in marks)
                    kv.Value.Nudge = new Vector2(0, Mathf.Round(Mathf.Sin(_time * 4 + kv.Key.Length) * 2));

                // The light falls once every thing has been looked at.
                if (!eventDone && seen.Count >= eventAfter)
                {
                    eventDone = true;
                    yield return new WaitForSeconds(0.6f);
                    PutAway();
                    instruction.RemoveFromHierarchy();
                    var first = list.Where(t => t.IsClue && t.After == null).ToList();
                    // Q1: the light falls. Chapter 1: the narrator tells what happens (a tummy rumble...).
                    if (!string.IsNullOrEmpty(step.Effect)) yield return Narrate(step, step.Effect);
                    else yield return LightFalls(step, first.Count > 0 ? TileCentre(first[0].Id) : (Vector2?)null);
                    foreach (var t in first) Reveal(t);
                    if (first.Count == 0 && goal != null) Reveal(goal);
                    yield return PanCamera(ChildCentre());
                    if (goal == null) yield break;
                    var after = _text.EditionLine(_quest.Id, $"{step.Id}.after_event");
                    var hasTrail = list.Any(t => t.IsClue);
                    instruction = hasTrail ? SetInstruction(TrailTitle, TrailHelp) : SetInstruction(exploreTitle, ExploreHelp);
                    StartCoroutine(FadeAway(instruction, BannerSeconds));
                    if (after != null)
                    {
                        ShowBubbleAs(_text.PlayerName, after.Text, after.Support);
                        lookingAt = "after_event";
                        _hearAgain = () => Speak("child", null, after.Text);
                        ShowHear(true);
                        yield return Speak("child", null, after.Text);
                        yield return English(after.Support);
                    }
                    if (hasTrail) { yield return English(TrailTitle); yield return English(TrailHelp); }
                    _tapped = null;
                }

                if (_tapped == null) { yield return null; continue; }
                var tap = _tapped.Value;
                _tapped = null;

                // Kyaw (2 Dec): a click walks there; a click on a thing walks up to it and looks.
                // Kyaw (15 Dec): the soap's sparkle sits on the mirror above it, and a tap there kept
                // finding the mirror again. A spot still to look at wins, then one tapped right on.
                var thing = list.Where(t => shown.Contains(t) && IsOn(tap, t, tiles[t.Id]))
                    .OrderBy(t => targets.ContainsKey(t.Id) ? 0 : 1)
                    .ThenBy(t => Footprint(t, tiles[t.Id]).Contains(tap) ? 0 : 1)
                    .FirstOrDefault();
                PutAway();
                if (thing == null)
                {
                    if (CanWalk(tap)) yield return WalkTo(new HashSet<Vector2Int> { tap }, false);
                    continue;
                }
                var spots = Footprint(thing, tiles[thing.Id]);
                if (!Near(spots))
                {
                    var arrived = new bool[1];
                    yield return WalkTo(NearTiles(spots), false, arrived);
                    if (!arrived[0]) continue;   // the player clicked somewhere else on the way
                }
                FaceTowards(spots);
                if (marks.TryGetValue(thing.Id, out var sp)) { _world.Unplace(sp); marks.Remove(thing.Id); }
                targets.Remove(thing.Id);
                lookingAt = thing.Id;
                if (thing == goal && _bush != null) { ShowEkqo(true); _bush.Shake = 1; }
                yield return LookAt(step, thing);
                if (thing == goal) break;
                seen.Add(thing.Id);
                // The next clue (or the bush) shows up; a dead end shows nothing new.
                foreach (var next in list.Where(t => t.After == thing.Id)) Reveal(next);
            }
            foreach (var sp in marks.Values) _world.Unplace(sp);
            marks.Clear();
            _sparkles = null;
            _pointers.RemoveFromHierarchy();
            _pointers = null;
            _tapped = null;
            ShowEkqo(true);
            yield return new WaitForSeconds(0.5f);
        }

        /// <summary>The clue pictures on the ground, taken away when the quest starts again.</summary>
        private readonly List<PixelSprite> _clueSprites = new List<PixelSprite>();

        // Kyaw (3 Dec): an arrow at the edge of the screen points to each sparkle that is
        // still to see and off screen.
        private Dictionary<string, PixelSprite> _sparkles;
        private VisualElement _pointers;
        private readonly Dictionary<string, VisualElement> _pointerArrows = new Dictionary<string, VisualElement>();

        private void UpdatePointers()
        {
            if (_sparkles == null || _pointers == null || _pointers.panel == null) return;
            var w = _world.resolvedStyle.width;
            var h = _world.resolvedStyle.height;
            if (float.IsNaN(w) || float.IsNaN(h) || w <= 0 || h <= 0) return;
            foreach (var kv in _pointerArrows)
                if (!_sparkles.ContainsKey(kv.Key) || kv.Value.parent != _pointers) kv.Value.style.display = DisplayStyle.None;
            foreach (var kv in _sparkles)
            {
                var p = _world.ToScreen(kv.Value.Pos + kv.Value.Size * 0.5f);
                const float edge = 8;
                var off = p.x < edge || p.x > w - edge || p.y < edge || p.y > h - edge;
                if (!_pointerArrows.TryGetValue(kv.Key, out var arrow) || arrow.parent != _pointers)
                {
                    arrow = new VisualElement { pickingMode = PickingMode.Ignore };
                    arrow.AddToClassList("pointer");
                    var icon = new IconView(IconView.Kind.Arrow);
                    icon.AddToClassList("pointer__icon");
                    arrow.Add(icon);
                    _pointers.Add(arrow);
                    _pointerArrows[kv.Key] = arrow;
                }
                arrow.style.display = off ? DisplayStyle.Flex : DisplayStyle.None;
                if (!off) continue;
                const float margin = 50, half = 35;
                var c = new Vector2(w / 2, h / 2);
                var d = p - c;
                var t = Mathf.Min(Mathf.Abs(d.x) > 0.01f ? (w / 2 - margin) / Mathf.Abs(d.x) : float.MaxValue,
                                  Mathf.Abs(d.y) > 0.01f ? (h / 2 - margin) / Mathf.Abs(d.y) : float.MaxValue);
                var at = c + d * Mathf.Min(t, 1);
                arrow.style.left = at.x - half;
                arrow.style.top = at.y - half;
                var angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;   // y goes down on screen, like the UI
                arrow.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));
            }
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

        /// <summary>
        /// The tiles a thing covers: the big bush covers two by two, and a table, a bath or a sofa
        /// two side by side (tiles named ..._l and ..._r).
        /// </summary>
        private List<Vector2Int> Footprint(ExploreThing thing, Vector2Int tile)
        {
            if (thing.Goal && _bushTiles.Count > 0) return _bushTiles.ToList();
            var list = new List<Vector2Int> { tile };
            var name = _world.Map.TileAt(tile);
            if (name == null || !(name.EndsWith("_l") || name.EndsWith("_r"))) return list;
            var other = name.Substring(0, name.Length - 2) + (name.EndsWith("_l") ? "_r" : "_l");
            var side = tile + (name.EndsWith("_l") ? Vector2Int.right : Vector2Int.left);
            if (_world.Map.TileAt(side) == other) list.Add(side);
            return list;
        }

        /// <summary>Whether a tapped tile is on the thing, or just above it where its sparkle is.</summary>
        private bool IsOn(Vector2Int tap, ExploreThing thing, Vector2Int tile) =>
            Footprint(thing, tile).Any(t => t == tap || t == tap + new Vector2Int(0, 1));

        /// <summary>Close enough to look: within two tiles (windows are behind a low wall).</summary>
        private bool Near(List<Vector2Int> tiles)
        {
            var c = TileOf(_child.Pos);
            return tiles.Any(t => Mathf.Abs(t.x - c.x) <= 2 && Mathf.Abs(t.y - c.y) <= 2 && (Mathf.Abs(t.x - c.x) + Mathf.Abs(t.y - c.y)) <= 2);
        }

        /// <summary>The walkable tiles close enough to look at a thing (see Near).</summary>
        private HashSet<Vector2Int> NearTiles(List<Vector2Int> tiles)
        {
            var set = new HashSet<Vector2Int>();
            foreach (var t in tiles)
                for (var dx = -2; dx <= 2; dx++)
                    for (var dy = -2; dy <= 2; dy++)
                    {
                        var n = t + new Vector2Int(dx, dy);
                        if (Mathf.Abs(dx) + Mathf.Abs(dy) <= 2 && CanWalk(n)) set.Add(n);
                    }
            return set;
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

        private bool CanWalk(Vector2Int t) => _world.Map.CanWalk(t) && !_bushTiles.Contains(t) && !_blocked.Contains(t);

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
                if (!story && _tapped != null) yield break;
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
                if (cards[choice].ClassListContains("card--wrong")) continue;
                // A wrong tap dims that picture and says the word again; it doesn't light up the
                // right one (that is what the hint is for).
                StopHint();
                firstTry = false;
                cards[choice].AddToClassList("card--wrong");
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
        private TapOption _lastOption;
        private bool _askedBefore;
        private string _usedFor;
        private readonly HashSet<string> _used = new HashSet<string>();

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
            if (_quest.Answers == TapAndTalk) { yield return AskTapAndTalk(step); yield break; }
            // Answer Ekqo in your own words; the cards stand in for speech until the game can
            // listen. The explanation is read out only once per play, so it doesn't repeat.
            // Kyaw (7 Dec): the first time, teach the light bulbs before the child answers.
            // Chapter 1: a step can say what to do ("Ask Grandma for some food for Ekqo.").
            var task = !string.IsNullOrEmpty(step.Task) ? step.Task : AskTitle;
            var lesson = !_askedBefore;
            var instruction = lesson ? SetInstruction(LessonTitle, LessonHelp) : SetInstruction(task, null);
            if (!lesson && !string.IsNullOrEmpty(step.Task) && e.RepeatIndex == 1 && e.Attempt == 1) yield return English(step.Task);
            _askedBefore = true;

            var options = AnswerOptions(step);
            var sides = ChoiceColumns();
            sides[0].parent.EnableInClassList("choices--many", options.Count > 2);
            var cards = new Dictionary<TapOption, VisualElement>();
            var meanings = new Dictionary<TapOption, Label>();
            TapOption picked = null, answer = null;
            var hinted = false;
            var bulbs = new Dictionary<TapOption, VisualElement>();
            foreach (var o in options)
            {
                var card = AnswerCard(o, out var meaning, out var bulb);
                meanings[o] = meaning;
                var option = o;
                card.RegisterCallback<ClickEvent>(_ => picked = option);
                bulb.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();   // a hint is not an answer
                    hinted = true;
                    StopHint();
                    _hintRoutine = StartCoroutine(HowToSay(new List<TapOption> { option }, cards, meanings));
                });
                bulbs[o] = bulb;
                sides[cards.Count % 2].Add(card);
                cards[o] = card;
            }

            // Hint (Q1 ability hint_glow): the light on each answer card says what it means and
            // how to say it, right and wrong ones alike, so the child can answer in their own words.
            if (lesson && bulbs.Count > 0)
            {
                // A big arrow points at the first card's light, which pulses; answers wait until
                // the child has tapped a light and heard it.
                var first = bulbs[options[0]];
                first.AddToClassList("card__hint--teach");
                var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
                arrow.AddToClassList("teach-arrow");
                arrow.Add(new IconView(IconView.Kind.Arrow));
                arrow[0].AddToClassList("teach-arrow__icon");
                first.Add(arrow);
                yield return English(LessonTitle);
                yield return English(LessonHelp);
                while (!hinted)
                {
                    var bob = Mathf.Abs(Mathf.Sin(_time * 5)) * 10;
                    arrow.style.translate = new Translate(-bob, bob);
                    first.style.scale = new Scale(Vector2.one * (1 + 0.08f * Mathf.Sin(_time * 6)));
                    yield return null;
                }
                arrow.RemoveFromHierarchy();
                first.RemoveFromClassList("card__hint--teach");
                first.style.scale = StyleKeyword.Null;
                while (_hintRoutine != null) yield return null;
                instruction.RemoveFromHierarchy();
                instruction = SetInstruction(task, LessonThen);
                if (!string.IsNullOrEmpty(step.Task)) yield return English(step.Task);
                yield return English(LessonThen);
            }
            else if (lesson) { yield return English(task); }

            while (true)
            {
                picked = null;
                while (picked == null) yield return null;
                answer = picked;
                if (answer.Correct) break;
                // Kyaw (2 Dec): a wrong tap must not give the answer away. It only shows (and
                // says) what that answer means, once; the hint lights are there for help.
                if (cards[answer].ClassListContains("card--wrong")) continue;
                StopHint();
                cards[answer].AddToClassList("card--wrong");
                meanings[answer].RemoveFromClassList("hidden");
                yield return English(SpokenSupport(answer));
            }
            ShowHint(null);
            foreach (var c in cards.Values) c.RemoveFromClassList("card--glow");

            cards[answer].AddToClassList("card--right");
            Accept(answer, hinted);
        }

        /// <summary>The answers for a step, in a random order.</summary>
        private List<TapOption> AnswerOptions(Step step)
        {
            var options = Shuffle(_text.Options(_quest.Id, step));
            // A repeated step (wash three parts, introduce three people) doesn't offer a used answer again.
            if (_usedFor != step.Id) { _usedFor = step.Id; _used.Clear(); }
            if (options.Any(o => o.Correct && !_used.Contains(o.Text)))
                options = options.Where(o => !(o.Correct && _used.Contains(o.Text))).ToList();
            return options;
        }

        /// <summary>One answer's card: its picture, its words, its meaning (hidden at first) and its hint light.</summary>
        private VisualElement AnswerCard(TapOption o, out Label meaning, out VisualElement bulb)
        {
            var card = new VisualElement();
            card.AddToClassList("card");
            card.AddToClassList("card--phrase");
            var picture = CardPicture(o);
            if (picture != null) card.Add(picture);
            var text = new MixedText(font, "card__text");
            text.AddToClassList("script");
            text.SetText(o.Text);
            card.Add(text);
            // With the Burmese text off, a pre-reader card shows a speaker: the hint light says it.
            if (picture == null)
            {
                var listen = new IconView(IconView.Kind.Speaker);
                listen.AddToClassList("card__listen");
                listen.AddToClassList("script-alt");
                card.Add(listen);
            }
            // What it means, shown by the hint (and after a wrong tap).
            meaning = Text(o.Support, "card__gloss", "hint", "hidden");
            card.Add(meaning);
            // Every answer has its own hint light: what it means, and how to say it.
            bulb = new VisualElement();
            bulb.AddToClassList("card__hint");
            var bulbIcon = new IconView(IconView.Kind.Hint) { pickingMode = PickingMode.Ignore };
            bulbIcon.AddToClassList("card__hint-icon");
            bulb.Add(bulbIcon);
            card.Add(bulb);
            return card;
        }

        /// <summary>Tells the engine the child's right answer.</summary>
        private void Accept(TapOption answer, bool hinted)
        {
            _used.Add(answer.Text);
            _lastOption = answer;
            _lastAnswer = answer.Text;
            _lastAnswerConcept = answer.Concept;
            var matched = answer.Concept != null ? new List<string> { answer.Concept } : new List<string>();
            _engine.Answer(new AnswerResult { Verdict = Verdict.Correct, Mode = AnswerMode.Tap, Matched = matched, Hinted = hinted });
        }

        /// <summary>Said and shown at the first question (tools/pipeline records them too).</summary>
        public const string AskTitle = "Your turn! Answer Ekqo.";
        public const string AskHelp = "Say your answer out loud, then tap it. Not sure how to say it? Tap the light on an answer.";
        public const string LessonTitle = "Tap the light to hear an answer.";
        public const string LessonHelp = "Every answer has a light. It tells you what the answer means and how to say it.";
        public const string LessonThen = "Now say your answer out loud, then tap it.";

        /// <summary>
        /// The picture on an answer card: the word's own picture, or the one the content names
        /// for an answer that isn't one word (Kyaw, 7 Dec: "Let's play", "Let's eat").
        /// </summary>
        private static VisualElement CardPicture(TapOption o)
        {
            VisualElement pic = null;
            if (o.Concept != null && PictureView.Has(o.Concept)) pic = new PictureView(o.Concept);
            else if (o.Picture != null && PixelArt.Has("pic_" + o.Picture))
            {
                pic = new VisualElement { pickingMode = PickingMode.Ignore };
                PixelArt.Show(pic, "pic_" + o.Picture);
                pic.AddToClassList("pixel-fit");
            }
            pic?.AddToClassList("card__picture");
            return pic;
        }

        /// <summary>The hint for answers: each one lights up, with its meaning in English and then in Burmese.</summary>
        private IEnumerator HowToSay(List<TapOption> options, Dictionary<TapOption, VisualElement> cards, Dictionary<TapOption, Label> meanings, string speaker = "child")
        {
            _ekqo.TargetGlow = Mathf.Max(_ekqo.TargetGlow, 0.8f);
            foreach (var o in options)
            {
                meanings[o].RemoveFromClassList("hidden");
                cards[o].AddToClassList("card--glow");
                yield return English(SpokenSupport(o));
                // The child's own answer: Ekqo's mouth stays still (Kyaw, 15 Dec).
                yield return Speak(speaker, o.Concept != null ? $"word/{o.Concept}" : null, o.Spoken);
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
            if (e.Verdict != Verdict.Correct || step == null) yield break;
            React(step, _lastOption);
            // Chapter 1: Grandma says "Here you go!", Ekqo giggles when washed...
            var line = _text.EditionLine(_quest.Id, step.Id);
            if (!string.IsNullOrEmpty(line?.Reply))
            {
                yield return SayLine(step.Speaker, line.Reply, line.ReplySupport, null);
                yield return new WaitForSeconds(0.6f);
            }
        }

        /// <summary>What happens on screen after a right answer in Chapter 1.</summary>
        private void React(Step step, TapOption answer)
        {
            // Washing (Q3): some mud comes off, with a few bubbles.
            if (step.Expects?.Pattern == "pat.lets_wash")
            {
                _ekqo.Mud = Mathf.Max(0, _ekqo.Mud - 0.34f);
                _ekqo.Happy = 1;
                StartCoroutine(Floaters("bubble", 5, 1.6f, null));
            }
            // Introducing (Q4): the person waves (hops).
            var who = answer?.Picture switch { "mother" => "mom", "father" => "dad", "grandma" => "grandma", "grandpa" => "grandpa", _ => null };
            if (who != null && _npcs.ContainsKey(who)) { _hopOnly = who; _npcHop = 1; }
        }

        // ---------- care (Chapter 1): feeding, the towel, bedtime ----------

        /// <summary>
        /// A care moment: picture cards for what the child can do (foods, the towel, the bed and the
        /// lamp). Ekqo answers each one in Burmese, and it ends once every needed one is done.
        /// </summary>
        private IEnumerator Care(CareEvent c)
        {
            var step = _quest.Steps.FirstOrDefault(x => x.Id == c.StepId);
            var choices = step?.Choices ?? new List<CareChoice>();
            if (choices.Count == 0) { _engine.CareDone(c.Action); yield break; }
            ClearUI();
            // Bedtime: off to the bedroom, Ekqo floating along.
            if (_world.Map.HasMark("bedside"))
            {
                _ekqoFollows = true;
                yield return WalkTo(new HashSet<Vector2Int> { _world.Map.MarkTile("bedside") }, true);
                Face(Vector2Int.left);
            }
            var task = !string.IsNullOrEmpty(step.Task) ? step.Task : "Look after Ekqo.";
            SetInstruction(task, null);
            yield return English(task);
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("choices-row");
            _ui.Add(row);
            var cards = new Dictionary<string, VisualElement>();
            CareChoice picked = null;
            foreach (var ch in choices)
            {
                var card = new VisualElement();
                card.AddToClassList("card");
                var pic = CardPicture(new TapOption { Concept = ch.Concept, Picture = ch.Picture });
                if (pic != null) card.Add(pic);
                card.Add(Text(ch.Meaning, "card__gloss", "hint"));
                var choice = ch;
                card.RegisterCallback<ClickEvent>(_ => picked = choice);
                row.Add(card);
                cards[ch.Id] = card;
            }
            var need = choices.Any(x => x.Need) ? choices.Where(x => x.Need).Select(x => x.Id).ToList() : choices.Select(x => x.Id).ToList();
            var done = new HashSet<string>();
            while (!need.All(done.Contains))
            {
                picked = null;
                while (picked == null) yield return null;
                var ch = picked;
                if (done.Contains(ch.Id)) continue;
                done.Add(ch.Id);
                cards[ch.Id].AddToClassList("card--right");
                cards[ch.Id].SetEnabled(false);
                yield return CareReact(ch);
                var line = _text.EditionLine(_quest.Id, $"{step.Id}.{ch.Id}");
                if (!string.IsNullOrEmpty(line?.Text))
                {
                    yield return SayLine("ekqo", line.Text, line.Support, null);
                    yield return new WaitForSeconds(0.4f);
                }
                if (ch.React == "spicy") _ekqo.style.unityBackgroundImageTintColor = Color.white;
            }
            yield return new WaitForSeconds(0.6f);
            ClearUI();
            _engine.CareDone(c.Action);
        }

        private IEnumerator CareReact(CareChoice ch)
        {
            switch (ch.React)
            {
                case "tasty":
                    _ekqo.Happy = 1;
                    Burst();
                    break;
                case "love":     // his favourite: sour, and he wants more
                    _ekqo.Happy = 1;
                    _ekqo.TargetGlow = 1;
                    Burst();
                    StartCoroutine(Floaters("sparkle", 6, 1.8f, null));
                    break;
                case "spicy":    // his glow turns red
                    _ekqo.Shake = 1;
                    _ekqo.style.unityBackgroundImageTintColor = new Color(1f, 0.55f, 0.5f);
                    break;
                case "dry":
                    for (var t = 0f; t < 1; t += Time.deltaTime) { _ekqo.Mud = Mathf.Min(_ekqo.Mud, 1 - t); yield return null; }
                    _ekqo.Mud = 0;
                    _ekqo.Happy = 1;
                    Burst();
                    break;
                case "bed":
                    _ekqoFollows = false;
                    _ekqo.Sleepy = true;
                    if (_world.Map.HasMark("ekqo_bed")) yield return MoveEkqo(EkqoAt("ekqo_bed"));
                    break;
                case "lamp":
                    for (var t = 0f; t < 1; t += Time.deltaTime * 1.5f) { _dark.style.opacity = t; yield return null; }
                    _dark.style.opacity = 1;
                    break;
            }
        }

        private IEnumerator Emerge()
        {
            _ekqo.TargetGlow = 0.8f;
            if (_bush == null) yield break;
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
            panel.Add(PanelIcon(IconView.Kind.Jar, ItemSprite(_quest.Rewards.FirstOrDefault())));
            panel.Add(Text(CompleteTitle, "panel__title"));
            panel.Add(Text(CompleteTextFor(_quest.Id), "panel__text"));
            panel.Add(Text("Words for your word book (tap one to hear it)", "panel__text", "panel__text--small"));
            var chips = new VisualElement();
            chips.AddToClassList("panel__words");
            foreach (var c in _text.EditionQuest(_quest.Id)?.Say ?? new List<string>())
            {
                var chip = new VisualElement();
                chip.AddToClassList("chip");
                var w = new MixedText(font, "chip__text");
                w.AddToClassList("script");
                w.SetText(_text.Word(c));
                chip.Add(w);
                chip.Add(Text(_text.Gloss(c), "chip__gloss", "hint"));
                var concept = c;
                chip.RegisterCallback<ClickEvent>(_ => StartCoroutine(Speak("child", $"word/{concept}", _text.Word(concept))));
                chips.Add(chip);
            }
            panel.Add(chips);
            // For the grown-up (and the MVP test): how often the child really spoke.
            var answers = _engine.State.Speaking.Answers - _spokeBefore.answers;
            if (answers > 0)
                panel.Add(Text($"Spoke out loud: {_engine.State.Speaking.Spoke - _spokeBefore.spoke} of {answers} answers", "panel__text", "panel__text--small"));
            var choice = 0;
            var buttons = new VisualElement();
            buttons.AddToClassList("panel__buttons");
            // Chapter 1 test: straight on to the next quest, or back to the chapter map.
            var chapter = _bundle.Core.World.Chapters.FirstOrDefault(c => c.Quests.Contains(_quest.Id));
            var at = chapter?.Quests.IndexOf(_quest.Id) ?? -1;
            var next = chapter != null && at >= 0 && at + 1 < chapter.Quests.Count ? chapter.Quests[at + 1] : null;
            if (next != null && _bundle.Core.Quests.Any(q => q.Id == next))
            {
                var go = Text("Next quest", "button");
                go.RegisterCallback<ClickEvent>(_ => choice = 3);
                buttons.Add(go);
            }
            var map = Text("Chapter map", "button");
            map.RegisterCallback<ClickEvent>(_ => choice = 1);
            buttons.Add(map);
            var reset = Text("Start over as a new player", "button", "button--quiet");
            reset.RegisterCallback<ClickEvent>(_ => choice = 2);
            buttons.Add(reset);
            panel.Add(buttons);
            _ui.Add(panel);
            Burst();
            StartCoroutine(CompleteVoice());

            while (choice == 0) yield return null;
            _voice.Stop();
            if (choice == 3) _nextQuest = next;
            if (choice == 2)
            {
                try { PlayerPrefs.DeleteKey(SaveKey); PlayerPrefs.Save(); } catch (Exception) { }
                _restartFresh = true;
            }
        }

        public const string CompleteTitle = "Quest complete!";
        public const string CompleteText = "Ekqo is fast asleep in his glowing jar. Good night!";

        /// <summary>What the complete card says for each quest (tools/pipeline records them too).</summary>
        private static string CompleteTextFor(string quest) => quest switch
        {
            "q02" => "Ekqo's tummy is full, and he has his own little bowl!",
            "q03" => "Ekqo is clean and shiny, and he loves bubbles!",
            "q04" => "Ekqo met the whole family, and he grew! Chapter 1 complete!",
            _ => CompleteText,
        };

        private IEnumerator CompleteVoice()
        {
            yield return English(CompleteTitle);
            yield return English(CompleteTextFor(_quest.Id));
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

            // The world (the place's map) is made for each quest in SetUpStage; it goes under all this.
            _child = new PixelSprite("child_side");
            _ekqo = new EkqoView();
            // Bedtime (Q4): the light goes off over the room, not over the buttons.
            _dark = new VisualElement { pickingMode = PickingMode.Ignore };
            _dark.AddToClassList("layer");
            _dark.style.backgroundColor = new Color(0.03f, 0.03f, 0.12f, 0.62f);
            _dark.style.opacity = 0;
            _root.Add(_dark);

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
            _bubbleText.AddToClassList("script");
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

            // Kyaw (3 Dec): the switches sit behind a cogwheel in the top-right corner.
            var gear = RoundButton(IconView.Kind.Gear, "round--gear");
            gear.RegisterCallback<ClickEvent>(_ => _settings.ToggleInClassList("hidden"));
            _root.Add(gear);
            _settings = new VisualElement();
            _settings.AddToClassList("settings");
            _settings.AddToClassList("hidden");
            _settings.Add(Text("Settings", "settings__title"));
            _scriptSwitch = Switch(() => { _script = !_script; Save(ScriptKey, _script); });
            _hintSwitch = Switch(() => { _hints = !_hints; Save(HintsKey, _hints); });
            _voiceSwitch = Switch(() => { _voiceHints = !_voiceHints; if (!_voiceHints) _voice.Stop(); Save(VoiceHintsKey, _voiceHints); });
            var done = Text("Done", "button", "settings__done");
            done.RegisterCallback<ClickEvent>(_ => _settings.AddToClassList("hidden"));
            _settings.Add(done);
            _root.Add(_settings);
            _stamp = Text("loading...", "stamp");
            _stamp.pickingMode = PickingMode.Ignore;
            _root.Add(_stamp);
            ClearUI();
        }

        /// <summary>Which map a quest's place uses (Resources/*.txt).</summary>
        private static string MapFor(Quest q) => q.Location switch
        {
            "house.kitchen" => "Kitchen",
            "house.bathroom" => "Bathroom",
            "house.living_room" => "LivingRoom",
            _ => "Garden",
        };

        /// <summary>The family members who can stand in a room (a mark of the same name in the map).</summary>
        private static readonly string[] People = { "grandma", "grandpa", "mom", "dad" };
        private static string NpcFor(string speaker) => speaker == "parent" ? "mom" : speaker;
        private static readonly Color Indoors = new Color(0.17f, 0.12f, 0.10f);

        /// <summary>Makes the world for this quest's place: the map, the child, Ekqo, the bush, the family.</summary>
        private void SetUpStage()
        {
            _night = _quest.TimeOfDay == "night";
            var map = PixelMap.Load(MapFor(_quest), _night);
            _world?.RemoveFromHierarchy();
            _world = new PixelWorld(map);
            _root.Insert(0, _world);
            _root.style.backgroundColor = _night ? Night.Sky : Indoors;
            _sparkles = null;
            _bushTiles.Clear();
            _blocked.Clear();
            _npcs.Clear();

            _child.style.unityBackgroundImageTintColor = _night ? Night.Character : Color.white;
            _world.Place(_child);
            _world.Place(_ekqo.Halo);
            _world.Place(_ekqo);
            _bush = null;
            if (map.HasMark("ekqo_bush"))
            {
                // Grandma's garden (Q1): Ekqo hides in the big bush.
                var bushAt = map.Mark("ekqo_bush");
                var left = (bushAt.x + 28) - _ekqo.Size.x / 2f;                    // the middle of the bush
                _ekqoHidden = new Vector2(left, bushAt.y + 6);                     // only his tuft shows over the bush
                _ekqoOut = new Vector2(left, bushAt.y + 13 - _ekqo.Size.y);        // sitting on top of the bush
                // The big bush covers two tiles across and two down; the child walks around it.
                var bushTile = map.MarkTile("ekqo_bush");
                for (var dx = 0; dx < 2; dx++)
                    for (var dy = 0; dy < 2; dy++) _bushTiles.Add(bushTile + new Vector2Int(dx, dy));
                _bush = new BushView(bushAt);
                _world.Place(_bush);
            }
            foreach (var who in People)
            {
                if (!map.HasMark(who)) continue;
                var npc = new PixelSprite(who);
                npc.Pos = map.Mark(who) + new Vector2((PixelArt.Tile - npc.Size.x) / 2f, PixelArt.Tile - npc.Size.y);
                _world.Place(npc);
                _npcs[who] = npc;
                _blocked.Add(map.MarkTile(who));
            }
            _childStart = map.HasMark("start") ? map.Mark("start") : map.Mark("door") + new Vector2(0, PixelArt.Tile);
            _focus = map.Mark("focus") + new Vector2(PixelArt.Tile / 2f, PixelArt.Tile / 2f);
        }

        private void ResetStage()
        {
            _clueSprites.Clear();
            // He is as big as the story has him at the start of this quest, also when it is played again.
            _ekqo.SetStage(QuestEngine.StageAtStart(_bundle, _quest.Id));
            SetUpStage();
            _dark.style.opacity = 0;
            _npcHop = 0;
            _hopOnly = null;
            _usedFor = null;
            _ekqo.Sleepy = false;
            _ekqo.Shake = 0;
            _ekqo.style.rotate = new Rotate(new Angle(0, AngleUnit.Degree));
            _ekqo.style.unityBackgroundImageTintColor = Color.white;
            // He stays muddy until his bath (Q3).
            _ekqo.Mud = string.CompareOrdinal(_quest.Id, "q03") <= 0 ? 1 : 0;
            if (_bush != null)
            {
                // Q1: hidden in the bush, dim, until the child finds him and says hello.
                _ekqoFollows = false;
                _ekqo.Glow = _ekqo.TargetGlow = 0.12f;
                _ekqo.Pos = _ekqoHidden;
                ShowEkqo(false);
            }
            else
            {
                // After Q1, Ekqo goes everywhere with the child.
                _ekqo.Glow = _ekqo.TargetGlow = 0.8f;
                _ekqo.Pos = _world.Map.HasMark("ekqo") ? EkqoAt("ekqo") : _childStart;
                _ekqoFollows = true;
                ShowEkqo(true);
            }
            // The child starts at the door (or the map's start) and walks from there.
            _child.Pos = _childStart;
            _child.FaceLeft(false);
            _child.SetSprite("child_down");
            _world.CameraFocus = _childStart + new Vector2(PixelArt.Tile / 2f, PixelArt.Tile / 2f);
            _fall.Progress = -1;
        }

        private void ApplyHints()
        {
            _root.EnableInClassList("no-hints", !_hints);
            _root.EnableInClassList("no-script", !_script);
            Show(_scriptSwitch, "Burmese text", _script);
            Show(_hintSwitch, "English text", _hints);
            Show(_voiceSwitch, "English voice", _voiceHints);
        }

        private static void Show(Label s, string name, bool on)
        {
            s.text = $"{name}: {(on ? "on" : "off")}";
            s.EnableInClassList("switch--off", !on);
        }

        /// <summary>One on/off row in the settings box.</summary>
        private Label Switch(Action flip)
        {
            var row = Text("", "switch");
            row.RegisterCallback<ClickEvent>(_ => { flip(); ApplyHints(); });
            _settings.Add(row);
            return row;
        }

        private static void Save(string key, bool on)
        {
            try { PlayerPrefs.SetInt(key, on ? 1 : 0); PlayerPrefs.Save(); } catch (Exception) { }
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
            // Long lines get a smaller size, so the box doesn't grow up into the choices.
            _bubble.EnableInClassList("bubble--long", (text?.Length ?? 0) > LongLine);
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

        // ---------- keeping text boxes apart (Kyaw, 12 Dec) ----------

        /// <summary>Lines longer than this (in characters) use the smaller dialogue text.</summary>
        private const int LongLine = 48;

        private VisualElement _top;

        /// <summary>The column at the top for instructions and captions: they stack, never overlap.</summary>
        private VisualElement TopStack()
        {
            if (_top == null || _top.parent != _ui)
            {
                _top = new VisualElement { pickingMode = PickingMode.Ignore };
                _top.AddToClassList("top-stack");
                _ui.Add(_top);
            }
            return _top;
        }

        /// <summary>
        /// Every frame: the choices sit between the top stack and the dialogue box, and anything
        /// too big for its space (long Burmese, many cards, a small tablet) is scaled down to fit.
        /// </summary>
        private void KeepApart()
        {
            if (_ui == null || _root == null || _bubble == null) return;
            var h = _root.layout.height;
            if (float.IsNaN(h) || h < 10) return;
            var top = 0.14f * h;
            if (_top != null && _top.parent == _ui && _top.childCount > 0 && !float.IsNaN(_top.layout.yMax))
                top = Mathf.Max(top, _top.layout.yMax + 10);
            // Clear of the light and hear buttons in the bottom corners, and of the dialogue box.
            var bottom = 0.30f * h;
            var bubbleShown = !_bubble.ClassListContains("hidden") && _bubble.resolvedStyle.display != DisplayStyle.None && !float.IsNaN(_bubble.layout.yMin);
            if (bubbleShown)
            {
                // The name tag sticks out above the box.
                var boxTop = _bubble.layout.yMin;
                if (!_bubbleSpeaker.ClassListContains("hidden") && !float.IsNaN(_bubbleSpeaker.layout.yMin))
                    boxTop += Mathf.Min(0, _bubbleSpeaker.layout.yMin);
                bottom = Mathf.Max(bottom, h - boxTop + 12);
            }
            foreach (var child in _ui.Children())
            {
                if (child.ClassListContains("choices"))
                {
                    Place(child, top, bottom);
                    // Each side column is as tall as its cards (it isn't stretched), so the
                    // cards are measured against the whole choices area instead.
                    foreach (var side in child.Children()) FitContent(side, side.layout.width, child.layout.height);
                }
                else if (child.ClassListContains("choices-row"))
                {
                    Place(child, top, bottom);
                    FitContent(child, child.layout.width, child.layout.height);
                }
                else if (child.ClassListContains("panel") && !child.ClassListContains("panel--end"))
                {
                    // Panels grow downwards from their top: shrink one that would run off the screen.
                    var room = h - 0.02f * h - child.layout.yMin;
                    if (bubbleShown) room = Mathf.Min(room, _bubble.layout.yMin - 12 - child.layout.yMin);
                    SetScale(child, Fit(child.layout.width, child.layout.height, child.layout.width, room));
                }
            }
        }

        private static void Place(VisualElement e, float top, float bottom)
        {
            if (Mathf.Abs(e.resolvedStyle.top - top) > 0.5f) e.style.top = top;
            if (Mathf.Abs(e.resolvedStyle.bottom - bottom) > 0.5f) e.style.bottom = bottom;
        }

        /// <summary>Scales a box down (around its centre) until all its children fit inside it.</summary>
        private static void FitContent(VisualElement box, float haveW, float haveH)
        {
            if (box.childCount == 0 || float.IsNaN(haveW + haveH)) return;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var c in box.Children())
            {
                if (c.resolvedStyle.display == DisplayStyle.None || float.IsNaN(c.layout.width)) continue;
                var m = c.resolvedStyle;
                minX = Mathf.Min(minX, c.layout.xMin - m.marginLeft);
                maxX = Mathf.Max(maxX, c.layout.xMax + m.marginRight);
                minY = Mathf.Min(minY, c.layout.yMin - m.marginTop);
                maxY = Mathf.Max(maxY, c.layout.yMax + m.marginBottom);
            }
            if (maxX < minX) return;
            SetScale(box, Fit(maxX - minX, maxY - minY, haveW, haveH));
        }

        private static float Fit(float needW, float needH, float haveW, float haveH)
        {
            if (float.IsNaN(needW + needH + haveW + haveH)) return 1;
            if (needW <= 0 || needH <= 0 || haveW <= 0 || haveH <= 0) return 1;
            return Mathf.Clamp(Mathf.Min(haveW / needW, haveH / needH), 0.4f, 1);
        }

        private static void SetScale(VisualElement e, float s)
        {
            if (Mathf.Abs(e.resolvedStyle.scale.value.x - s) < 0.005f) return;
            e.style.scale = new Scale(new Vector3(s, s, 1));
        }

        /// <summary>What to do now, for the child, plus an English hint for the grown-up.</summary>
        private VisualElement SetInstruction(string forChild, string hint)
        {
            var box = new VisualElement { pickingMode = PickingMode.Ignore };
            box.AddToClassList("instruction");
            box.Add(Text(forChild, "instruction__main"));
            if (!string.IsNullOrEmpty(hint)) box.Add(Text(hint, "instruction__hint", "hint"));
            // Kyaw (7 Dec): taps go through the banner to the garden behind it.
            box.Query<VisualElement>().ForEach(v => v.pickingMode = PickingMode.Ignore);
            TopStack().Add(box);
            return box;
        }

        /// <summary>Kyaw (7 Dec): the garden banners show for a few seconds, then fade away.</summary>
        private const float BannerSeconds = 5f;

        private IEnumerator FadeAway(VisualElement box, float after)
        {
            yield return new WaitForSeconds(after);
            for (var t = 0f; t < 1 && box.parent != null; t += Time.deltaTime / 0.6f)
            {
                box.style.opacity = 1 - t;
                yield return null;
            }
            box.RemoveFromHierarchy();
        }

        private IEnumerator PanelCard(IconView.Kind icon, string title, string text, string note, string sprite = null, bool sayText = true)
        {
            ClearUI();
            var panel = new VisualElement();
            panel.AddToClassList("panel");
            panel.Add(PanelIcon(icon, sprite));
            panel.Add(Text(title, "panel__title"));
            panel.Add(Text(text, "panel__text"));
            if (!string.IsNullOrEmpty(note)) panel.Add(Text(note, "panel__text"));
            _ui.Add(panel);
            Burst();
            yield return English(title);
            if (sayText) yield return English(text);
            yield return WaitNext();
        }

        /// <summary>A panel's picture: a pixel sprite when there is one, else a drawn icon.</summary>
        private static VisualElement PanelIcon(IconView.Kind icon, string sprite)
        {
            VisualElement i;
            if (sprite != null && PixelArt.Has(sprite))
            {
                i = new VisualElement { pickingMode = PickingMode.Ignore };
                PixelArt.Show(i, sprite);
                i.AddToClassList("pixel-fit");
            }
            else i = new IconView(icon);
            i.AddToClassList("panel__icon");
            return i;
        }

        /// <summary>The picture for a reward item (Chapter 1).</summary>
        private static string ItemSprite(string item) => item switch
        {
            "ekqo_bowl" => "item_bowl",
            "bubble_toy" => "item_bubble_toy",
            "badge_ch1" => "item_badge",
            "outfit_ch1" => "item_outfit",
            _ => null,
        };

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

        /// <summary>Reads English help aloud when "English voice" is on.</summary>
        private IEnumerator English(string text)
        {
            if (_voiceHints && !string.IsNullOrEmpty(text)) yield return _voice.SayEnglish(text);
        }

        private IEnumerator Speak(string speaker, string key, string text)
        {
            if (string.IsNullOrEmpty(text) && key == null) yield break;
            _talking = speaker == "ekqo";
            _speaker = speaker;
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
