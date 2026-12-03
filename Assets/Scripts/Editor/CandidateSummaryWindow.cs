// =====================================================================
// CandidateSummaryWindow.cs（エディタ拡張）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   採点を集計して表と棒グラフを表示するウィンドウです。2種類の採点を扱います。
//     ・影響度候補値評価モードの採点（ExperimentData/Candidate_*.csv）
//         メニュー「DynamicHighlights → 候補値評価を集計」
//     ・式の型の比較モードの採点（ExperimentData/ModelCompare_*.csv）
//         メニュー「DynamicHighlights → 型の比較の採点を集計」
//   どちらも
//     ・候補ごとの回数・平均・標準偏差を Candidate_summary.csv / ModelCompare_summary.csv に書き出し、
//     ・平均点の棒グラフ（ひげ＝標準偏差、点線＝基準の 5 点）を表示します。
//
// 【生データについて】
//   元の採点ファイル（…_評価者ID_日時.csv）は読むだけで、書き換えません。
//   集計結果は毎回作り直します。
//
// 【他のファイルとの関係】
//   Core/CandidateScores.cs（読み取りと計算）を使います。
// =====================================================================

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicHighlights.Core;
using UnityEditor;
using UnityEngine;

namespace DynamicHighlights.EditorTools
{
    /// <summary>
    /// 採点の集計と棒グラフを表示するウィンドウです。
    /// </summary>
    public class CandidateSummaryWindow : EditorWindow
    {
        /// <summary>どの採点を集計するか</summary>
        private enum Source
        {
            Candidates, // 影響度候補値評価
            Models,     // 式の型の比較
        }

        private const float BaselineScore = 5f;
        private const float MaxScore = 10f;

        private static readonly string[] SourceNames = { "影響度の候補", "式の型の比較" };

        private Source _source = Source.Candidates;
        private List<ScoreSummary> _allSummaries = new List<ScoreSummary>(); // 読み込んだすべての集計
        private List<ScoreSummary> _summaries = new List<ScoreSummary>();    // いま表示している集計
        private (DynamicModel model, WidthReference width) _shownGroup;      // 候補の表示で選んでいる式と幅の固定
        private int _fileCount;
        private string _summaryPath = "";
        private Vector2 _scroll;

        private static string DataFolder =>
            Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "ExperimentData");

        /// <summary>採点ファイル名の先頭</summary>
        private string FilePrefix => _source == Source.Candidates ? "Candidate_" : "ModelCompare_";

        [MenuItem("DynamicHighlights/候補値評価を集計", priority = 22)]
        public static void OpenCandidates()
        {
            Open(Source.Candidates);
        }

        [MenuItem("DynamicHighlights/型の比較の採点を集計", priority = 23)]
        public static void OpenModels()
        {
            Open(Source.Models);
        }

        private static void Open(Source source)
        {
            var window = GetWindow<CandidateSummaryWindow>("採点の集計");
            window.minSize = new Vector2(520f, 440f);
            window._source = source;
            window.Aggregate();
        }

        /// <summary>採点ファイルを読み込んで集計し、まとめの CSV を書き出します。</summary>
        private void Aggregate()
        {
            string summaryName = FilePrefix + "summary.csv";
            var scores = new List<ScoreEntry>();
            _fileCount = 0;
            if (Directory.Exists(DataFolder))
            {
                foreach (string path in Directory.GetFiles(DataFolder, FilePrefix + "*.csv"))
                {
                    if (Path.GetFileName(path) == summaryName) continue; // 集計結果は読まない
                    scores.AddRange(CandidateScores.ParseLines(File.ReadAllLines(path)));
                    _fileCount++;
                }
            }

            _allSummaries = CandidateScores.Summarize(scores);
            _summaryPath = "";
            if (_allSummaries.Count > 0)
            {
                _summaryPath = Path.Combine(DataFolder, summaryName);
                File.WriteAllLines(_summaryPath, CandidateScores.ToCsvLines(_allSummaries), new UTF8Encoding(true));
                // 選んでいる組のデータが無ければ、データがある組に切り替える
                if (_allSummaries.All(s => (s.Model, s.Width) != _shownGroup))
                {
                    _shownGroup = (_allSummaries[0].Model, _allSummaries[0].Width);
                }
            }
            SelectGroup(_shownGroup);
            Repaint();
        }

        /// <summary>
        /// 表示する集計を選びます。影響度の候補では、同じ k でも式や幅の固定が違えば別の集計なので、
        /// 1つの組だけを描きます。式の型の比較では、すべての組を並べて描きます。
        /// </summary>
        private void SelectGroup((DynamicModel model, WidthReference width) group)
        {
            _shownGroup = group;
            _summaries = _source == Source.Models
                ? _allSummaries.ToList()
                : _allSummaries.Where(s => (s.Model, s.Width) == group).ToList();
        }

        private static string DescribeGroup(DynamicModel model, WidthReference width)
        {
            string name = ExperimentPlan.DescribeModel(model);
            return width == WidthReference.Real ? name + "（r固定）" : name;
        }

        /// <summary>棒や表の行の名前</summary>
        private string DescribeRow(ScoreSummary s)
        {
            return _source == Source.Models
                ? $"{DescribeGroup(s.Model, s.Width)} k={s.Influence:0.###}"
                : $"k={s.Influence:0.###}";
        }

