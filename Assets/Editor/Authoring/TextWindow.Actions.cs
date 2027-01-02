using System;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Editor
{
    internal sealed partial class TextWindow
    {
        CancellationTokenSource request;

        string[] SelectedKeys() => visible.Where(selected.Contains).ToArray();

        void KeyDown(KeyDownEvent evt)
        {
            Action action = null;
            bool enter = evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter;
            var target = evt.target as VisualElement;
            if (evt.actionKey && evt.keyCode == KeyCode.F) action = ShowFind;
            else if (evt.actionKey && evt.keyCode == KeyCode.S && preview == null) action = SaveChanges;
            else if (evt.keyCode == KeyCode.F3 || enter && popup.Contains(target)) action = FindNext;
            else if (enter && create.Contains(target)) action = AddKey;
            else if (evt.keyCode == KeyCode.Escape) action = () =>
            {
                popup.AddToClassList(Hidden);
                create.AddToClassList(Hidden);
                CancelRequest();
            };
            else if (evt.keyCode == KeyCode.F12 && preview == null) action = () => LanguageAction(true);
            else if (evt.actionKey && (list == target || list.Contains(target)) && selected.Count != 0)
            {
                var cell = target?.GetFirstAncestorOfType<TextField>();
                if (selected.Count == 1 && cell != null &&
                    (cell.cursorIndex != cell.selectIndex || evt.keyCode == KeyCode.V)) return;
                action = evt.keyCode switch
                {
                    KeyCode.C => () => Copy(false),
                    KeyCode.X when preview == null => () => Copy(true),
                    KeyCode.V when preview == null => Paste,
                    _ => null
                };
            }
            if (action == null) return;
            evt.StopImmediatePropagation();
            Run(action);
        }

        void Menu(Cell cell, ContextualMenuPopulateEvent evt)
        {
            if (!IsSelected(cell)) Select(cell.Key, cell.Russian);
            var menu = evt.menu;
            bool writable = preview == null;
            void Append(string title, Action run, bool enabled = true) =>
                menu.AppendAction(title, _ => Run(run), enabled ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);

            // Native text editing still owns a selected word or fragment within one field.
            if (selected.Count > 1 || cell.Field.cursorIndex == cell.Field.selectIndex)
            {
                evt.StopImmediatePropagation();
                menu.ClearItems();
                Append("Вырезать", () => Copy(true), writable);
                Append("Копировать", () => Copy(false));
                Append("Вставить", Paste, writable);
                menu.AppendSeparator();
            }
            string key = cell.Key;
            Append("Копировать ключ", () => EditorGUIUtility.systemCopyBuffer = key);
            Append("Правописание и пунктуация…", () => LanguageAction(false), selected.Count == 1);
            Append("Перевести в Google Translate    F12", () => LanguageAction(true), writable && selected.Count <= 100);
        }

        void Copy(bool cut)
        {
            Commit();
            string[] keys = SelectedKeys();
            string[] values = keys.Select(key => Value(key, selectedRussian)).ToArray();
            EditorGUIUtility.systemCopyBuffer = keys.Length == 1 ? values[0] : TextTable.Copy(values);
            if (cut) Apply(keys, selectedRussian, new string[keys.Length]);
            else Status($"Скопировано строк — {keys.Length}.");
        }

        void Paste()
        {
            Commit();
            string[] keys = SelectedKeys();
            string text = EditorGUIUtility.systemCopyBuffer;
            string[] lines = keys.Length == 1 ? new[] { text } : TextTable.Paste(text);
            if (lines.Length != keys.Length)
                throw new InvalidDataException($"В буфере строк — {lines.Length}, выделено — {keys.Length}. Вставка отменена.");
            Apply(keys, selectedRussian, lines);
        }

        void CancelRequest()
        {
            if (request == null) return;
            request.Cancel();
            request = null;
            Status("Запрос отменён.");
        }

        void LanguageAction(bool translate)
        {
            Commit();
            StartRequest(translate);
        }

        async void StartRequest(bool translate)
        {
            string[] keys = SelectedKeys();
            bool ru = selectedRussian;
            if (keys.Length == 0 || keys.Length > (translate ? 100 : 1))
            {
                Status(translate ? "Для перевода выделите от 1 до 100 строк." : "Для проверки выделите одну строку.", true);
                return;
            }

            CancelRequest();
            using var current = request = new CancellationTokenSource();
            int revision = table.Revision;
            bool propagate = replace.value;
            bool Current() => this && request == current && table.Revision == revision && view.panel != null;
            try
            {
                Status(translate ? "Перевод в Google Translate…" : "Проверка в LanguageTool…");
                if (!translate)
                {
                    string report = await TextLanguageTools.CheckAsync(Value(keys[0], ru), ru, current.Token);
                    if (!Current()) return;
                    Status(keys[0]);
                    EditorUtility.DisplayDialog("Правописание и пунктуация", report, "Закрыть");
                    return;
                }
                string[] input = keys.Select(key => Value(key, ru)).ToArray();
                var result = await TextLanguageTools.TranslateAsync(input, ru, current.Token);
                if (!Current() || preview != null) return;
                if (propagate != replace.value)
                    Status("Режим автозамены изменился. Повторите перевод.", true);
                else Apply(keys, !ru, result);
            }
            catch (Exception ex)
            {
                if (this && request == current) Status(ex.Message, true);
            }
            finally
            {
                if (this && request == current) request = null;
            }
        }
    }
}
