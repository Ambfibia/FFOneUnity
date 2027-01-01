using System;
using FFOne.Content;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Loads an authored screen without losing styles attached to its template container.</summary>
    public static class FFView
    {
        internal static VisualTreeAsset LoadTemplate(string address)
        {
            var asset = ContentAssets.Load<VisualTreeAsset>(address);
            return asset ? asset : throw new InvalidOperationException("Missing UI view: " + address);
        }

        internal static VisualElement InstantiateRoot(string address) => InstantiateRoot<VisualElement>(address);

        internal static T InstantiateRoot<T>(string address) where T : VisualElement =>
            InstantiateRoot<T>(LoadTemplate(address));

        internal static T InstantiateRoot<T>(VisualTreeAsset template) where T : VisualElement
        {
            var tree = template.Instantiate();
            if (tree.childCount != 1 || tree[0] is not T root)
                throw new InvalidOperationException($"UI view '{template.name}' requires one {typeof(T).Name} root.");
            return Detach(tree, root);
        }

        public static VisualElement Instantiate(string address, string rootName)
        {
            return Instantiate(address, tree => Require<VisualElement>(tree, rootName));
        }

        internal static VisualElement InstantiateClass(string address, string role) =>
            Instantiate(address, tree => RequireClass<VisualElement>(tree, role));

        internal static VisualElement OptionalClass(string address, string role) =>
            Instantiate(address, tree => tree.Q<VisualElement>(className: role));

        internal static VisualElement Instantiate(string address, Func<TemplateContainer, VisualElement> select)
        {
            var tree = LoadTemplate(address).Instantiate();
            var root = select(tree);
            return root == null ? null : Detach(tree, root);
        }

        static T Detach<T>(TemplateContainer tree, T root) where T : VisualElement
        {
            for (int i = 0; i < tree.styleSheets.count; i++)
                if (!root.styleSheets.Contains(tree.styleSheets[i])) root.styleSheets.Add(tree.styleSheets[i]);
            root.RemoveFromHierarchy();
            return root;
        }

        internal static T RequireClass<T>(VisualElement root, string role) where T : VisualElement
        {
            return root.Q<T>(className: role) ??
                throw new InvalidOperationException($"UI view '{root.name}' requires {typeof(T).Name} with class '{role}'.");
        }

        public static T Require<T>(VisualElement root, string name) where T : VisualElement
        {
            var element = root.Q<T>(name);
            if (element == null) throw new InvalidOperationException($"UI view '{root.name}' requires {typeof(T).Name} '{name}'.");
            return element;
        }
    }
}
