using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Tutorial;
using UnityEngine;

namespace FFOne.Content
{
    /// <summary>GameFrame.LoadVehicle's persistent effects on exact tag01–tag04 model sockets.</summary>
    public sealed class NativeVehicleExhaust : MonoBehaviour
    {
        readonly List<TutorialEffectAssets> definitions = new();
        public int TrailCount { get; private set; }
        public string Style { get; private set; }

        static string ResolveStyle(string modelPath)
        {
            var segments = modelPath.Split('/');
            if (segments.Contains("vehicle_hoverboard")) return "board";
            return segments.Any(p => p is "vehicle_cloud" or "vehicle_hoverboard2") ? "cloud" : "standard";
        }

        internal static async Task PreloadAsync(string modelPath, CancellationToken token)
        {
            string style = ResolveStyle(modelPath);
            if (!await EffectPrefabs.GetAsync(EffectPrefabs.VehicleResource(style), token))
                throw new InvalidOperationException("Publish native vehicle exhaust " + style);
        }

        internal void Initialize(string modelPath)
        {
            Style = ResolveStyle(modelPath);
            var published = EffectPrefabs.Load(EffectPrefabs.VehicleResource(Style));
            if (!published) throw new InvalidOperationException("Publish native vehicle exhaust " + Style);
            foreach (var socket in GetComponentsInChildren<Transform>(true).Where(t => t.name is "tag01" or "tag02" or "tag03" or "tag04").ToArray())
            {
                var definition=TutorialEffectAssets.FromDefinition(published,defaultModel:true);
                definitions.Add(definition);
                var effect = definition.Instantiate(null);
                effect.name = "Vehicle exhaust " + Style + " " + socket.name;
                effect.transform.SetPositionAndRotation(socket.position, socket.rotation);
                effect.transform.SetParent(socket, true);
                effect.Initialize(definition, 1, Camera.main);
                foreach (var node in effect.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
                TrailCount++;
            }
        }
        void OnDestroy()
        {
            foreach (var definition in definitions) definition.Dispose(); definitions.Clear();
        }
    }
}
