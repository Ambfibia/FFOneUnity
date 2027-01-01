using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FFOne.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.World
{
    internal enum MotionField
    {
        VehicleType, VehicleClass, TopSpeed, UphillPenalty, DownhillBonusClasses, JumpPenalty, RunBonus,
        Rate0, Rate500, Rate1000, Rate1500, Brake, TurnLossPercent, FallAcceleration,
        AirSteering, CanJump, InstantTurn, Roughness, SlopeAngle, Drift, Resistance,
        CollisionReaction, CollisionPenalty, PostCollisionDuration, PostCollisionPenalty, AirActivation,
        WalkUphill, WalkDownhill, WalkUphillAngle, WalkDownhillAngle
    }

    internal enum VehicleMotionType
    {
        Board, Scooter, Glider, Car
    }

    internal enum VehicleClass
    {
        Normal, Racing, OffRoad, Road, Turbo
    }

    internal enum VehicleCollisionReaction
    {
        Stop, Dismount, Reflect, ReflectAndTurn
    }

    // Only overrides are saved. A reset continues following XDT and the general
    // movement preferences even when they change after this window was closed.
    internal sealed class MotionProfile
    {
        internal const float DefaultDownhillFraction = .2f;
        internal const float DefaultBrake = 1400;
        internal const float DefaultJumpPenalty = 10;
        internal const float DefaultRunBonus = 10;
        readonly Dictionary<MotionField, float> values = new();
        readonly VehicleMotionType defaultType;

        internal MotionProfile(VehicleMotionType defaultType = VehicleMotionType.Board)
        {
            this.defaultType = defaultType;
        }

        internal VehicleMotionType VehicleType => (VehicleMotionType)Get(MotionField.VehicleType, (int)defaultType);
        internal bool Wheeled => VehicleType is VehicleMotionType.Car or VehicleMotionType.Scooter;
        internal VehicleClass Class => (VehicleClass)Get(MotionField.VehicleClass, (int)VehicleClass.Normal);

        internal float Get(MotionField field, float fallback = -1) =>
            values.TryGetValue(field, out float value) ? value : fallback;

        internal bool Has(MotionField field) => values.ContainsKey(field);

        internal VehicleCollisionReaction CollisionReaction =>
            (VehicleCollisionReaction)Get(MotionField.CollisionReaction, (int)VehicleCollisionReaction.Stop);

        internal static float Default(MotionField field, float speed, JToken preferences) => field switch
        {
            MotionField.TopSpeed => speed,
            MotionField.UphillPenalty => NativePlayerMotor.ConfiguredUphillPenalty(preferences) * 100,
            MotionField.DownhillBonusClasses => speed * DefaultDownhillFraction,
            MotionField.Brake => DefaultBrake,
            MotionField.TurnLossPercent => 0,
            MotionField.FallAcceleration => 0,
            MotionField.JumpPenalty => DefaultJumpPenalty,
            MotionField.RunBonus => DefaultRunBonus,
            MotionField.CollisionReaction => (int)VehicleCollisionReaction.Stop,
            MotionField.CollisionPenalty or MotionField.PostCollisionDuration or MotionField.PostCollisionPenalty => 0,
            _ => -1
        };

        internal static bool Valid(MotionField field, float value)
        {
            if (!float.IsFinite(value)) return false;
            if (value == -1) return true;
            return field switch
            {
                MotionField.AirSteering or MotionField.CanJump or MotionField.InstantTurn or MotionField.AirActivation => value is 0 or 1,
                MotionField.VehicleType or MotionField.CollisionReaction => value is 0 or 1 or 2 or 3,
                MotionField.VehicleClass => value is 0 or 1 or 2 or 3 or 4,
                MotionField.TurnLossPercent or MotionField.Roughness or MotionField.Drift or MotionField.JumpPenalty or
                    MotionField.CollisionPenalty or MotionField.PostCollisionPenalty or MotionField.WalkUphill =>
                    value >= 0 && value <= 100,
                MotionField.SlopeAngle or MotionField.WalkUphillAngle or MotionField.WalkDownhillAngle =>
                    value >= 0 && value <= 90,
                MotionField.FallAcceleration => value > -NativePlayerMotor.Gravity * 100 && value <= 10000,
                MotionField.TopSpeed => value >= 1 && value <= 10000,
                >= MotionField.Rate0 and <= MotionField.Rate1500 => value >= .1f && value <= 100000,
                MotionField.RunBonus or MotionField.WalkDownhill =>
                    value >= 0 && value <= 1000,
                _ => value >= 0 && value <= 100000
            };
        }

        internal void Set(MotionField field, float value)
        {
            if (!Valid(field, value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == -1) Reset(field);
            else values[field] = value;
        }

        internal void Reset(MotionField field) => values.Remove(field);

        internal void CopyFrom(MotionProfile source)
        {
            if (this == source) return;
            values.Clear();
            foreach (var pair in source.values) values.Add(pair.Key, pair.Value);
        }

        internal JObject ToJson()
        {
            var json = new JObject();
            foreach (var pair in values) json[pair.Key.ToString()] = pair.Value;
            return json;
        }

        internal float OnFootScale(Vector3 normal, Vector3 direction)
        {
            float grade = PersonalVehicleMotion.Grade(normal, direction);
            bool uphill = grade < 0;
            float threshold = Get(uphill ? MotionField.WalkUphillAngle : MotionField.WalkDownhillAngle, 0);
            if (Vector3.Angle(normal, Vector3.up) < threshold) return 1;
            return 1 + grade * Get(uphill ? MotionField.WalkUphill : MotionField.WalkDownhill, 0) * .01f;
        }

        // Durations and acceleration use classes and seconds. Split a frame at
        // every class boundary so crossing 500 never borrows time from 500–1000.
        internal float Accelerate(float current, float maximum, float seconds)
        {
            while (current < maximum && seconds > 0)
            {
                int band = Mathf.FloorToInt(current / 500);
                float end = Mathf.Min(maximum, (band + 1) * 500);
                float rate = BandRate(band, maximum);
                float duration = (end - current) / rate;
                if (duration > seconds) return Mathf.Min(end, current + rate * seconds);
                current = end;
                seconds -= duration;
            }
            return Mathf.Min(current, maximum);
        }

        internal float BandRate(int band, float maximum)
        {
            float rate = band < 4 ? Get(MotionField.Rate0 + band) : -1;
            if (rate > 0) return rate;
            // Approximate the original .85 and 3 lerps at the midpoint of an
            // unconfigured band. The editor graph uses exactly the same rates.
            float end = Mathf.Min(maximum, (band + 1) * 500);
            return Mathf.Max(1, (maximum - (band * 500 + end) / 2) * 3.85f);
        }

        internal static float LastBandSpan(float maximum) => Mathf.Clamp(maximum - 1500, 0, 500);
    }

    internal sealed class MotionProfiles
    {
        const string Key = "FFOne.Admin.MotionProfiles.1";
        const int MaxFileSize = 512 * 1024;
        readonly Dictionary<int, MotionProfile> profiles = new();

        // Zero is reserved for the on-foot slope profile. Vehicle keys are XDT item IDs.
        internal MotionProfile For(int id)
        {
            if (!profiles.TryGetValue(id, out var profile))
            {
                var type = id == 0 ? VehicleMotionType.Board : GameplayUiCatalog.Load().DefaultVehicleType(id);
                profiles.Add(id, profile = new MotionProfile(type));
            }
            return profile;
        }

        internal string Serialize()
        {
            var rows = new JObject();
            foreach (var pair in profiles)
            {
                var values = pair.Value.ToJson();
                if (values.HasValues) rows[pair.Key.ToString(CultureInfo.InvariantCulture)] = values;
            }
            return rows.ToString(Formatting.Indented);
        }

        internal static MotionProfiles Parse(string text, IEnumerable<int> vehicleIds)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxFileSize) throw new InvalidDataException();
            var data = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            var profiles = new MotionProfiles();
            var vehicles = new HashSet<int>(vehicleIds);
            foreach (var row in data.Properties())
            {
                if (!int.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
                    id.ToString(CultureInfo.InvariantCulture) != row.Name || row.Value is not JObject fields ||
                    id != 0 && !vehicles.Contains(id))
                    throw new InvalidDataException(row.Name);
                var profile = profiles.For(id);
                foreach (var pair in fields.Properties())
                {
                    if (pair.Value.Type is not (JTokenType.Float or JTokenType.Integer))
                        throw new InvalidDataException(pair.Name);
                    var (key, value) = ReadSetting(id, fields, pair.Name, (float)pair.Value);
                    if (!Enum.TryParse<MotionField>(key, out var field) || !Enum.IsDefined(typeof(MotionField), field) ||
                        field.ToString() != key || (id == 0) != (field >= MotionField.WalkUphill) || !MotionProfile.Valid(field, value))
                        throw new InvalidDataException(pair.Name);
                    profile.Set(field, value);
                }
            }
            return profiles;
        }

        static (string key, float value) ReadSetting(int id, JObject fields, string key, float value)
        {
            if (key is not ("DownhillBonus" or "TurnLoss")) return (key, value);
            // Old files used percent downhill and classes per 90 degrees.
            // Match their loss at full speed and 135 degrees per second.
            bool downhill = key == "DownhillBonus";
            string converted = downhill ? nameof(MotionField.DownhillBonusClasses) : nameof(MotionField.TurnLossPercent);
            if (fields.ContainsKey(converted)) throw new InvalidDataException(key);
            if (value == -1) return (converted, value);
            if (!float.IsFinite(value) || value < 0 || value > (downhill ? 1000 : 100000))
                throw new InvalidDataException(key);

            var maximum = fields[nameof(MotionField.TopSpeed)];
            float speed = maximum?.Type is JTokenType.Float or JTokenType.Integer ? (float)maximum : -1;
            if (speed == -1) speed = GameplayUiCatalog.Load().Item(10, id)?.VehicleSpeed ?? 0;
            if (speed <= 0) throw new InvalidDataException(key);
            return (converted, downhill ? value * .01f * speed : Mathf.Min(100, value * 150 / speed));
        }

        internal static MotionProfiles Import(string path, IEnumerable<int> vehicleIds)
        {
            if (new FileInfo(path).Length > MaxFileSize) throw new InvalidDataException();
            return Parse(File.ReadAllText(path), vehicleIds);
        }

        internal void Export(string path)
        {
            // A failed write must leave the last exported settings usable.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, Serialize());
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        internal static MotionProfiles Load()
        {
            if (!PlayerPrefs.HasKey(Key)) return new MotionProfiles();
            try { return Parse(PlayerPrefs.GetString(Key), GameplayUiCatalog.Load().VehicleIds); }
            catch (Exception error) when (error is JsonException or InvalidDataException or OverflowException)
            {
                Debug.LogWarning("Invalid local motion settings: " + error.Message);
                return new MotionProfiles();
            }
        }

        internal void Save()
        {
            PlayerPrefs.SetString(Key, Serialize());
            PlayerPrefs.Save();
        }
    }
}