        private void OnGUI()
        {
            int selectedSource = GUILayout.Toolbar((int)_source, SourceNames);
            if (selectedSource != (int)_source)
            {
                _source = (Source)selectedSource;
                Aggregate();
            }

            if (GUILayout.Button("もう一度集計する", GUILayout.Height(26))) Aggregate();
            EditorGUILayout.LabelField($"読み込んだ採点ファイル（{FilePrefix}*.csv）：{_fileCount} 個（{DataFolder}）",
                EditorStyles.wordWrappedMiniLabel);

            if (_allSummaries.Count == 0)
            {
                string mode = _source == Source.Candidates ? "影響度候補値評価モード" : "式の型の比較モード";
                EditorGUILayout.HelpBox($"採点データがありません。{mode}で採点してから集計してください。", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField($"集計結果の保存先：{_summaryPath}", EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("フォルダを開く", GUILayout.Width(120))) EditorUtility.RevealInFinder(_summaryPath);

            // 影響度の候補：式と幅の固定の組を選ぶ（組が2つ以上あるとき）
            if (_source == Source.Candidates)
            {
                (DynamicModel model, WidthReference width)[] groups =
                    _allSummaries.Select(s => (s.Model, s.Width)).Distinct().ToArray();
                if (groups.Length > 1)
                {
                    int current = System.Array.IndexOf(groups, _shownGroup);
                    int selected = GUILayout.Toolbar(current,
                        groups.Select(g => DescribeGroup(g.model, g.width)).ToArray());
                    if (selected != current) SelectGroup(groups[selected]);
                }
                else
                {
                    EditorGUILayout.LabelField($"式：{DescribeGroup(_shownGroup.model, _shownGroup.width)}",
                        EditorStyles.boldLabel);
                }
            }

            // ① 棒グラフ
            Rect rect = GUILayoutUtility.GetRect(position.width - 20f, 260f);
            DrawChart(rect);

            // ② 表
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("候補　　回数　　平均　　標準偏差", EditorStyles.boldLabel);
            foreach (ScoreSummary s in _summaries.OrderByDescending(x => x.Mean))
            {
                EditorGUILayout.LabelField($"{DescribeRow(s)}　　{s.Count}　　{s.Mean:F2}　　{s.StandardDeviation:F2}");
            }
            EditorGUILayout.LabelField("（表は平均点の高い順）", EditorStyles.miniLabel);
            EditorGUILayout.EndScrollView();
        }

        /// <summary>平均点の棒グラフを描きます（ひげ＝±標準偏差、点線＝基準の 5 点）。</summary>
        private void DrawChart(Rect rect)
        {
            EditorGUI.DrawRect(rect, new Color(0.15f, 0.15f, 0.17f));
            var plot = new Rect(rect.x + 36f, rect.y + 14f, rect.width - 46f, rect.height - 44f);
            var label = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };
            label.normal.textColor = Color.white;

            // 目盛り（0〜10 点）
            for (int v = 0; v <= 10; v += 2)
            {
                float y = ScoreToY(plot, v);
                Handles.color = new Color(1f, 1f, 1f, 0.15f);
                Handles.DrawLine(new Vector3(plot.x, y), new Vector3(plot.xMax, y));
                GUI.Label(new Rect(rect.x, y - 8f, 32f, 16f), v.ToString(), label);
            }

            float slot = plot.width / _summaries.Count;
            for (int i = 0; i < _summaries.Count; i++)
            {
                ScoreSummary s = _summaries[i];
                float center = plot.x + slot * (i + 0.5f);
                float top = ScoreToY(plot, s.Mean);
                EditorGUI.DrawRect(Rect.MinMaxRect(center - slot * 0.3f, top, center + slot * 0.3f, plot.yMax),
                    new Color(0.3f, 0.65f, 0.95f));

                // ひげ（±標準偏差）
                float high = ScoreToY(plot, Mathf.Min(MaxScore, s.Mean + s.StandardDeviation));
                float low = ScoreToY(plot, Mathf.Max(0f, s.Mean - s.StandardDeviation));
                Handles.color = Color.white;
                Handles.DrawLine(new Vector3(center, high), new Vector3(center, low));
                Handles.DrawLine(new Vector3(center - 5f, high), new Vector3(center + 5f, high));
                Handles.DrawLine(new Vector3(center - 5f, low), new Vector3(center + 5f, low));

                GUI.Label(new Rect(center - slot / 2f, plot.yMax + 2f, slot, 16f), DescribeRow(s), label);
                GUI.Label(new Rect(center - slot / 2f, high - 16f, slot, 14f), s.Mean.ToString("F1"), label);
            }

            // 基準の 5 点（点線）
            Handles.color = new Color(1f, 0.8f, 0.2f);
            float baseline = ScoreToY(plot, BaselineScore);
            Handles.DrawDottedLine(new Vector3(plot.x, baseline), new Vector3(plot.xMax, baseline), 4f);
            var yellow = new GUIStyle(label) { alignment = TextAnchor.MiddleLeft };
            yellow.normal.textColor = new Color(1f, 0.8f, 0.2f);
            GUI.Label(new Rect(plot.x + 4f, baseline - 16f, 160f, 14f), "基準（制御なし）= 5 点", yellow);
        }

        private static float ScoreToY(Rect plot, float score)
        {
            return Mathf.Lerp(plot.yMax, plot.y, score / MaxScore);
        }
    }
}
