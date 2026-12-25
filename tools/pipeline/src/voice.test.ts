// Checks the clip naming matches the game (VoiceService.ClipKey) and that Quest 1's
// spoken lines are all collected from the real bundle.
import assert from "node:assert/strict";
import { existsSync, readFileSync } from "node:fs";
import { collectClips, collectEnglish, hashText, voiceKey } from "./voice.js";

// FNV-1a 32-bit over UTF-16 code units of the trimmed text, as in C#.
assert.equal(hashText(""), "811c9dc5");
assert.equal(hashText("a"), "e40c292c");
assert.equal(hashText("  a "), "e40c292c");
assert.equal(voiceKey(undefined, "a"), "ekqo/e40c292c");
assert.equal(voiceKey("child", "a"), "ekqo/e40c292c");
assert.equal(voiceKey("grandma", "a"), "grandma/e40c292c");

const bundlePath = "../../build/content/my/bundle.json";
if (existsSync(bundlePath)) {
  const clips = collectClips(JSON.parse(readFileSync(bundlePath, "utf8")));
  const texts = new Set(clips.map((c) => c.text));
  for (const t of ["ဘယ်သူလဲ", "ဖွားဖွားရဲ့ ပန်းတွေ ပွင့်နေပြီ", "ချုံထဲမှာ ဘာရှိလဲ", "တာ့တာ", "ကစားရအောင်", "မင်္ဂလာပါ", "ကြောက်လား", "ကြောက်တယ်", "မကြောက်ဘူး", "နာမည် အက်ကို ပါ", "မင်းကကော ကြယ်လား", "အိမ်ကို လိုက်ခဲ့"])
    assert.ok(texts.has(t), `missing clip for ${t}`);
  assert.ok(![...texts].some((t) => t.includes("{")), "no unfilled slots");
  console.log(`voice: ${clips.length} clips collected from the my bundle`);
  // Quest 1 (tap-and-talk): the narrator names every answer choice.
  const narrated = new Set(clips.filter((c) => c.speaker === "narrator").map((c) => c.text));
  for (const t of ["မင်္ဂလာပါ", "နာမည် ... ပါ", "နာမည် အက်ကို ပါ", "ကြောက်တယ်", "မကြောက်ဘူး", "ဟုတ်ကဲ့", "မဟုတ်ဘူး", "အိမ်ကို လိုက်ခဲ့", "ကစားရအောင်", "အဲဒီမှာ အိပ်လို့ရတယ်", "ထမင်းစားရအောင်"])
    assert.ok(narrated.has(t), `the narrator needs a clip for ${t}`);
  const english = collectEnglish(JSON.parse(readFileSync(bundlePath, "utf8")));
  const en = new Set(english.map((c) => c.text));
  for (const t of ["yes", "no", "flower", "tree", "house", "I'm not scared", "My name is ...", "My name is Ekqo",
    "Are you a star too?", "My family is watching TV inside.", "Something fell! Let's go and look.", "Tiny footprints!", "Let's play!", "The first night at Grandma's. A light falls from the sky into the garden!", "Hello...", "Your turn! Answer Ekqo."])
    assert.ok(en.has(t), `missing English clip for ${t}`);
  assert.ok(english.every((c) => c.key.startsWith("en/")), "English clips use the en voice");
  console.log(`voice: ${english.length} English clips`);
}
console.log("voice tests passed");
