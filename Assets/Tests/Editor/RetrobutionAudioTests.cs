using System.Collections;
using System.Linq;
using System.Threading;
using FFOne.Content;
using FFOne.Editor;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class RetrobutionAudioTests
    {
        RetrobutionAudioCatalog Catalog() => new(NativeData.Object("data/audio/retrobution-world"));

        static void AssertPlayableClip(string address)
        {
            var clip = ContentAssets.Load<AudioClip>(address);
            Assert.IsTrue(clip, address);
            Assert.That(clip.samples, Is.Positive, address);
        }

        [Test]
        public void FutureBridgeEmittersBelongToTheirSupportingDeck()
        {
            var catalog = Catalog();
            const string address = "audio/sfx/environment/woodbridge";
            AssertPlayableClip(address);
            var deck = new GameObject("Test span").AddComponent<BoxCollider>();
            deck.size = Vector3.one * 2;
            try
            {
                // The six authored spans in map_11_01, map_12_02, map_13_02 and map_14_02.
                foreach (var point in new[]
                {
                    new Vector3(6120, -57, 883), new Vector3(6492, -58, 1524),
                    new Vector3(6633, -55, 1166), new Vector3(6716, -53, 1003),
                    new Vector3(7161, -58, 1111), new Vector3(7303, -55, 983)
                })
                {
                    deck.center = point;
                    Assert.AreEqual(address, catalog.WalkingSound(0, point, deck), point.ToString());
                    Assert.IsNull(catalog.WalkingSound(1, point, deck), "Instance");
                    deck.center += Vector3.down * 5;
                    Assert.IsNull(catalog.WalkingSound(0, deck.center, deck), "Passing underneath");
                }
                var past = new Vector3(1242, -67, 6501);
                deck.center = past;
                Assert.IsNull(catalog.WalkingSound(0, past, deck));
            }
            finally { Object.DestroyImmediate(deck.gameObject); }
        }

        [Test]
        public void FutureSidewalkDoesNotPlayTheBridgeInsideItsBounds()
        {
            using var cell = new GroundingTestCell(EnvironmentWorldWorkspace.ScenePath("map_13_02"));
            var root = new GameObject("Sidewalk");
            try
            {
                cell.Present(root.AddComponent<WorldStreamer>());
                var feet = WorldCoordinates.FromServer(672305, 111371, -5305);
                var paving = Physics.RaycastAll(feet + Vector3.up, Vector3.down, 2)
                    .Single(hit => hit.collider is MeshCollider).collider;
                Assert.True(paving.bounds.Contains(new Vector3(6715.58f, -52.45f, 1034.25f)));
                Assert.IsNull(Catalog().WalkingSound(0, feet, paving));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void WalkingOnTheFutureBridgeFindsTheSoundThroughGroundContact()
        {
            var catalog = Catalog();
            using var cell = new GroundingTestCell(EnvironmentWorldWorkspace.ScenePath("map_11_01"));
            var root = new GameObject("Bridge walk");
            try
            {
                var stream = root.AddComponent<WorldStreamer>();
                cell.Present(stream);
                var motor = new GameObject("Walker").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                NativePlayerMotor.Teleport(motor, new Vector3(6120, -50, 884));
                float vertical = 0, age = 0;
                for (int i = 0; i < 120; i++)
                    NativePlayerMotor.Step(motor, Vector3.zero, ref vertical, ref age, 1f / 60, false, false);
                for (int i = 0; i < 120; i++)
                {
                    var flags = NativePlayerMotor.Step(motor, Vector3.right * NativePlayerMotor.WalkSpeed,
                        ref vertical, ref age, 1f / 60, false, false);
                    Assert.That(flags.HasFlag(CollisionFlags.Below), Is.True);
                    NativePlayerMotor.Contact(motor, stream, out var deck);
                    Assert.That(deck, Is.Not.Null, motor.transform.position.ToString());
                    Assert.AreEqual(RetrobutionAudioCatalog.WoodBridge, catalog.WalkingSound(0, motor.transform.position, deck));
                }
                Assert.That(motor.transform.position.x, Is.GreaterThan(6123));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [UnityTest]
        public IEnumerator BridgeCreakFadesAndRespectsCooldown()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var owner = new GameObject("Bridge audio validation");
            try
            {
                owner.AddComponent<AudioListener>();
                var audio = owner.AddComponent<RetrobutionAudioController>();
                var load = audio.InitializeAsync(audio.destroyCancellationToken);
                while (!load.IsCompleted) yield return null;
                load.GetAwaiter().GetResult();
                audio.SetGain(0, .5f, false);
                audio.SetMode(RetrobutionAudioController.Mode.World);
                var check = RetrobutionAudioSmoke.CheckBridge(audio);
                while (!check.IsCompleted) yield return null;
                check.GetAwaiter().GetResult();
            }
            finally { Object.DestroyImmediate(owner); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator RemovingAudioControllerReleasesOnlyItsOwnSources()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var owner = new GameObject("Audio controller owner");
            try
            {
                var other = new GameObject("Independent source").AddComponent<AudioSource>();
                other.transform.SetParent(owner.transform, false);
                var controller = owner.AddComponent<RetrobutionAudioController>();
                var effects = controller.UiEffects;
                controller.enabled = false;
                controller.enabled = true;
                Assert.That(controller.UiEffects, Is.SameAs(effects));
                Object.Destroy(controller);
                yield return null;
                yield return null;
                Assert.IsFalse(effects);
                Assert.That(owner.GetComponentsInChildren<AudioSource>(true), Is.EqualTo(new[] { other }));
                Assert.That(owner.transform.childCount, Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(owner); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator RemovingTheAvatarLeavesUnrelatedAudioOnItsHost()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var host = new GameObject("Avatar audio");
            try
            {
                var other = host.AddComponent<AudioSource>();
                var avatar = host.AddComponent<NativeAvatarPreview>();
                avatar.PlayNpcIdleSounds("applaud", "en", .1f, true);
                Assert.That(host.GetComponents<AudioSource>(), Has.Length.EqualTo(2));
                Object.Destroy(avatar);
                yield return null;
                yield return null;
                Assert.That(host.GetComponents<AudioSource>(), Is.EqualTo(new[] { other }));
            }
            finally { Object.DestroyImmediate(host); }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator LosingTheSpeakerReleasesItsVoiceAndKeepsTheSourceForReuse()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var owner = new GameObject("Voice playback");
            try
            {
                owner.AddComponent<AudioListener>();
                var audio = owner.AddComponent<RetrobutionAudioController>();
                audio.SetMode(RetrobutionAudioController.Mode.Tutorial);
                var speaker = new GameObject("Speaker");
                speaker.transform.SetParent(owner.transform);
                AudioSource source = null;
                audio.NpcVoicePlayed += (_, _, playing) => source = playing;
                var play = audio.PlayServiceVoice("Egger", "Farewell", "en", 1, audio.destroyCancellationToken,
                    speaker.transform, "audio/voice/en/egger/farewell01");
                while (!play.IsCompleted) yield return null;
                play.GetAwaiter().GetResult();
                Assert.IsTrue(source && source.clip);

                Object.DestroyImmediate(speaker);
                yield return null;
                Assert.IsTrue(source);
                Assert.IsFalse(source.clip);
                Assert.IsFalse(source.isPlaying);
            }
            finally { Object.DestroyImmediate(owner); }
            yield return new ExitPlayMode();
        }

        [Test]
        public void SpeechAndNanoGainUsePlayerDistanceWithoutCameraMotion()
        {
            Assert.That(RetrobutionAudioController.SpeakerGain(0), Is.EqualTo(1));
            Assert.That(RetrobutionAudioController.SpeakerGain(3), Is.EqualTo(1));
            Assert.That(RetrobutionAudioController.SpeakerGain(6), Is.EqualTo(.5f));
            Assert.That(RetrobutionAudioController.SpeakerGain(40), Is.EqualTo(.1f).Within(.0001f));
            Assert.That(WorldNanoCompanion.NanoAttenuation(0), Is.EqualTo(1));
            Assert.That(WorldNanoCompanion.NanoAttenuation(1), Is.EqualTo(1));
            Assert.That(WorldNanoCompanion.NanoAttenuation(11), Is.EqualTo(.5f));
            Assert.That(WorldNanoCompanion.NanoAttenuation(45), Is.EqualTo(1 / 4.9f).Within(.0001f));
        }

        [Test]
        public void PotionSoundRequiresConfirmedUseOrPurchaseAndIgnoresSyncAndDrains()
        {
            AssertPlayableClip("audio/sfx/nano/nano_potion");
            Assert.True(FrontendController.PlayNanoPotionFor(ProtocolGameplay.ChargeNano, 50, 0));
            Assert.False(FrontendController.PlayNanoPotionFor(ProtocolGameplay.ChargeNano, 50, 50));
            Assert.True(FrontendController.PlayNanoPotionFor(ProtocolServices.BatteryBought, 50, 150));
            Assert.False(FrontendController.PlayNanoPotionFor(ProtocolServices.BatteryBought, 50, 50));
            Assert.False(FrontendController.PlayNanoPotionFor(ProtocolGameplay.Tick, 50, 10));
            Assert.False(FrontendController.PlayNanoPotionFor(ProtocolGameplay.Tick, 10, 50));
            Assert.False(FrontendController.PlayNanoPotionFor(ProtocolGameplay.Reward, 10, 50));
        }

        [Test]
        public void PotionRewardsDoNotDuplicateExistingPickupSounds()
        {
            var session = GameplayUiValidationData.Session();
            var sounds = new System.Collections.Generic.List<string>();
            using var hud = new GameplayHudController(new UnityEngine.UIElements.VisualElement());
            var counters = new GameplayRewardCounters(hud.View, new UnityEngine.UIElements.VisualElement(), "en", sounds.Add);
            session.RewardReceived += counters.Receive;
            try
            {
                var packet = new byte[36];
                var before = session.Snapshot;
                Protocol0104.Write32(packet, 0, before.Taros);
                Protocol0104.Write32(packet, 4, before.FusionMatter);
                Protocol0104.Write32(packet, 8, before.NanoBattery + 50);
                Protocol0104.Write32(packet, 12, before.WeaponBattery);
                session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet));
                session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet));
                Assert.That(sounds, Is.EqualTo(new[] { "nano_potion" }));
                sounds.Clear();
                Protocol0104.Write32(packet, 0, before.Taros + 1);
                Protocol0104.Write32(packet, 8, before.NanoBattery + 100);
                session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet));
                Assert.That(sounds, Is.EqualTo(new[] { "taros" }));
            }
            finally
            {
                session.RewardReceived -= counters.Receive;
                counters.Remove();
            }
        }

        [Test]
        public void OnlyDamageEggsLowerTheirPickupSoundForThePlayersReaction()
        {
            AssertPlayableClip("audio/sfx/ui/egg_pickup");
            Assert.That(RetrobutionAudioController.EggPickupScale(183), Is.EqualTo(.25f));
            Assert.That(RetrobutionAudioController.EggPickupScale(184), Is.EqualTo(.25f));
            foreach (int skill in new[] { 0, 150, 154, 155, 185 })
                Assert.That(RetrobutionAudioController.EggPickupScale(skill), Is.EqualTo(1), $"Skill {skill}");
        }

        [Test]
        public void EggMachineUsesTheVoiceOfItsIdenticalVendors()
        {
            var catalog = WorldNpcCatalog.Load();
            var machine = catalog.Find(3134);
            Assert.That(machine.VoiceOwner, Is.EqualTo("Egger"));
            Assert.That(machine.VoiceOwner, Is.EqualTo(catalog.Find(3213).VoiceOwner));
            Assert.That(ContentAssets.Load<AudioClip>("audio/voice/en/egger/farewell01"), Is.Not.Null);
            Assert.That(catalog.Find(687).VoiceOwner, Is.EqualTo("Noodies"));
            Assert.That(catalog.Find(3193).VoiceOwner, Is.Empty, "A decorative pot has no attendant's voice.");
        }

        [Test]
        public void PublishedZonesKeepLobbyAndTutorialSilenceSeparateFromWorld()
        {
            var catalog = Catalog();
            Assert.That(catalog.Music.Length, Is.EqualTo(136));
            Assert.That(catalog.Ambient.Length, Is.EqualTo(136));
            Assert.That(catalog.Find(catalog.Music, Vector2.one, false).Address, Is.EqualTo(RetrobutionAudioController.MainTheme));
            Assert.That(catalog.Find(catalog.Music, new Vector2(768, 768), false).Address, Is.Null);
            Assert.That(catalog.Find(catalog.Music, new Vector2(-768, 768), false), Is.Null,
                "Music polygons already use Unity X/Z; reflecting X again loses every world region.");
        }

        [Test]
        public void InstanceSelectionRespectsPublishedZones()
        {
            var catalog = Catalog();
            var lair = catalog.Music.First(z => z.Address == "audio/music/buttercuplair1");
            var center = lair.Points.Aggregate(Vector2.zero, (a, p) => a + p) / lair.Points.Length;
            Assert.That(lair.Instance, Is.True);
            Assert.That(catalog.Find(catalog.Music, center, true).Address, Is.EqualTo(lair.Address));
            Assert.That(catalog.Find(catalog.Music, center, false)?.Address, Is.Not.EqualTo(lair.Address));
            Assert.That(catalog.Music[64].Address, Is.Null);
        }

        [Test]
        public void PokeyOaksSouthUsesSectorVMusicRightUpToTheDistrictBoundary()
        {
            var catalog = Catalog();
            string Track(float x, float z) => catalog.Find(catalog.Music, new Vector2(x, z), false)?.Address;
            var sector = Track(3840, 4352);
            var creek = Track(4352, 3840);
            Assert.AreEqual("audio/music/02_suburbia", sector);
            Assert.AreEqual("audio/music/03_summerland", creek);
            foreach (float x in new[] { 3584, 3840, 4095.99f })
            {
                foreach (float z in new[] { 3072, 3328, 3403.99f, 3404, 3583.99f })
                {
                    Assert.AreEqual("Pokey Oaks South", CharacterLocations.Resolve(new Vector2(x, z))?.District);
                    Assert.AreEqual(sector, Track(x, z), $"x={x}, z={z}");
                }
                Assert.AreEqual(creek, Track(x, 3071.99f));
            }
            Assert.AreEqual(creek, Track(4096, 3328));
            Assert.AreEqual("audio/music/01_future", Track(6400, 768));
        }

        [TestCase(60, "City Point")]
        [TestCase(61, "City Station")]
        [TestCase(62, "Townsville Center")]
        [TestCase(63, "City Hall")]
        public void DowntownDistrictsPlayOriginalMidtown(int index, string district)
        {
            var catalog = Catalog();
            var zone = catalog.Music[index];
            var point = zone.Points.Aggregate(Vector2.zero, (a, p) => a + p) / zone.Points.Length;
            Assert.That(CharacterLocations.Resolve(point)?.District, Is.EqualTo(district));
            var selected = catalog.Find(catalog.Music, point, false);
            Assert.That(selected, Is.SameAs(zone));
            const string track = "audio/music/05_midtown";
            Assert.That(RetrobutionAudioController.MusicAddress(selected, 0), Is.EqualTo(track));
            AssertPlayableClip(track);
            Assert.That(zone.Delay, Is.EqualTo(45));
        }

        [Test]
        public void AudioBoundaryIncludesLongEdgesAndIgnoresDistantExtensions()
        {
            var zone = new RetrobutionAudioCatalog.Zone {
                Points = new[] { Vector2.zero, new Vector2(1000, 0), new Vector2(1000, 1000),
                    new Vector2(0, 1000), Vector2.zero }
            };
            Assert.IsTrue(zone.NearBoundary(new Vector2(-50, 500), 50));
            Assert.IsFalse(zone.NearBoundary(new Vector2(-51, 500), 50));
            Assert.IsFalse(zone.NearBoundary(new Vector2(1020, 1050), 50));
            Assert.IsTrue(zone.NearBoundary(new Vector2(-30, -40), 50));
        }

        [Test]
        public void EveryResolvedZoneUsesAnExistingSemanticAudioAddress()
        {
            var catalog = Catalog();
            foreach (string address in catalog.Music.Concat(catalog.Ambient).Select(z => z.Address).Where(a => a != null).Distinct())
                Assert.That(ContentAssets.Load<AudioClip>(address), Is.Not.Null, address);
        }

        [TestCase(9, 25)]
        [TestCase(36, 11)]
        [TestCase(272, 275)]
        [TestCase(273, 275)]
        [TestCase(274, 276)]
        [TestCase(3, 20)]
        public void UncoveredEntrancesUseTheirPublishedInstanceAudio(int warpId, int referenceId)
        {
            var catalog = Catalog();
            var warps = WorldTravelCatalog.Load().Warps;
            var entry = warps.Single(w => w.Id == warpId);
            var reference = warps.Single(w => w.Id == referenceId);
            var position = new Vector2(entry.X, entry.Y) / 100;
            var published = new Vector2(reference.X, reference.Y) / 100;
            var music = catalog.Find(catalog.Music, published, true);
            var ambient = catalog.Find(catalog.Ambient, published, true);
            Assert.That(music, Is.Not.Null);
            Assert.That(ambient?.Address, Is.Not.Null.Or.Empty);
            Assert.That(RetrobutionAudioController.MusicAddress(catalog.Find(catalog.Music, position, true), entry.Map),
                Is.EqualTo(music.Address));
            Assert.That(RetrobutionAudioController.AmbientAddress(catalog.Find(catalog.Ambient, position, true), entry.Map),
                Is.EqualTo(ambient.Address));
            var quiet = new RetrobutionAudioCatalog.Zone();
            Assert.That(RetrobutionAudioController.MusicAddress(quiet, entry.Map), Is.Null);
            Assert.That(RetrobutionAudioController.AmbientAddress(quiet, entry.Map), Is.Null);
        }

        [Test]
        public void AmmunitionDepotKeepsTheSpacePortAmbienceWithoutAddingMusic()
        {
            var catalog = Catalog();
            var warps = WorldTravelCatalog.Load().Warps;
            var depot = warps.Single(w => w.Id == 192);
            var exit = warps.Single(w => w.Id == 226);
            var port = catalog.Find(catalog.Ambient, new Vector2(exit.X, exit.Y) / 100, true);
            Assert.That(port?.Address, Is.Not.Null.Or.Empty);
            Assert.That(RetrobutionAudioController.AmbientAddress(null, depot.Map), Is.EqualTo(port.Address));
            Assert.That(RetrobutionAudioController.MusicAddress(null, depot.Map), Is.Null);
        }

        [UnityTest]
        public IEnumerator WorldTrackWaits180SecondsAfterEndingButDifferentTrackStartsImmediately()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseWorldMusic();
        }

        static IEnumerator ExerciseWorldMusic()
        {
            var owner = new GameObject("World music repeat validation");
            using var lifetime = new CancellationTokenSource();
            try
            {
                owner.AddComponent<AudioListener>();
                var channel = new RetrobutionAudioChannel(owner.AddComponent<AudioSource>(), false, lifetime.Token);
                const string track = "audio/music/01_future", destination = "audio/music/05_midtown";
                Assert.That(channel.SelectWorldMusic(track, 0), Is.True);
                yield return WaitForTrack(channel, track, 0);
                channel.Source.timeSamples = channel.Source.clip.samples - channel.Source.clip.frequency / 10;
                float deadline = Time.realtimeSinceStartup + 10;
                while (channel.Source.isPlaying && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(channel.Source.isPlaying, Is.False, "The first clip must finish naturally.");

                channel.Tick(0, .5f, 100);
                Assert.That(channel.SelectWorldMusic(track, 279.999f), Is.False, "The same address, including a neighbouring zone, must wait.");
                Assert.That(channel.Starts, Is.EqualTo(1));
                Assert.That(channel.SelectWorldMusic(track, 280), Is.True, "Replay becomes eligible at exactly 180 seconds.");
                yield return WaitForTrack(channel, track, 280);
                Assert.That(channel.Starts, Is.EqualTo(2));

                channel.Source.Stop(); // Exercise another end without waiting for a second complete clip.
                channel.Tick(0, .5f, 300);
                Assert.That(channel.SelectWorldMusic(track, 301), Is.False);
                Assert.That(channel.SelectWorldMusic(destination, 301), Is.True);
                yield return WaitForTrack(channel, destination, 301);
                Assert.That(channel.Starts, Is.EqualTo(3));
                Assert.That(channel.SelectWorldMusic(track, 302), Is.True, "The former track is new again when arriving from a different track.");
                yield return WaitForTrack(channel, track, 302);
            }
            finally
            {
                lifetime.Cancel();
                Object.DestroyImmediate(owner);
            }
            yield return new ExitPlayMode();
        }

        static IEnumerator WaitForTrack(RetrobutionAudioChannel channel, string address, float now)
        {
            float deadline = Time.realtimeSinceStartup + 20;
            while ((channel.CurrentAddress != address || !channel.Source.isPlaying) && Time.realtimeSinceStartup < deadline)
            {
                channel.Tick(.1f, .5f, now);
                yield return null;
            }
            Assert.That(channel.CurrentAddress, Is.EqualTo(address));
            Assert.That(channel.Source.isPlaying, Is.True);
        }
    }
}
