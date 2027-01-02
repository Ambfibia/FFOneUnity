using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed partial class TextWindow
    {
        readonly HashSet<string> selected = new();
        readonly HashSet<Row> bound = new();
        string anchor;
        bool selectedRussian;
        [SerializeField] float split = .5f;
        Cell pending;
        IVisualElementScheduledItem reveal;

        sealed class Row
        {
            readonly VisualElement icon;
            readonly Image image;
            readonly Label kind;
            internal readonly Cell En, Ru;
            internal string Key;

            internal Row(TextWindow window, VisualElement root)
            {
                icon = root.Q(className: "text-icon");
                image = icon.Q<Image>();
                kind = icon.Q<Label>();
                icon.RegisterCallback<ClickEvent>(_ => EditorGUIUtility.systemCopyBuffer = Key);
                En = new Cell(window, this, root.Q(className: "text-en"), false);
                Ru = new Cell(window, this, root.Q(className: "text-ru"), true);
            }

            internal void Bind(TextWindow window, string key)
            {
                Key = key;
                var art = window.context.Icon(key, window.mode.index == 1);
                image.image = art.image;
                image.EnableInClassList(Hidden, !art.image);
                kind.text = art.label;
                kind.EnableInClassList(Hidden, art.image);
                icon.tooltip = $"{art.tooltip}\n{key}\nЩелчок — копировать ключ".TrimStart();
                En.Bind(window);
                Ru.Bind(window);
            }
        }

        sealed class Cell
        {
            readonly VisualElement column;
            readonly Label original;
            IVisualElementScheduledItem blink;
            internal readonly TextField Field;
            internal readonly Row Row;
            internal readonly bool Russian;
            internal string Key => Row.Key;

            internal Cell(TextWindow window, Row row, VisualElement column, bool ru)
            {
                Row = row;
                Russian = ru;
                this.column = column;
                original = column.Q<Label>(className: "author-note");
                Field = column.Q<TextField>();
                Field.textSelection.selectAllOnFocus = false;
                Field.textSelection.selectAllOnMouseUp = false;
                Field.textSelection.doubleClickSelectsWord = true;
                Field.RegisterCallback<PointerDownEvent>(evt => window.Pointer(this, evt), TrickleDown.TrickleDown);
                Field.RegisterCallback<FocusInEvent>(_ =>
                {
                    if (Key != null && !window.IsSelected(this)) window.Select(Key, ru);
                    if (Field.isReadOnly) return;
                    blink ??= Field.schedule.Execute(Blink).Every(500);
                    ResetCaret();
                });
                Field.RegisterValueChangedCallback(_ =>
                {
                    if (Key == null || window.preview != null) return;
                    ResetCaret();
                    window.CancelRequest();
                    window.pending = Field.value == window.table.Get(Key, ru) ? null : this;
                    window.hasUnsavedChanges = window.pending != null || window.table.Dirty;
                });
                Field.RegisterCallback<FocusOutEvent>(_ =>
                {
                    StopCaret();
                    if (window.pending == this) window.Run(() => window.Commit());
                });
                Field.RegisterCallback<ContextualMenuPopulateEvent>(evt => window.Menu(this, evt), TrickleDown.TrickleDown);
                Field.RegisterCallback<KeyDownEvent>(evt => window.EditKey(this, evt), TrickleDown.TrickleDown);
            }

            void Blink()
            {
                Field.EnableInClassList("caret-off", !Field.textSelection.HasSelection() && !Field.ClassListContains("caret-off"));
            }

            void ResetCaret()
            {
                Field.RemoveFromClassList("caret-off");
                blink?.ExecuteLater(500);
            }

            void StopCaret()
            {
                blink?.Pause();
                Field.RemoveFromClassList("caret-off");
                Field.textSelection.selectAllOnFocus = false;
            }

            internal void Bind(TextWindow window)
            {
                Resize(window.split);
                Field.isReadOnly = window.preview != null;
                original.EnableInClassList(Hidden, window.preview == null);
                if (window.preview != null) original.text = window.table.Get(Key, Russian);
                string text = window.Value(Key, Russian);
                if (Field.value != text) Field.SetValueWithoutNotify(text);
                Mark(window);
            }

            internal void Resize(float fraction) => column.style.flexGrow = Russian ? 1 - fraction : fraction;
            internal void Mark(TextWindow window) => Field.EnableInClassList("marked", window.IsSelected(this));

            internal void Unbind()
            {
                // A recycled field must not bring its old caret or selection to a different key.
                StopCaret();
                ((TextElement)Field.textEdition).Blur();
                Field.textSelection.SelectNone();
            }
        }

        void InitTable()
        {
            var template = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(Folder + "TextRow.uxml");
            list.makeItem = () =>
            {
                var element = template.Instantiate();
                element.userData = new Row(this, element);
                return element;
            };
            list.bindItem = (element, index) =>
            {
                var row = (Row)element.userData;
                bound.Add(row);
                row.Bind(this, visible[index]);
            };
            list.unbindItem = (element, _) =>
            {
                var row = (Row)element.userData;
                bound.Remove(row);
                if (pending?.Row == row) Run(() => Commit());
                row.En.Unbind();
                row.Ru.Unbind();
                row.Key = null;
            };
            list.itemsSource = visible;
            list.RegisterCallback<FocusOutEvent>(_ => list.schedule.Execute(RefreshAfterEdit));
            var divider = view.Q(className: "text-divider");
            divider.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.clickCount == 2) Resize(.5f);
                else divider.CapturePointer(evt.pointerId);
                evt.StopPropagation();
            });
            divider.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!divider.HasPointerCapture(evt.pointerId)) return;
                float width = enHeader.layout.width + ruHeader.layout.width;
                if (width > 0) Resize((evt.position.x - enHeader.worldBound.xMin - divider.layout.width * .5f) / width);
            });
            divider.RegisterCallback<PointerUpEvent>(evt => divider.ReleasePointer(evt.pointerId));
            Resize(split);
        }

        void Resize(float fraction)
        {
            split = Mathf.Clamp(fraction, .2f, .8f);
            enHeader.style.flexGrow = split;
            ruHeader.style.flexGrow = 1 - split;
            foreach (var row in bound)
            {
                row.En.Resize(split);
                row.Ru.Resize(split);
            }
        }

        void UpdateCount()
        {
            count.text = $"{visible.Count:N0} / {table.Keys.Count:N0}" +
                (selected.Count > 1 ? $"   ·   {(selectedRussian ? "RU" : "EN")} × {selected.Count}" : "");
        }

        bool IsSelected(Cell cell) => selectedRussian == cell.Russian && selected.Contains(cell.Key);

        void PaintSelection()
        {
            foreach (var row in bound)
            {
                row.En.Mark(this);
                row.Ru.Mark(this);
            }
            UpdateCount();
        }

        void ClearSelection()
        {
            reveal?.Pause();
            anchor = null;
            selected.Clear();
        }

        void Select(string key, bool ru, bool toggle = false, bool range = false)
        {
            if (selectedRussian != ru) ClearSelection();
            selectedRussian = ru;
            int start = range && anchor != null ? visible.IndexOf(anchor) : -1;
            if (start >= 0)
            {
                int end = visible.IndexOf(key);
                if (!toggle) selected.Clear();
                for (int i = Math.Min(start, end); i <= Math.Max(start, end); ++i) selected.Add(visible[i]);
            }
            else
            {
                anchor = key;
                if (!toggle) selected.Clear();
                if (!selected.Add(key)) selected.Remove(key);
            }
            PaintSelection();
        }

        void Pointer(Cell cell, PointerDownEvent evt)
        {
            reveal?.Pause();
            if (evt.button == 1)
            {
                // A right click on the opposite column targets the same non-contiguous rows.
                if (selected.Contains(cell.Key))
                {
                    selectedRussian = cell.Russian;
                    PaintSelection();
                }
                else Select(cell.Key, cell.Russian);
                return;
            }
            if (evt.button != 0) return;
            bool toggle = evt.ctrlKey || evt.commandKey;
            if (toggle || evt.shiftKey)
            {
                evt.StopImmediatePropagation();
                list.Focus();
            }
            Select(cell.Key, cell.Russian, toggle, evt.shiftKey);
        }

        void Reveal(string key, bool ru, bool edit)
        {
            reveal?.Pause();
            int index = visible.IndexOf(key);
            if (index < 0) return;
            if (edit) Select(key, ru);
            list.ScrollToItem(index);
            if (!edit) return;
            bool FocusRow()
            {
                var row = bound.FirstOrDefault(item => item.Key == key);
                if (row == null) return false;
                var field = (ru ? row.Ru : row.En).Field;
                // When Enter is still being dispatched, Unity processes the focus change later.
                field.textSelection.selectAllOnFocus = true;
                field.Focus();
                field.SelectAll();
                return true;
            }
            if (FocusRow()) return;
            // Off-screen rows are bound during layout after the scroll request.
            int attempts = 0;
            reveal = list.schedule.Execute(() =>
            {
                if (!this || ++attempts > 12 || FocusRow()) reveal.Pause();
            }).Every(16);
        }

        void EditKey(Cell cell, KeyDownEvent evt)
        {
            if (preview != null || evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter)) return;
            evt.StopImmediatePropagation();
            if (evt.shiftKey)
            {
                var field = cell.Field;
                int start = Math.Min(field.cursorIndex, field.selectIndex);
                int end = Math.Max(field.cursorIndex, field.selectIndex);
                field.value = field.value[..start] + "\n" + field.value[end..];
                field.SelectRange(start + 1, start + 1);
                return;
            }
            Run(() =>
            {
                int index = visible.IndexOf(cell.Key);
                if (index < 0) return;
                string next = index + 1 < visible.Count ? visible[index + 1] : null;
                bool edited = pending != null;
                Commit();
                if (edited && (mode.index != 0 || search.value.Length != 0 || sortRussian.HasValue))
                {
                    ClearSelection();
                    Rebuild();
                }
                if (next != null) Reveal(next, cell.Russian, true);
                else list.Focus();
            });
        }

        void Commit(bool autosave = true)
        {
            if (pending == null) return;
            var cell = pending;
            pending = null;
            Apply(new[] { cell.Key }, cell.Russian, new[] { cell.Field.value }, autosave);
        }

        void Apply(string[] keys, bool ru, string[] values, bool autosave = true)
        {
            int changes = table.Apply(keys, ru, values, replace.value);
            hasUnsavedChanges = table.Dirty;
            if (changes == 0) return;
            // Keep the text editor and its native caret alive while updating duplicates.
            foreach (var row in bound)
            {
                var field = (ru ? row.Ru : row.En).Field;
                string text = table.Get(row.Key, ru);
                if (field.value != text) field.SetValueWithoutNotify(text);
            }
            Status($"Изменено строк — {changes:N0}.");
            list.schedule.Execute(RefreshAfterEdit);
            if (autosave && auto.value && table.Dirty) SaveChanges();
        }
    }
}
