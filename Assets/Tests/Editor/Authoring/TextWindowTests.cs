using System.Collections;
using System.Linq;
using FFOne.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class TextWindowTests
    {
        static void Click(VisualElement root, string role)
        {
            var button = root.Q<Button>(className: role);
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }

        static void Select(TextField field, EventModifiers modifiers)
        {
            var target = (TextElement)field.textEdition;
            var input = new Event
            {
                type = EventType.MouseDown, button = 0, clickCount = 1,
                mousePosition = target.worldBound.center, modifiers = modifiers
            };
            using (var evt = PointerDownEvent.GetPooled(input))
            {
                evt.target = target;
                target.SendEvent(evt);
            }
            input.type = EventType.MouseUp;
            using (var evt = PointerUpEvent.GetPooled(input))
            {
                evt.target = target;
                target.SendEvent(evt);
            }
        }

        [UnityTest]
        public IEnumerator TableKeepsContextAndSelectionWhileEditingWithoutSaving()
        {
            var window = ScriptableObject.CreateInstance<TextWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(50, 50, 940, 670);
                var root = window.rootVisualElement;
                var list = root.Q<ListView>();
                var search = root.Q<TextField>(className: "author-search");
                root.Q<DropdownField>(className: "text-mode").index = 2;
                search.value = "26";
                var initial = list.itemsSource.Cast<string>().ToArray();
                CollectionAssert.Contains(initial, "content.mission.task.14.title");
                Click(root, "text-ru");
                var sorted = list.itemsSource.Cast<string>().ToArray();
                Click(root, "text-ru");
                Assert.AreNotEqual(sorted[0], list.itemsSource[0]);
                Click(root, "text-icon");
                CollectionAssert.AreEqual(initial, list.itemsSource);
                Click(root, "text-find");
                root.Q<TextField>(className: "text-needle").value = "Ben";
                Click(root, "text-next");
                var status = root.Q<Label>(className: "author-status");
                string first = status.text;
                CollectionAssert.Contains(initial, first);
                Click(root, "text-next");
                Assert.AreNotEqual(first, status.text);
                CollectionAssert.AreEqual(initial, list.itemsSource);
                Click(root, "text-close");
                root.Q<DropdownField>(className: "text-mode").index = 0;
                search.value = "";
                yield return null;
                yield return null;
                TextField Cell(int i, bool ru = true) => list.GetRootElementForIndex(i)
                    .Q(className: ru ? "text-ru" : "text-en").Q<TextField>();
                Select(Cell(0), EventModifiers.None);
                Select(Cell(2), EventModifiers.Control);
                Assert.IsTrue(Cell(0).ClassListContains("marked"));
                Assert.IsFalse(Cell(1).ClassListContains("marked"));
                Assert.IsTrue(Cell(2).ClassListContains("marked"));
                Select(Cell(2), EventModifiers.Control);
                Assert.IsFalse(Cell(2).ClassListContains("marked"));
                Select(Cell(2), EventModifiers.Control);
                Select(Cell(4), EventModifiers.Shift);
                Assert.AreEqual(3, list.Query<TextField>(className: "marked").ToList().Count);
                Select(Cell(1, false), EventModifiers.Control);
                Assert.AreSame(Cell(1, false), list.Query<TextField>(className: "marked").ToList().Single());
                Assert.IsFalse(window.hasUnsavedChanges);
                var field = Cell(0);
                field.Focus();
                field.value = "Новая строка";
                using (var enter = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return }))
                {
                    enter.target = (TextElement)field.textEdition;
                    field.SendEvent(enter);
                }
                yield return null;
                yield return null;
                Assert.IsTrue(window.hasUnsavedChanges);
                Assert.IsTrue(Cell(1).ClassListContains("marked"));
                Assert.AreEqual(Cell(1).value.Length, Mathf.Abs(Cell(1).cursorIndex - Cell(1).selectIndex));
                using (var newline = KeyDownEvent.GetPooled(new Event
                    { type = EventType.KeyDown, keyCode = KeyCode.Return, modifiers = EventModifiers.Shift }))
                {
                    newline.target = (TextElement)Cell(1).textEdition;
                    Cell(1).SendEvent(newline);
                }
                Assert.AreEqual("\n", Cell(1).value);
                search.value = "Новая строка";
                Assert.AreEqual("content.appearance.female.face.2.name", list.itemsSource[0]);
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }
    }
}
