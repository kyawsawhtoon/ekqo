// Hears that the child said something, without knowing what (Quest 1's tap-and-talk answers).
// The sound is measured here, on the tablet, a few milliseconds at a time: how loud it is, and
// whether it hums at the pitch of a voice. Nothing is recorded, kept or sent anywhere.
// The game asks for state() and level() every frame (Plugins/WebGL/EkqoMic.jslib).
(function () {
  var IDLE = 0, OPENING = 1, LISTENING = 2, HEARING = 3, HEARD = 4, QUIET = 5, UNAVAILABLE = 6;

  var STEP_MS = 30;            // how often the sound is measured
  var VOICE_MS = 120;          // this much voice (added up) counts as speaking
  var PAUSE_MS = 700;          // the child stopped
  var LONGEST_MS = 6000;       // in a noisy room, don't listen forever
  var MIN_LOUD = 0.01, MAX_LOUD = 0.05;

  var context = null, stream = null, source = null, analyser = null, timer = 0;
  var turn = 0;                // a new turn or a stop makes older, slower answers from the browser void
  var state = IDLE, level = 0;
  var floor, voiced, startedAt, voiceAt, lastVoiceAt, quietAfter, buffer;

  function supported() {
    return !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && (window.AudioContext || window.webkitAudioContext));
  }

  function wake() {
    if (!context) context = new (window.AudioContext || window.webkitAudioContext)();
    if (context.state !== "running") context.resume().catch(function () { });
  }

  function open() {
    return navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
  }

  function close() {
    clearInterval(timer);
    if (source) source.disconnect();
    if (stream) stream.getTracks().forEach(function (t) { t.stop(); });
    timer = 0; source = null; stream = null; analyser = null; level = 0;
  }

  function loudness(b) {
    var sum = 0;
    for (var i = 0; i < b.length; i++) sum += b[i] * b[i];
    return Math.sqrt(sum / b.length);
  }

  // A voice repeats itself 80 to 600 times a second; a tap, a clap or wind does not.
  function hums(b, rate) {
    var skip = Math.max(1, Math.round(rate / 8000));
    var n = Math.floor(b.length / skip), r = rate / skip;
    var from = Math.floor(r / 600), to = Math.min(Math.ceil(r / 80), n >> 1);
    for (var lag = from; lag <= to; lag++) {
      var ab = 0, aa = 0, bb = 0;
      for (var i = 0; i + lag < n; i++) {
        var x = b[i * skip], y = b[(i + lag) * skip];
        ab += x * y; aa += x * x; bb += y * y;
      }
      if (ab > 0.6 * Math.sqrt(aa * bb)) return true;
    }
    return false;
  }

  function measure() {
    var now = performance.now();
    if (context.state !== "running") {     // Safari can pause sound; the quiet time still runs out
      context.resume().catch(function () { });
    } else {
      analyser.getFloatTimeDomainData(buffer);
      var loud = loudness(buffer);
      var needed = Math.min(MAX_LOUD, Math.max(MIN_LOUD, floor * 2.5));
      if (loud > needed && hums(buffer, context.sampleRate)) {
        if (!voiced) voiceAt = now;
        voiced += STEP_MS;
        lastVoiceAt = now;
        level = Math.min(1, loud / 0.15);
        if (state === LISTENING && voiced >= VOICE_MS) state = HEARING;
      } else {
        floor += (loud - floor) * (loud < floor ? 0.3 : 0.03);   // the room's own noise
        level *= 0.8;
        if (state === LISTENING && voiced && now - lastVoiceAt > PAUSE_MS) voiced = 0;   // only a blip
      }
    }
    if (state === HEARING && (now - lastVoiceAt > PAUSE_MS || now - voiceAt > LONGEST_MS)) { state = HEARD; close(); }
    else if (state === LISTENING && now - startedAt > quietAfter && !voiced) { state = QUIET; close(); }
  }

  function listen() {
    floor = MIN_LOUD / 2; voiced = 0; level = 0;
    startedAt = performance.now();
    state = LISTENING;
  }

  window.EkqoMic = {
    // From the Start button: the browser asks the grown-up for the microphone now, not the child
    // in the middle of the story. Also lets sound measuring start (Safari needs a real tap).
    prepare: function () {
      if (!supported()) return Promise.resolve(false);
      wake();
      return open().then(function (s) {
        s.getTracks().forEach(function (t) { t.stop(); });
        return true;
      }, function () { return false; });
    },
    // Starts one turn, or starts it over when it is already listening (the child changed answers).
    start: function (quietMs) {
      quietAfter = quietMs;
      if (!supported()) { state = UNAVAILABLE; return; }
      wake();
      if (stream) { listen(); return; }
      var mine = ++turn;
      state = OPENING;
      open().then(function (s) {
        if (mine !== turn) { s.getTracks().forEach(function (t) { t.stop(); }); return; }
        stream = s;
        source = context.createMediaStreamSource(s);
        analyser = context.createAnalyser();
        analyser.fftSize = 2048;
        buffer = new Float32Array(analyser.fftSize);
        source.connect(analyser);          // not connected to the speakers: nobody hears it back
        listen();
        timer = setInterval(measure, STEP_MS);
      }).catch(function () {
        if (mine === turn) { close(); state = UNAVAILABLE; }
      });
    },
    stop: function () { turn++; close(); state = IDLE; },
    state: function () { return state; },
    level: function () { return level; },
  };
})();
