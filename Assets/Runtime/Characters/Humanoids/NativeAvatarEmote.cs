using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace FFOne.Content
{
    internal enum AvatarDamage { Hit, Critical, Infection }

    public sealed partial class NativeAvatarPreview
    {
        // Local menu choice only. The server and nearby players receive real dance codes.
        internal const int AllDances = -1;
        internal sealed class DanceShuffle
        {
            readonly int[] codes = { 6, 17, 18, 19, 20, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42 };
            int remaining;
            int previous;

            internal int Next()
            {
                if (remaining == 0) remaining = codes.Length;
                int index = UnityEngine.Random.Range(0, remaining);
                // At a round boundary the last dance is at index zero.
                if (codes[index] == previous) index = UnityEngine.Random.Range(1, remaining);
                previous = codes[index];
                remaining--;
                (codes[index], codes[remaining]) = (codes[remaining], codes[index]);
                return previous;
            }
        }

        int emoteCode;
        DanceShuffle danceShuffle;
        internal bool HasActiveEmote => emoteCode != 0;
        float emoteStarted, emoteDuration;
        string emoteLocale, firstEmoteSound, secondEmoteSound;
        float emoteVolume;
        // Cancelling a dance stops its call, but must let jumps and hits finish.
        AudioSource avatarVoice, reactionVoice, damageVoice, emoteVoice, danceMusic, contactSound;
        bool maleVoice;

        internal void SetEffectsGain(float gain)
        {
            emoteVolume = gain;
            if (reactionVoice) reactionVoice.volume = gain;
            if (damageVoice) damageVoice.volume = gain;
            if (emoteVoice) emoteVoice.volume = gain;
            if (danceMusic) danceMusic.volume = gain;
            if (contactSound) contactSound.volume = gain;
        }
#if UNITY_EDITOR || DEBUG
        internal event Action<string, AudioSource> VoicePlayed;
#endif
        Action<int> continueEmote;
        bool waitingForEmoteReply;

        sealed class EmoteRequest
        {
            public int Code;
            public bool Repeat, Cancelled;
            public DanceShuffle Shuffle;
        }
        List<EmoteRequest> pendingEmotes;

        internal async Task SendEmoteAsync(int code, bool repeat, Func<int, Task> send)
        {
            // 0104 echoes only the code. Preserve stream order even when a manual
            // selection and a repeat use the same code and the write is still pending.
            var shuffle = repeat ? danceShuffle : null;
            if (code == AllDances)
            {
                shuffle = new DanceShuffle();
                code = shuffle.Next();
            }
            var request = new EmoteRequest { Code = code, Repeat = repeat, Shuffle = shuffle };
            (pendingEmotes ??= new()).Add(request);
            try
            {
                await send(code);
            }
            catch
            {
                if (pendingEmotes.Remove(request) && repeat && !request.Cancelled && this)
                {
                    if (CancelEmote() && playerAnimation) playerAnimation.Play("stand1");
                }
                throw;
            }
        }

        internal bool AcceptEmoteReply(int code, out DanceShuffle shuffle)
        {
            shuffle = null;
            if (pendingEmotes == null) return true;
            int index = pendingEmotes.FindIndex(request => request.Code == code);
            if (index < 0) return true;
            var request = pendingEmotes[index];
            pendingEmotes.RemoveAt(index);
            if (request.Cancelled) return false;
            shuffle = request.Shuffle;
            return true;
        }

        void CancelPendingEmotes(bool includeManual = false)
        {
            waitingForEmoteReply = false;
            if (pendingEmotes == null) return;
            foreach (var request in pendingEmotes)
                if (includeManual || request.Repeat) request.Cancelled = true;
        }

        internal void ResetEmotes()
        {
            pendingEmotes?.Clear();
            CancelEmote();
        }

        // AvatarEmote's wire IDs and per-rig EndAnimation / PlaySound times.
        static (string clip, float male, float female, string first, string second) Emote(int code) =>
            code switch
            {
                1 => ("cry", 2.35000f, 2.28333f, "sad{3}", null),
                2 => ("angry", 1.01667f, 1.01667f, "angry{3}", null),
                3 => ("shocked", 1.48333f, 1.48333f, "scared{3}", null),
                4 => ("hello", 2.48333f, 2.48333f, "hello{3}", null),
                5 => ("thank", 1.35000f, 1.35000f, "thanks{3}", null),
                6 => ("dance1", 3.48333f, 3.88333f, "dance01", "sfx_dance1_{2}"),
                7 => ("kiss", 1.61667f, 1.48333f, "love{3}", null),
                8 => ("agree", 1.15000f, 1.15000f, "yes{3}", null),
                9 => ("laugh", 3.08333f, 2.41667f, "laugh{3}", null),
                10 => ("no", 1.41667f, 1.41667f, "no{3}", null),
                11 => ("flex", 1.48333f, 1.48333f, "flex{3}", null),
                12 => ("tease", 2.48333f, 2.48333f, "tease{3}", null),
                13 => ("ok", 1.41667f, 1.41667f, "yes{3}", null),
                14 => ("applaud", 2.01667f, 2.41667f, "applause", null),
                15 or 16 => ("cheer", 1.28333f, 0.95000f, "happy{3}", null),
                17 => ("dance2", 2.75000f, 3.41667f, "dance02", "sfx_dance2_{2}"),
                18 => ("dance3", 2.75000f, 2.68333f, "dance03", "sfx_dance3_{2}"),
                19 => ("dance4", 3.61667f, 3.75000f, "sfx_dance4_{2}", "dance04"),
                20 => ("dance5", 2.75000f, 4.01667f, "sfx_dance5_{2}", "dance05"),
                21 => ("goodbye", 2.48333f, 2.48333f, null, null),
                22 => ("beach1", 2.95000f, 2.95000f, null, null),
                23 => ("beach2", 2.95000f, 2.95000f, null, null),
                24 => ("beach3", 2.95000f, 2.95000f, null, null),
                31 => ("ffr_dance_02", 0.00000f, 0.00000f, null, null),
                32 => ("ffr_dance_04", 0.00000f, 0.00000f, null, null),
                33 => ("ffr_dance_07", 0.00000f, 0.00000f, null, null),
                34 => ("ffr_dance_08", 0.00000f, 0.00000f, null, null),
                35 => ("ffr_dance_10", 0.00000f, 0.00000f, null, null),
                36 => ("ffr_dance_13", 0.00000f, 0.00000f, null, null),
                37 => ("ffr_dance_15", 0.00000f, 0.00000f, null, null),
                38 => ("ffr_dance_18", 0.00000f, 0.00000f, null, null),
                39 => ("ffr_dance_19", 0.00000f, 0.00000f, null, null),
                40 => ("ffr_dance_20", 0.00000f, 0.00000f, null, null),
                41 => ("ffr_dance_bully", 0.00000f, 0.00000f, null, null),
                42 => ("ffr_dance_tellme", 0.00000f, 0.00000f, null, null),
                43 => ("ffr_emote_catpose", 0.00000f, 0.00000f, null, null),
                44 => ("ffr_emote_idolpose", 0.00000f, 0.00000f, null, null),
                _ => default
            };

        static bool IsDance(int code) => code is 6 or >= 17 and <= 20 or >= 31 and <= 42;

        public void PlayEmote(int code, string locale, float volume, Action<int> continuation)
            => PlayEmote(code, locale, volume, continuation, null);

        internal void PlayEmote(int code, string locale, float volume, Action<int> continuation, DanceShuffle shuffle)
        {
            var cue = Emote(code);
            if (!isActiveAndEnabled || cue.clip == null || !playerAnimation || PersonalVehicleId != 0) return;
            bool continuing = IsDance(code) && emoteCode == code;
            if (!HasActiveEmote) skirtPose?.CapturePose();
            if (!continuing && !playerAnimation.Play(cue.clip, true)) return;
            CancelPendingEmotes();
            continueEmote = continuation;
            danceShuffle = shuffle;
            emoteStarted = Time.time;
            SetEffectsGain(volume);
            if (continuing) return;

            if (IsDance(emoteCode)) StopDanceLoop();
            if (code is >= 31 and <= 42)
            {
                // FFR clips have no sound events. Keep their published fallback assignment.
                int tune = (code - 31) % 5 + 1;
                int take = (code - 31) / 5 % 2 + 1;
                StartDanceLoop($"sfx_dance{tune}_{take:00}");
            }
            emoteCode = code;
            emoteDuration = actorGender == "female" ? cue.female : cue.male;
            if (emoteDuration <= 0) emoteDuration = playerAnimation.Duration(cue.clip);
            emoteLocale = locale == "ru" ? "ru" : "en";
            firstEmoteSound = cue.first; secondEmoteSound = cue.second;
            RefreshWeaponVisibility();
        }

        void TickEmote()
        {
            if (emoteCode == 0) return;
            bool dance = IsDance(emoteCode);
            if (dance) playerAnimation.LoopDance(Emote(emoteCode).clip);
            if (waitingForEmoteReply) return;
            float elapsed = Time.time - emoteStarted;
            if (elapsed >= .25f && firstEmoteSound != null)
            {
                PlayEmoteSound(firstEmoteSound); PlayEmoteSound(secondEmoteSound);
                firstEmoteSound = secondEmoteSound = null;
            }
            if (elapsed < emoteDuration) return;
            if ((dance || emoteCode is >= 22 and <= 24) && continueEmote != null)
            {
                // Keep the local pose, hand visibility and music until the echo.
                waitingForEmoteReply = true;
                continueEmote(danceShuffle?.Next() ?? emoteCode);
                return;
            }
            // A remote repeat can arrive just after the end event. Keep the whole
            // presentation alive during the same grace period as its music.
            if (dance && elapsed < emoteDuration + 1) return;
            CancelEmote();
            playerAnimation.Play("stand1");
        }
        void PlayEmoteSound(string cue)
        {
            if (cue == null) return;
            string sound = ResolveTake(cue);
            if (sound.StartsWith("sfx_dance", StringComparison.Ordinal)) StartDanceLoop(sound);
            else PlayAvatarVoice(sound, emoteLocale, emoteVolume, ref emoteVoice);
        }

        static string ResolveTake(string cue)
        {
            int range = cue.EndsWith("{3}", StringComparison.Ordinal) ? 3 : cue.EndsWith("{2}", StringComparison.Ordinal) ? 2 : 0;
            return range == 0 ? cue : cue[..^3] + UnityEngine.Random.Range(1, range + 1).ToString("00");
        }

        internal void PlayNpcIdleSounds(string clip, string locale, float volume, bool nearby)
        {
            if (!isActiveAndEnabled || volume <= 0) return;
            for (int code = 1; code <= 24; code++)
            {
                var cue = Emote(code);
                if (cue.clip != clip) continue;
                void Play(string sound)
                {
                    if (sound == null || !nearby && !sound.StartsWith("sfx_dance", StringComparison.Ordinal)) return;
                    PlayAvatarVoice(ResolveTake(sound), locale, volume, ref emoteVoice);
                }
                Play(cue.first);
                Play(cue.second);
                return;
            }
        }

        internal void PlayDamageVoice(AvatarDamage damage, string locale, float volume)
        {
            if (!isActiveAndEnabled || volume <= 0 || !IsReady) return;
            string cue = damage switch
            {
                AvatarDamage.Infection => "goodmg",
                AvatarDamage.Critical => "critical",
                _ => "hurt"
            };
            // Local damage can coincide with a centered pickup effect. Keep it
            // audible at every camera distance without changing motion sounds.
            if (!damageVoice) damageVoice = GameAudio.AddCenteredSource(gameObject, AudioBus.SFX);
            PlayAvatarVoice(cue + UnityEngine.Random.Range(1, 3).ToString("00"), locale, volume, ref damageVoice);
        }

        internal Func<(string locale, float voice, float effects)> MotionVoiceSettings;

        internal void PlayContactSound(string address)
        {
            if (!isActiveAndEnabled || !IsReady || MotionVoiceSettings == null) return;
            float gain = MotionVoiceSettings().effects;
            if (gain <= 0) return;
            if (!contactSound)
            {
                contactSound = GameAudio.AddSource(gameObject);
                contactSound.spatialBlend = 1;
                contactSound.rolloffMode = AudioRolloffMode.Linear;
                contactSound.maxDistance = 40;
                contactSound.dopplerLevel = 0;
            }
            PlayAvatarClip(address, ContentAssets.Load<AudioClip>(address), gain, ref contactSound);
        }

        // The gender-specific splashes are stored in the English avatar bank
        // for both locales. Like jumps, all four sounds use the effects gain.
        static string SwimSoundAddress(string motion, bool male) => motion switch
        {
            "swim" => "audio/voice/en" + AvatarVoiceRoute("swimforward", male),
            "swimleft" or "swimright" => "audio/voice/en" + AvatarVoiceRoute("swimturn", male),
            "swimback" or "swimidle" => "audio/sfx/movement/avatar_" + motion,
            _ => null
        };

        void PlayMotionVoice(string motion)
        {
            if (!isActiveAndEnabled || !IsReady || MotionVoiceSettings == null) return;
            if (motion is "waterEnter" or "waterExit")
            {
                PlayContactSound(motion == "waterEnter"
                    ? "audio/sfx/movement/sfx_landing_water" : "audio/sfx/world_events/sfx_emergewater");
                return;
            }
            var (locale, voice, effects) = MotionVoiceSettings();
            if (motion is "slide" or "die" or "stun")
            {
                if (voice <= 0) return;
                string cue = motion switch
                {
                    "die" => "defeatlng{3}",
                    "stun" => "stun{3}",
                    _ => "sliding"
                };
                PlayAvatarVoice(ResolveTake(cue), locale, voice, ref avatarVoice, AudioBus.Voice);
                return;
            }
            if (effects <= 0) return;
            string splash = SwimSoundAddress(motion, maleVoice);
            if (splash != null)
            {
                // The idle recording is 28 dB below forward strokes. Leave it about 10 dB quieter.
                PlayAvatarClip(splash, ContentAssets.Load<AudioClip>(splash), effects, ref reactionVoice,
                    scale: motion == "swimidle" ? 8f : 1f);
                return;
            }
            bool jumping = motion.EndsWith("jumpstart", StringComparison.Ordinal);
            string prefix = jumping ? "jumpstart" : maleVoice ? "jumplnd" : "jmplnd";
            // The source draw includes silent jump takes. Russian take 07 is voiced.
            int take = UnityEngine.Random.Range(1, jumping ? 10 : 4);
            PlayAvatarVoice(prefix + take.ToString("00"), locale, effects, ref reactionVoice);
        }

        internal void PlayDeath()
        {
            if (!IsReady || !playerAnimation || playerAnimation.IsDying) return;
            CancelEmote();
            playerAnimation.ResetLocomotion();
            playerAnimation.CancelUpperMotion();
            // The controller blends into die and advances to the looping death pose.
            playerAnimation.Play("die");
        }

        static string AvatarVoiceRoute(string cue, bool male) =>
            (male ? "/m_avatar/" : "/f_avatar/") + "avatar_" + cue;

        internal static string VoiceAddress(string cue, bool male, string locale)
        {
            string route = AvatarVoiceRoute(cue, male);
            if (locale == "ru" && ContentAssets.Known("audio/voice/ru" + route))
                return "audio/voice/ru" + route;
            return "audio/voice/en" + route;
        }

        void PlayAvatarVoice(string cue, string locale, float volume, ref AudioSource source, AudioBus bus = AudioBus.SFX)
        {
            if (volume <= 0) return;
            string route = AvatarVoiceRoute(cue, maleVoice);
            string address = "audio/voice/" + (locale == "ru" ? "ru" : "en") + route;
            var clip = ContentAssets.Load<AudioClip>(address);
            if (!clip && locale == "ru") { address = "audio/voice/en" + route; clip = ContentAssets.Load<AudioClip>(address); }
            // The second Russian hurt take measures -33 dB RMS, the others -16 to -20 dB.
            float scale = address == "audio/voice/ru/f_avatar/avatar_hurt02" ? 5.6f : 1f;
            PlayAvatarClip(address, clip, volume, ref source, bus, scale);
        }

        void PlayAvatarClip(string address, AudioClip clip, float volume, ref AudioSource source,
            AudioBus bus = AudioBus.SFX, float scale = 1)
        {
            if (!clip) return;
            if (!source)
            {
                source = GameAudio.AddSource(gameObject, bus);
                source.spatialBlend = 1;
            }
            source.volume = volume;
            source.PlayOneShot(clip, scale);
#if UNITY_EDITOR || DEBUG
            VoicePlayed?.Invoke(address, source);
#endif
        }
        void StartDanceLoop(string cue)
        {
            var clip = ContentAssets.Load<AudioClip>("audio/voice/en" + AvatarVoiceRoute(cue, actorGender == "male"));
            if (!clip) return;
            if (!danceMusic)
            {
                danceMusic = GameAudio.AddSource(gameObject);
                danceMusic.loop = true;
                danceMusic.spatialBlend = 1; danceMusic.dopplerLevel = 0;
                danceMusic.rolloffMode = AudioRolloffMode.Linear; danceMusic.maxDistance = 30;
            }
            danceMusic.volume = emoteVolume;
            danceMusic.clip = clip;
            danceMusic.Play();
        }

        void StopDanceLoop()
        {
            if (emoteVoice) emoteVoice.Stop();
            if (!danceMusic || !danceMusic.clip) return;
            danceMusic.Stop();
            danceMusic.clip = null;
        }

        public bool CancelEmote() => EndEmote(stopAllAudio: false);

        bool EndEmote(bool stopAllAudio)
        {
            // Keep cancelled requests in wire order so a late echo cannot restart
            // the old dance or consume a new selection with the same code.
            CancelPendingEmotes(includeManual: stopAllAudio);
            if (stopAllAudio)
            {
                if (avatarVoice) avatarVoice.Stop();
                if (reactionVoice) reactionVoice.Stop();
                if (damageVoice) damageVoice.Stop();
                if (contactSound) contactSound.Stop();
            }
            if (stopAllAudio || IsDance(emoteCode)) StopDanceLoop();
            if (emoteCode == 0) return false;
            skirtPose?.Restore();
            danceShuffle = null;
            emoteCode = 0; firstEmoteSound = secondEmoteSound = null; continueEmote = null;
            RefreshWeaponVisibility();
            return true;
        }
    }
}
