using System;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class CombatBuffContentTests
    {
        static string Hash(byte[] bytes)
        { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""); }

        [TestCase(366, "d8d43bb3651c3354b9f147ab2c27c9d2", "ACAB2AF9C3FAEE26C91DCCE7C8AF340A7A1F88B36EE33BDE6D5244E4FA72ED7E")]
        [TestCase(368, "ec51a3a34b667354d8b2db174b13ad3c", "61FCCBA7A8E2B4DC78B8B613F413DB5C6D66D104FD9F7C6C9ED0503383B0D0E9")]
        [TestCase(370, "7f13c8ee7000e3948bab72862505535f", "DE1E34BD6FBC837177D0F5DC18ED57DACF756B9B604542BD39ADD78791022F41")]
        [TestCase(376, "d67f481aa25c99e44b700ee9e53ba5bf", "09B791CA46D967FC19718162D791A7A6FCCBB867B79A56ABDC27BED04B7D231A")]
        [TestCase(411, "c2cb32154dfd2a84fb36d08a65303442", "041C3598DE6D387C5DD73E3A6E1D04FDEAC82F8A62AF06EB9D00B7BE116A5D6F")]
        [TestCase(412, "e58b093ce60fdb64d96a3bcbbd035427", "51A3794EA8535B9D10EDE6B898F575D8D0E472D0530D713C0B40DFA75F35A35F")]
        [TestCase(429, "c624270063802524f8b3b1c32a472386", "05EE5EBB2F9656DE8E33D2C075DAF162D217BCB0A9B87A54A1DEE2196BF244CA")]
        [TestCase(431, "73ac56a22f2af584b8cc73c4f4397432", "1B8CDE51C7F8FC278EB8B0AE9F79E2ED40F56DE1D328A0AC28E8D6E9E267F99C")]
        [TestCase(434, "da82586630156804ba14ddf0188eb9c5", "C9710F9FBE2C68CEEDC6361FB147B131735D4B9048920162BC52A72B4B2D770D")]
        [TestCase(435, "5664da62c2e06d94db57474e1a3cb1fb", "85CC0B4920BFB7BA7BB94FCB150B1901230D9D95E53AB5CDBFD5E9F4642BC94B")]
        [TestCase(436, "b3798daf003c4eb4f928ba31b5ba3321", "CA111D8C5D5C5D0B7C2494EE6E6295865FFFB09B68CB2D9E3B33D8568BEECBA8")]
        [TestCase(441, "44d36ccc08e87b9439efd8643ed3011c", "B656961DF4A2DCDA2B5517900EF914B28239A3E6A5C1A87E4812B87F1B96A2CB")]
        [TestCase(447, "0a9e1759ab70d8f4086a378d522e31d0", "C3CEA6A573089F031904734DD195EC7E123B5DE021723F785323EA1592E618A4")]
        [TestCase(714, "2a5be16ade5856c4c86c010652e37be9", "4D34E16FADD3C218A485E55DC5324F360504B3D04881BF707E41E6FC86F3264B")]
        [TestCase(805, "8afe6c6b4adaec0448f9cffeb8ba91d6", "956271268517F1D7F397F21922140EFE7645C38DD0A65EC04C3EF3C590C53CF1")]
        public void PublishedBuffClosureRetainsAcceptedDataAndSpawnsValidRenderers(int id, string guid, string digest)
        {
            string identity = "map/shared/effects/es" + id + ".closure.json";
            var document = NativeData.Load(identity);
            Assert.That(document, Is.Not.Null, "Missing native effect data ES" + id);
            Assert.That(document.Identity, Is.EqualTo(identity));
            Assert.That((int)document.ToToken()["effectId"], Is.EqualTo(id));
            string asset = AssetDatabase.GetAssetPath(document);
            Assert.That(AssetDatabase.AssetPathToGUID(asset), Is.EqualTo(guid));
            Assert.That(Hash(Encoding.UTF8.GetBytes(document.ToJson())), Is.EqualTo(digest));
            var parent = new GameObject("Buff closure contract ES" + id);
            try
            {
                var spawned = NativeCombatEffect.Spawn(parent.transform, id, 1f, false, null, -1f);
                Assert.That(spawned, Is.Not.Null);
                var playback = spawned.GetComponent<TutorialEffectPlayback>();
                Assert.That(playback, Is.Not.Null);
                // Edit-mode rendering still exercises initial emit, shader decoding,
                // authored material curves and mesh geometry without a frame timer.
                typeof(TutorialEffectPlayback).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(playback, null);
                var renderers = spawned.GetComponentsInChildren<Renderer>(true);
                Assert.That(renderers.Length, Is.GreaterThan(0), "No native geometry for ES" + id);
                foreach (var renderer in renderers)
                    foreach (var material in renderer.sharedMaterials)
                    {
                        Assert.That(material, Is.Not.Null);
                        Assert.That(material.shader, Is.Not.Null);
                        Assert.That(ShaderUtil.ShaderHasError(material.shader), Is.False, "ES" + id + " " + material.name);
                    }
            }
            finally { UnityEngine.Object.DestroyImmediate(parent); }
        }
    }
}
