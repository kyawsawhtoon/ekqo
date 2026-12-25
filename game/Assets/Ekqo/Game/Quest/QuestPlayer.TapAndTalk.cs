using System.Collections;
using System.Collections.Generic;
using Ekqo.Core.Content;
using Ekqo.Core.Engine;
using Ekqo.Speech;
using UnityEngine;
using UnityEngine.UIElements;

namespace Ekqo.Game
{
    /// <summary>
    /// Tap-and-talk answers (Kyaw, 25 Dec), for quests with "answers: tap_and_talk". A narrator,
    /// not Ekqo, names each answer. The child taps one, which starts the microphone, and says it.
    /// Any voice-like sound counts: the tap already tells the game which answer the child means.
    /// </summary>
    public sealed partial class QuestPlayer
    {
        private const string TapAndTalk = "tap_and_talk";

        /// <summary>Said and shown at the questions (tools/pipeline records them too).</summary>
        public const string TalkTitle = "Tap your answer, then say it!";
        public const string TalkHelp = "Not sure how to say it? Tap the light on an answer.";

        private const float QuietSeconds = 5;      // no voice for this long: Ekqo helps, or the tap is enough
        private const float OpeningSeconds = 10;   // the browser is still asking for the microphone

        private readonly MicService _mic = new MicService();
        private (int answers, int spoke) _spokeBefore;   // when this quest started
        private bool _talkedBefore;

        private void OnDisable() => _mic.Stop();

        private IEnumerator AskTapAndTalk(Step step)
        {
            SetInstruction(!string.IsNullOrEmpty(step.Task) ? step.Task : TalkTitle, _talkedBefore ? null : TalkHelp);

            var options = AnswerOptions(step);
            var sides = ChoiceColumns();
            sides[0].parent.EnableInClassList("choices--many", options.Count > 2);
            var cards = new Dictionary<TapOption, VisualElement>();
            var meanings = new Dictionary<TapOption, Label>();
            TapOption picked = null;
            VisualElement naming = null;       // the card that bounces while the narrator names it
            var hinted = false;
            var stopped = false;               // the child asked for a hint instead of speaking
            foreach (var o in options)
            {
                var option = o;
                var card = AnswerCard(o, out var meaning, out var bulb);
                card.RegisterCallback<ClickEvent>(_ => { if (!card.ClassListContains("card--wrong")) picked = option; });
                bulb.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();   // a hint is not an answer
                    if (_mic.State == MicState.Hearing) return;
                    hinted = stopped = true;
                    picked = null;
                    naming = null;
                    _mic.Stop();             // or it would hear the hint
                    StopHint();
                    foreach (var c in cards.Values) c.RemoveFromClassList("card--glow");
                    _hintRoutine = StartCoroutine(HowToSay(new List<TapOption> { option }, cards, meanings, "narrator"));
                });
                sides[cards.Count % 2].Add(card);
                cards[o] = card;
                meanings[o] = meaning;
            }

            IEnumerator NameAnswers()
            {
                if (!_talkedBefore) { yield return English(TalkTitle); _talkedBefore = true; }
                foreach (var o in options)
                {
                    naming = cards[o];
                    yield return Speak("narrator", null, o.Spoken);
                    naming = null;
                    yield return new WaitForSeconds(0.25f);
                }
                _hintRoutine = null;
            }

            void Choose(TapOption chosen)
            {
                foreach (var kv in cards)
                {
                    kv.Value.EnableInClassList("card--chosen", kv.Key == chosen);
                    kv.Value.EnableInClassList("card--faded", chosen != null && kv.Key != chosen);
                }
            }

