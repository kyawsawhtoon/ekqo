using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Ekqo.Speech
{
    /// <summary>What the microphone is doing. The numbers match ekqo-mic.js.</summary>
    public enum MicState { Idle, Opening, Listening, Hearing, Heard, Quiet, Unavailable }

    /// <summary>
    /// Hears that the child said something, not what they said: any voice-like sound counts.
    /// The sound is measured on the device (WebGLTemplates/EkqoQuest/ekqo-mic.js) and is never
    /// recorded or sent. In the editor there is no microphone, so it pretends the child spoke.
    /// </summary>
    public sealed class MicService
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void EkqoMic_Start(int quietMs);
        [DllImport("__Internal")] private static extern void EkqoMic_Stop();
        [DllImport("__Internal")] private static extern int EkqoMic_State();
        [DllImport("__Internal")] private static extern float EkqoMic_Level();

        public MicState State => (MicState)EkqoMic_State();

        /// <summary>How loud the child is now, 0 to 1.</summary>
        public float Level => EkqoMic_Level();

        /// <summary>Listens for one answer. Calling it again while listening starts the turn over.</summary>
        public void Listen(float quietSeconds) => EkqoMic_Start(Mathf.RoundToInt(quietSeconds * 1000));

        public void Stop() => EkqoMic_Stop();
#else
        private float _since = -1;

        public MicState State
        {
            get
            {
                if (_since < 0) return MicState.Idle;
                var t = Time.realtimeSinceStartup - _since;
                return t < 1.2f ? MicState.Listening : t < 2f ? MicState.Hearing : MicState.Heard;
            }
        }

        public float Level => State == MicState.Hearing ? 0.6f : 0;
        public void Listen(float quietSeconds) => _since = Time.realtimeSinceStartup;
        public void Stop() => _since = -1;
#endif
    }
}
