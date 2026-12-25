// Unity <-> browser bridge for "did the child say something?". The work is in window.EkqoMic,
// defined by the page (Assets/WebGLTemplates/EkqoQuest/ekqo-mic.js). State 6 is "no microphone".
mergeInto(LibraryManager.library, {
  EkqoMic_Start: function (quietMs) { if (window.EkqoMic) window.EkqoMic.start(quietMs); },
  EkqoMic_Stop: function () { if (window.EkqoMic) window.EkqoMic.stop(); },
  EkqoMic_State: function () { return window.EkqoMic ? window.EkqoMic.state() : 6; },
  EkqoMic_Level: function () { return window.EkqoMic ? window.EkqoMic.level() : 0; },
});
