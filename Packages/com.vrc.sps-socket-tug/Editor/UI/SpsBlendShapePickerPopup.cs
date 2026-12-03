using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Vrc.SpsSocketTug.Editor.UI
{
    /// <summary>
    /// 可搜索的形态键选择器弹窗（支持 700+ 形态键瞬时过滤与当前权重显示）。
    /// 彻底取代手打形态键名称的痛点。
    /// </summary>
    internal sealed class SpsBlendShapePickerPopup : PopupWindowContent
    {
        private readonly SkinnedMeshRenderer _renderer;
        private readonly string _currentName;
        private readonly Action<string> _onSelected;
        private readonly List<Entry> _allEntries = new List<Entry>();
        private readonly List<Entry> _filtered = new List<Entry>();

        private string _search = string.Empty;
        private Vector2 _scroll;
        private bool _focusedSearch;

        private struct Entry
        {
            public int Index;
            public string Name;
            public float CurrentWeight;
        }

        public static void Show(Rect activatorRect, SkinnedMeshRenderer renderer, string currentName, Action<string> onSelected)
        {
            var popup = new SpsBlendShapePickerPopup(renderer, currentName, onSelected);
            PopupWindow.Show(activatorRect, popup);
        }

        private SpsBlendShapePickerPopup(SkinnedMeshRenderer renderer, string currentName, Action<string> onSelected)
        {
            _renderer = renderer;
            _currentName = currentName ?? string.Empty;
            _onSelected = onSelected;

            var mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh != null)
            {
                var count = mesh.blendShapeCount;
                for (var i = 0; i < count; i++)
                {
                    _allEntries.Add(new Entry
                    {
                        Index = i,
                        Name = mesh.GetBlendShapeName(i),
                        CurrentWeight = renderer.GetBlendShapeWeight(i)
                    });
                }
            }

            RebuildFilter();
        }

        public override Vector2 GetWindowSize()
        {
            return new Vector2(310f, 360f);
        }

        private void RebuildFilter()
        {
            _filtered.Clear();
            var q = (_search ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(q))
            {
                _filtered.AddRange(_allEntries);
                return;
            }

            for (var i = 0; i < _allEntries.Count; i++)
            {
                var e = _allEntries[i];
                if (e.Name != null && e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _filtered.Add(e);
                }
            }
        }

        public override void OnGUI(Rect rect)
        {
            GUILayout.BeginArea(new Rect(6f, 6f, rect.width - 12f, rect.height - 12f));

            // 顶部搜索栏
            EditorGUILayout.BeginHorizontal();
            GUI.SetNextControlName("SpsBsSearch");
            var nextSearch = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
            if (nextSearch != _search)
            {
                _search = nextSearch;
                RebuildFilter();
                _scroll = Vector2.zero;
            }

            if (GUILayout.Button(SpsTugL10n.T("清空", "クリア", "Clear", "지우기"), EditorStyles.miniButton, GUILayout.Width(44f)))
            {
                _onSelected?.Invoke(string.Empty);
                editorWindow.Close();
                return;
            }

            EditorGUILayout.EndHorizontal();

            if (!_focusedSearch)
            {
                EditorGUI.FocusTextInControl("SpsBsSearch");
                _focusedSearch = true;
            }

            var meshName = _renderer != null && _renderer.sharedMesh != null
                ? _renderer.sharedMesh.name
                : SpsTugL10n.T("<未指定网格>", "<メッシュ未設定>", "<No Mesh>", "<메시 미지정>");
            GUILayout.Label(
                SpsTugL10n.T(
                    $"网格：{meshName}  |  匹配 {_filtered.Count} / {_allEntries.Count} 个形态键",
                    $"メッシュ：{meshName}  |  {_filtered.Count} / {_allEntries.Count} 件",
                    $"Mesh: {meshName}  |  {_filtered.Count} / {_allEntries.Count} BlendShapes",
                    $"메시: {meshName}  |  {_filtered.Count} / {_allEntries.Count} 블렌드셰이프"),
                EditorStyles.miniLabel);
            EditorGUILayout.Space(2f);

            if (_allEntries.Count == 0)
            {
                EditorGUILayout.HelpBox(SpsTugL10n.T(
                    "目标网格上没有可用的形态键（BlendShapes）。请先指定正确的 Target Mesh。",
                    "対象メッシュに利用可能なシェイプキー（BlendShape）がありません。Target Mesh を確認してください。",
                    "No BlendShapes found on the target mesh. Please assign a valid Target Mesh first.",
                    "대상 메시에 사용 가능한 블렌드셰이프가 없습니다. Target Mesh를 먼저 지정하세요."), MessageType.Info);
            }
            else if (_filtered.Count == 0)
            {
                EditorGUILayout.HelpBox(SpsTugL10n.T(
                    $"没有匹配「{_search}」的形态键。",
                    $"「{_search}」に一致するシェイプキーがありません。",
                    $"No BlendShapes match \"{_search}\".",
                    $"\"{_search}\"와 일치하는 블렌드셰이프가 없습니다."), MessageType.None);
            }
            else
            {
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                var rowStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fixedHeight = 22f,
                    padding = new RectOffset(8, 8, 2, 2)
                };

                // 虚拟化限制：搜索结果过多时先渲染前 250 条，保持流畅
                var limit = Mathf.Min(_filtered.Count, 250);
                for (var i = 0; i < limit; i++)
                {
                    var e = _filtered[i];
                    var isCurrent = string.Equals(e.Name, _currentName, StringComparison.Ordinal);
                    var prevBg = GUI.backgroundColor;
                    if (isCurrent) GUI.backgroundColor = new Color(0.35f, 0.65f, 1f, 1f);

                    var label = isCurrent ? "✓ " + e.Name : e.Name;
                    if (e.CurrentWeight > 0.1f) label += $"  ({e.CurrentWeight:F0}%)";

                    if (GUILayout.Button(label, rowStyle))
                    {
                        _onSelected?.Invoke(e.Name);
                        editorWindow.Close();
                        GUI.backgroundColor = prevBg;
                        break;
                    }

                    GUI.backgroundColor = prevBg;
                }

                if (_filtered.Count > limit)
                {
                    var rem = _filtered.Count - limit;
                    GUILayout.Label(SpsTugL10n.T(
                        $"…… 还有 {rem} 个，请输入关键词进一步筛选",
                        $"…… 他 {rem} 件。キーワードで絞り込んでください",
                        $"... {rem} more. Type to filter further",
                        $"... 외 {rem}개. 키워드로 더 필터링하세요"), EditorStyles.centeredGreyMiniLabel);
                }

                EditorGUILayout.EndScrollView();
            }

            GUILayout.EndArea();
        }
    }
}
