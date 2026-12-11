// =====================================================================
// OmegaTimingCheckMenu.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   メニュー「DynamicHighlights → ω の時刻の修正を確認」を追加します。
//   ω の時刻を表示時刻にする修正（2026-12-11。Core/DisplayClock.cs）が HMD で正しく効いているかを、
//   記録したフレームログから確かめ、結果を ExperimentData/omega_timing_check.md に書きます。
//
// 【確かめるログ】
//   ・ExperimentData/HeadMotion/*_frames.csv … 頭の動きの計測モードのログ
//   ・ExperimentData/*_frames.csv            … 本番・練習の試行のフレームログ
//   修正より前のログ（確かめるための列が無い）は「修正前のログ」として表に載せるだけです。
//
// 【確かめる中身】Core/OmegaTimingCheck.cs の説明を見てください。
// =====================================================================

using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicHighlights.Core;
using UnityEditor;
using UnityEngine;

namespace DynamicHighlights.EditorTools
{
    /// <summary>ω の時刻の修正が正しく効いているかを確かめるメニューです。</summary>
    public static class OmegaTimingCheckMenu
    {
        [MenuItem("DynamicHighlights/ω の時刻の修正を確認", priority = 24)]
        public static void Run()
        {
            string projectFolder = Path.GetDirectoryName(Application.dataPath) ?? ".";
            string dataFolder = Path.Combine(projectFolder, "ExperimentData");
            string reportPath = Write(dataFolder, FindFrameCount());
            if (reportPath == null)
            {
                Debug.LogWarning("[ω の時刻の確認] ExperimentData にフレームログがありません。頭の動きの計測モードか試行で記録してください。");
                return;
            }
            Debug.Log($"[ω の時刻の確認] 結果を書きました：{reportPath}");
            EditorUtility.RevealInFinder(reportPath);
        }

        /// <summary>
        /// フォルダのフレームログを全部確かめて、結果を omega_timing_check.md に書きます（ログが無ければ null）。
        /// Unity の外（テスト）からも呼べるように、Unity の機能は使っていません。
        /// </summary>
        public static string Write(string dataFolder, int frameCount)
        {
            var files = new List<string>();
            string headMotion = Path.Combine(dataFolder, HeadMotionMeasurementMode.FolderName);
            if (Directory.Exists(headMotion)) files.AddRange(Directory.GetFiles(headMotion, "*_frames.csv").OrderBy(f => f));
            if (Directory.Exists(dataFolder)) files.AddRange(Directory.GetFiles(dataFolder, "*_frames.csv").OrderBy(f => f));
            if (files.Count == 0) return null;

            var results = files.Select(f => OmegaTimingCheck.Analyze(f, frameCount)).ToList();
            string reportPath = Path.Combine(dataFolder, "omega_timing_check.md");
            File.WriteAllText(reportPath, OmegaTimingCheck.ToMarkdown(results, "ω の時刻の修正の確認"), new System.Text.UTF8Encoding(true));

            int checkedCount = results.Count(r => r.Problem == null);
            int ok = results.Count(r => r.Problem == null && r.AllDisplay && r.ClockOk && r.OmegaOk && r.ImprovedOrEqual);
            Debug.Log($"[ω の時刻の確認] 確かめた {checkedCount} 件のうち {ok} 件が OK（修正前のログなど、確かめられなかったもの {results.Count - checkedCount} 件）。");
            return reportPath;
        }

        // 設定ファイルの N（ω の平均のフレーム数）を探す。見つからなければ 5
        private static int FindFrameCount()
        {
            string guid = AssetDatabase.FindAssets("t:ExperimentConfig").FirstOrDefault();
            if (guid == null) return 5;
            var config = AssetDatabase.LoadAssetAtPath<ExperimentConfig>(AssetDatabase.GUIDToAssetPath(guid));
            return config != null ? Mathf.Max(1, config.velocityFrameCount) : 5;
        }
    }
}