            _hintRoutine = StartCoroutine(NameAnswers());
            var ring = new ListenRing();
            TapOption answer;
            while (true)
            {
                // The child can tap at any time, also while the narrator is still talking.
                while (picked == null)
                {
                    foreach (var card in cards.Values)
                        card.style.translate = new Translate(0, card == naming ? -Mathf.Abs(Mathf.Sin(_time * 7)) * 16 : 0);
                    yield return null;
                }
                answer = picked;
                picked = null;
                stopped = false;
                naming = null;
                StopHint();
                foreach (var card in cards.Values)
                {
                    card.style.translate = StyleKeyword.Null;
                    card.RemoveFromClassList("card--glow");
                }
                Choose(answer);

                // Listen; if it stays quiet, Ekqo says the answer and listens once more.
                var glow = _ekqo.TargetGlow;
                var state = MicState.Idle;
                var turn = 1;
                for (; turn <= 2; turn++)
                {
                    if (turn == 2)
                    {
                        _hintRoutine = StartCoroutine(HintThen(Speak("ekqo", null, answer.Spoken)));
                        while (_hintRoutine != null && picked == null && !stopped) yield return null;
                        if (picked == answer) picked = null;   // ready to speak: no need to hear the rest
                        if (picked != null || stopped) break;
                        StopHint();
                    }
                    _mic.Listen(QuietSeconds);
                    cards[answer].Add(ring);
                    var since = Time.realtimeSinceStartup;
                    while (!stopped)
                    {
                        state = _mic.State;
                        if (state == MicState.Heard || state == MicState.Quiet || state == MicState.Unavailable) break;
                        if (state == MicState.Opening && Time.realtimeSinceStartup - since > OpeningSeconds) break;
                        // Another picture changes the answer, until the child has started to speak.
                        if (state == MicState.Hearing || picked == answer) picked = null;
                        if (picked != null) break;
                        ring.Show(state == MicState.Opening ? 0 : _mic.Level, _time);
                        if (state == MicState.Hearing)
                        {
                            // Speaking is worth it: Ekqo lights up as long as he hears the child.
                            _ekqo.TargetGlow = 1.6f;
                            _ekqo.Glow = Mathf.MoveTowards(_ekqo.Glow, 1.6f, Time.deltaTime * 2.5f);
                        }
                        yield return null;
                    }
                    ring.RemoveFromHierarchy();
                    if (state != MicState.Quiet || picked != null || stopped) break;
                }
                _ekqo.TargetGlow = stopped ? _ekqo.TargetGlow : glow;
                if (picked != null || stopped)
                {
                    if (stopped) Choose(null);
                    continue;
                }
                _mic.Stop();

                // Spoken, still quiet, or no microphone: the tap is the answer either way.
                if (state == MicState.Heard || state == MicState.Quiet)
                    _engine.State.Speaking.Record(state == MicState.Heard, turn > 1);
                Choose(null);
                if (answer.Correct) break;

                // Ekqo names what the child picked, and the child tries again. As before (Kyaw,
                // 2 Dec), it shows what that answer means but doesn't give the right one away.
                cards[answer].AddToClassList("card--wrong");
                meanings[answer].RemoveFromClassList("hidden");
                yield return Speak("ekqo", null, answer.Spoken);
                yield return English(SpokenSupport(answer));
            }
            cards[answer].AddToClassList("card--right");
            Accept(answer, hinted);
        }

        /// <summary>The glowing ring with a small microphone around the answer the child is saying.</summary>
        private sealed class ListenRing : VisualElement
        {
            public ListenRing()
            {
                pickingMode = PickingMode.Ignore;
                AddToClassList("listen-ring");
                var badge = new VisualElement { pickingMode = PickingMode.Ignore };
                badge.AddToClassList("listen-ring__mic");
                var icon = new IconView(IconView.Kind.Mic);
                icon.AddToClassList("listen-ring__icon");
                badge.Add(icon);
                Add(badge);
            }

            /// <summary>Breathes slowly while it waits, and grows with the child's voice.</summary>
            public void Show(float level, float time)
            {
                style.opacity = 0.75f + 0.25f * Mathf.Sin(time * 4);
                style.scale = new Scale(Vector2.one * (1 + 0.015f * Mathf.Sin(time * 4) + 0.08f * level));
            }
        }
    }
}
