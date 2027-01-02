using System;
using System.Linq;
using FFOne.UI;
using FFOne.World;
using UnityEngine;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        TutorialAuxiliarySequence auxiliarySequence;
        TutorialAuxiliaryTimeline auxiliaryTimeline;
        float auxiliaryElapsed;
        int auxiliaryCursor, auxiliaryRepeatCycle, auxiliaryFusionMatter, auxiliaryWaypoint;
        bool auxiliaryMyPoint, auxiliaryWaypointFlash;
        string auxiliarySecondary, auxiliaryCaption;
        Texture2D auxiliaryPicture, auxiliaryPointer;
        TutorialPointerAnchor auxiliaryPictureAnchor, auxiliaryPointerAnchor;
        public bool AuxiliaryOwnsHint => AuxiliaryPresentationVisible && auxiliaryPicture;
        bool AuxiliaryPresentationVisible => auxiliarySequence != TutorialAuxiliarySequence.None && !IsCinematic &&
            !(auxiliarySequence == TutorialAuxiliarySequence.TalkButtercup1 && Stage.Chapter == 4 && Stage.Step != 0 && Stage.Step != 1);

        void SyncAuxiliary()
        {
            var wanted = TutorialAuxiliaryTimeline.ForStage(Stage.Chapter, Stage.Step);
            // TalkBCup_1 retains its full-FM timer through the mission menu; the
            // menu owns the cursor while that timer is running in the background.
            if (wanted == TutorialAuxiliarySequence.None && auxiliarySequence == TutorialAuxiliarySequence.TalkButtercup1 &&
                Stage.Chapter == 4 && (Stage.Step == 1 || Stage.Step == 2 || Stage.Step == 101 || Stage.Step == 102)) return;
            if (wanted == auxiliarySequence) return;
            bool retainWaypoint = auxiliarySequence == TutorialAuxiliarySequence.MinimapEvent && Stage.Chapter == 2 && Stage.Step == 6;
            StopAuxiliary();
            if (retainWaypoint && Actor(1005)) auxiliaryWaypoint = 1005;
            if (wanted == TutorialAuxiliarySequence.None) return;
            auxiliarySequence = wanted; auxiliaryTimeline = TutorialAuxiliaryTimeline.Get(wanted);
            instruction = "";
            if (wanted == TutorialAuxiliarySequence.TalkButtercup1) auxiliaryFusionMatter = 220;
            TickAuxiliary(0);
        }

        void StopAuxiliary()
        {
            auxiliarySequence = TutorialAuxiliarySequence.None; auxiliaryTimeline = null;
            auxiliaryElapsed = 0; auxiliaryCursor = auxiliaryRepeatCycle = 0;
            auxiliaryPicture = auxiliaryPointer = null; auxiliarySecondary = "";
            auxiliaryMyPoint = auxiliaryWaypointFlash = false;
            if (VoiceSubtitleText == auxiliaryCaption) voiceSubtitles.Clear();
            auxiliaryCaption = "";
        }

        (string cue, int subtitle) pendingGuidance;

        void PlayGuidance(string cue, int subtitleLine = 0)
        {
            if (GuidancePlaying)
            {
                pendingGuidance = (cue, subtitleLine);
                return;
            }
            pendingGuidance = default;
            PlayVoice(cue);
            if (subtitleLine == 0) return;
            // Preserve explicit VOSubtitleOut lines, including audio-only cue identities.
            auxiliaryCaption = Localized("content.tutorial.scene.2." + subtitleLine);
            float duration = Mathf.Max(voiceSubtitles.Remaining, voice && voice.clip ? voice.clip.length : 5);
            voiceSubtitles.Set(auxiliaryCaption, duration);
        }

        internal void TickAuxiliary(float delta)
        {
            if (!float.IsFinite(delta) || delta < 0) return;
            if (pendingGuidance.cue != null)
            {
                if (GuidancePlaying) return;
                PlayGuidance(pendingGuidance.cue, pendingGuidance.subtitle);
            }
            if (auxiliaryTimeline == null) return;
            float end = auxiliaryElapsed + delta;
            float nextVoice = NextAuxiliaryVoiceTime();
            // Wait at the next voice boundary without blocking movement or menu input.
            if (nextVoice <= end && nextVoice > auxiliaryElapsed)
                end = GuidancePlaying ? auxiliaryElapsed : nextVoice;
            while (auxiliaryCursor < auxiliaryTimeline.Actions.Length && auxiliaryTimeline.Actions[auxiliaryCursor].Seconds <= end)
                ApplyAuxiliary(auxiliaryTimeline.Actions[auxiliaryCursor++]);
            while (auxiliaryTimeline.Repeating.Length > 0 && auxiliaryTimeline.RepeatAt + auxiliaryTimeline.RepeatEvery * auxiliaryRepeatCycle <= end)
            {
                foreach (var action in auxiliaryTimeline.Repeating) ApplyAuxiliary(action);
                auxiliaryRepeatCycle++;
            }
            auxiliaryElapsed = end;
        }

        float NextAuxiliaryVoiceTime()
        {
            float next = float.PositiveInfinity;
            for (int i = auxiliaryCursor; i < auxiliaryTimeline.Actions.Length; i++)
                if (auxiliaryTimeline.Actions[i].Command == TutorialAuxiliaryCommand.Voice) { next = auxiliaryTimeline.Actions[i].Seconds; break; }
            if (auxiliaryTimeline.Repeating.Any(a => a.Command == TutorialAuxiliaryCommand.Voice))
                next = Mathf.Min(next, auxiliaryTimeline.RepeatAt + auxiliaryTimeline.RepeatEvery * auxiliaryRepeatCycle);
            return next;
        }

        void ApplyAuxiliary(TutorialAuxiliaryAction action)
        {
            switch (action.Command)
            {
                case TutorialAuxiliaryCommand.Voice:
                    // The FM timer continues during the conversation, but its
                    // approach hint must not replace Buttercup's briefing.
                    if (!AuxiliaryPresentationVisible) break;
                    PlayGuidance(action.Text, action.Value);
                    break;
                case TutorialAuxiliaryCommand.Picture:
                    auxiliaryPicture = FFOne.Content.ContentAssets.Load<Texture2D>("ui/en/gameplay/tutorial/" + action.Text); auxiliaryPictureAnchor = action.Anchor; break;
                case TutorialAuxiliaryCommand.Cursor:
                    auxiliaryPointer = FFOne.Content.ContentAssets.Load<Texture2D>("ui/en/gameplay/tutorial/" + action.Text); auxiliaryPointerAnchor = action.Anchor; break;
                case TutorialAuxiliaryCommand.HidePicture: auxiliaryPicture = auxiliaryPointer = null; break;
                case TutorialAuxiliaryCommand.Primary:
                    if (AuxiliaryPresentationVisible) instruction = action.Value == 0 ? Localized(action.Text) : Localized("content.tutorial.scene.2." + action.Value); break;
                case TutorialAuxiliaryCommand.Secondary: auxiliarySecondary = Localized(action.Text); break;
                case TutorialAuxiliaryCommand.ClearText: instruction = auxiliarySecondary = ""; break;
                case TutorialAuxiliaryCommand.Preload: effects.Preload(action.Value); break;
                case TutorialAuxiliaryCommand.Message:
                    QueueTutorialCall(new MissionCall(action.Value, Localized(action.Text), Language));
                    break;
                case TutorialAuxiliaryCommand.SpawnNumbuhTwo:
                    SpawnActor(1005, 2671, ToWorld(651, -82, 739)); break;
                case TutorialAuxiliaryCommand.NumbuhTwoMarker:
                    auxiliaryWaypoint = 1005; break;
                case TutorialAuxiliaryCommand.NumbuhTwoAngle:
                    Actor(1005).transform.rotation = TutorialScenery.Rotation *
                        Quaternion.Euler(0, WorldCoordinates.FromServerHeading(action.Value), 0);
                    break;
                case TutorialAuxiliaryCommand.NumbuhTwoAnimation: Animate(Actor(1005), action.Text); break;
                case TutorialAuxiliaryCommand.MyPoint: auxiliaryMyPoint = action.Value != 0; break;
                case TutorialAuxiliaryCommand.WaypointFlash: auxiliaryWaypointFlash = action.Value != 0; break;
                case TutorialAuxiliaryCommand.Waypoint: auxiliaryWaypoint = action.Value; break;
                case TutorialAuxiliaryCommand.FusionMatter: auxiliaryFusionMatter = action.Value; break;
                case TutorialAuxiliaryCommand.ClearEffects: effects.ClearTracked(); break;
                default: throw new ArgumentOutOfRangeException();
            }
        }

        static Vector2 PictureSize(string resource) => resource.StartsWith("tut_move", StringComparison.Ordinal) ? new Vector2(182, 131) : new Vector2(116, 154);
    }

    public static class TutorialAuxiliaryGeometry
    {
        // Original FFGUIUtility.ScaleAroundPivot screen anchors, plus the native
        // tutorial cursor's -10 + sin(Time.time * PI * 4) * 10 horizontal offset.
        public static Rect Rect(TutorialPointerAnchor anchor, bool pointer, Vector2 size, int width, int height, float time, float scale = 1)
        {
            Vector2 position = anchor switch {
                TutorialPointerAnchor.MoveKeys => new Vector2(80, height - 330),
                TutorialPointerAnchor.NanoMouse => new Vector2(80, height - 350),
                TutorialPointerAnchor.Minimap => new Vector2(width - 280, 50),
                TutorialPointerAnchor.MyPoint => new Vector2(width - 200, 50),
                TutorialPointerAnchor.Waypoint => new Vector2(width - 140, 0),
                TutorialPointerAnchor.Talk => new Vector2(width / 2 - 100, height / 4),
                TutorialPointerAnchor.Mission => new Vector2(width * 3 / 4 - 246, height / 2 - 41),
                // The meter fills clockwise. The lesson cursor crosses the
                // player's map marker and points to the right half of the dial.
                TutorialPointerAnchor.FusionMatter => new Vector2(width - 120, 50),
                _ => throw new ArgumentOutOfRangeException(nameof(anchor))
            };
            Vector2 pivot = anchor switch {
                TutorialPointerAnchor.MoveKeys or TutorialPointerAnchor.NanoMouse => new Vector2(0, height),
                TutorialPointerAnchor.Talk => new Vector2(width / 2, height / 4),
                TutorialPointerAnchor.Mission => new Vector2(width * 3 / 4, height / 2),
                _ => new Vector2(width, 0)
            };
            if (pointer) position.x += -10 + Mathf.Sin(time * Mathf.PI * 4) * 10;
            return new Rect(pivot + (position - pivot) * scale, size * scale);
        }
    }
}
