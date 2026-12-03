// =====================================================================
// CandidateSummaryWindow.cs（エディタ拡張）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   メニュー「DynamicHighlights → 候補値評価を集計」で開くウィンドウです。
//   影響度候補値評価モードの採点（ExperimentData/Candidate_*.csv）をすべて読み込み、
//     ・影響度 k ごとの回数・平均・標準偏差を ExperimentData/Candidate_summary.csv に書き出し、
//     ・平均点の棒グラフ（ひげ＝標準偏差、点線＝基準の 5 点）を表示します。
//
// 【生データについて】
//   元の採点ファイル（Candidate_評価者ID_日時.csv）は読むだけで、書き換えません。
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
    /// 候補値評価の集計と棒グラフを表示するウィンドウです。
    /// </summary>
    public class CandidateSummaryWindow : EditorWindow
    {
        private const string SummaryFileName = "Candidate_summary.csv";
        private const float BaselineScore = 5f;
        private const float MaxScore = 10f;

        private List<ScoreSummary> _allSummaries = new List<ScoreSummary>(); // すべての式の集計
        private List<ScoreSummary> _summaries = new List<ScoreSummary>();    // いま表示している式の集計
        private DynamicModel _shownModel = DynamicModel.Linear;
        private int _fileCount;
        private string _summaryPath = "";
        private Vector2 _scroll;

        private static string DataFolder =>
            Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "ExperimentData");

        [MenuItem("DynamicHighlights/候補値評価を集計", priority = 22)]
        public static void Open()
        {
            var window = GetWindow<CandidateSummaryWindow>("候補値評価の集計");
            window.minSize = new Vector2(480f, 420f);
            window.Aggregate();
        }

        /// <summary>採点ファイルを読み込んで集計し、Candidate_summary.csv を書き出します。</summary>
        private void Aggregate()
        {
            var scores = new List<(DynamicModel, float, float)>();
            _fileCount = 0;
            if (Directory.Exists(DataFolder))
            {
                foreach (string path in Directory.GetFiles(DataFolder, "Candidate_*.csv"))
                {
                    if (Path.GetFileName(path) == SummaryFileName) continue; // 集計結果は読まない
                    scores.AddRange(CandidateScores.ParseLines(File.ReadAllLines(path)));
                    _fileCount++;
                }
            }

            _allSummaries = CandidateScores.Summarize(scores);
            _summaryPath = "";
            if (_allSummaries.Count > 0)
            {
                _summaryPath = Path.Combine(DataFolder, SummaryFileName);
                File.WriteAllLines(_summaryPath, CandidateScores.ToCsvLines(_allSummaries), new UTF8Encoding(true));
                // 選んでいる式のデータが無ければ、データがある式に切り替える
                if (_allSummaries.All(s => s.Model != _shownModel)) _shownModel = _allSummaries[0].Model;
            }
            SelectModel(_shownModel);
            Repaint();
        }

        /// <summary>表示する式を切り替えます（同じ k でも式が違えば別の集計なので、混ぜて描きません）。</summary>
        private void SelectModel(DynamicModel model)
        {
            _shownModel = model;
            _summaries = _allSummaries.Where(s => s.Model == model).ToList();
        }

        private void OnGUI()
        {
            if (GUILayout.Button("もう一度集計する", GUILayout.Height(26))) Aggregate();
            EditorGUILayout.LabelField($"読み込んだ採点ファイル：{_fileCount} 個（{DataFolder}）", EditorStyles.wordWrappedMiniLabel);

            if (_allSummaries.Count == 0)
            {
                EditorGUILayout.HelpBox("採点データがありません。影響度候補値評価モードで採点してから集計してください。", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField($"集計結果の保存先：{_summaryPath}", EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("フォルダを開く", GUILayout.Width(120))) EditorUtility.RevealInFinder(_summaryPath);

            // 式の選択（直線型と反比例型の両方の採点があるときは、ボタンで切り替える）
            DynamicModel[] models = _allSummaries.Select(s => s.Model).Distinct().ToArray();
            if (models.Length > 1)
            {
                int current = System.Array.IndexOf(models, _shownModel);
                int selected = GUILayout.Toolbar(current, models.Select(ExperimentPlan.DescribeModel).ToArray());
                if (selected != current) SelectModel(models[selected]);
            }
            else
            {
                EditorGUILayout.LabelField($"式：{ExperimentPlan.DescribeModel(_shownModel)}", EditorStyles.boldLabel);
            }

            // ① 棒グラフ
            Rect rect = GUILayoutUtility.GetRect(position.width - 20f, 260f);
            DrawChart(rect);

            // ② 表
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("影響度 k　　回数　　平均　　標準偏差", EditorStyles.boldLabel);
            foreach (ScoreSummary s in _summaries.OrderByDescending(x => x.Mean))
            {
                EditorGUILayout.LabelField($"{s.Influence,6:0.###}　　{s.Count,4}　　{s.Mean,5:F2}　　{s.StandardDeviation,5:F2}");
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

                GUI.Label(new Rect(center - slot / 2f, plot.yMax + 2f, slot, 16f), $"k={s.Influence:0.###}", label);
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
