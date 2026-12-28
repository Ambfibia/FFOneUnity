using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    internal sealed class PanelTestRig
    {
        public VisualElement Root { get; private set; }

        public PanelTestRig(GameObject owner, PanelSettings settings)
        {
            var renderer = owner.AddComponent<PanelRenderer>();
            renderer.panelSettings = settings;
            renderer.RegisterUIReloadCallback(OnPanelReady);
            owner.SetActive(true);
        }

        void OnPanelReady(PanelRenderer renderer, VisualElement root, int version)
        {
            Root = root;
            renderer.UnregisterUIReloadCallback(OnPanelReady);
        }

        public IEnumerator WaitForRoot()
        {
            for (int frame = 0; frame < 10 && Root == null; frame++) yield return null;
            Assert.That(Root?.panel, Is.Not.Null, "The renderer must attach its UI before binding the view.");
        }
    }
}
