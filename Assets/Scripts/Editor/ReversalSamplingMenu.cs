// =====================================================================
// ReversalSamplingMenu.cs（エディタ拡張）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   メニュー「DynamicHighlights → 反転の機械的サンプリング」を押すと、
//   仮想の頭の動きで「頭と視界が逆向きに動くフレーム（Δr·Δv < 0）」を調べ、
//   Docs/反転の機械的サンプリング/ に summary.csv・frames.csv・report.html を書き出します。
//   書き出したら report.html をブラウザで開きます。
//
// 【使う値】
//   設定ファイル（ExperimentConfig）の φ, w, L, s₀, ω₀, N と、本番で使う影響度 k の一覧を使います。
//   時刻ステップ Δt は 1/72 秒（72Hz。2026-12-11 の HMD の実測）、助走は N + 1 フレーム（6 フレーム）です（Core/ReversalSampling.cs の SamplingSettings）。
//   加速・減速の角加速度 α は、2026-12-11 の HMD の実測をもとに決めた 500・750・1000°/秒² です（これに僅かな加減速の 5・10 を加えた 5 通り）
//   （Core/ReversalSampling.cs の ChosenAlphas）。頭の動きの計測モードで記録したフレームログ
//   （ExperimentData/HeadMotion/*_frames.csv）があれば、計測ごとのピークの最小・中央値・最大も参考としてレポートに載せます。
//
// 【他のファイルとの関係】
//   計算と書き出しは Core/ReversalSampling.cs と Core/ReversalSamplingReport.cs が行います。
//   このファイルは、それを Unity のメニューから呼ぶだけです。
// =====================================================================

using System.Collections.Generic;
using System.IO;
using DynamicHighlights.Core;
using UnityEditor;
using UnityEngine;

namespace DynamicHighlights.EditorTools
{
    /// <summary>
    /// 反転の機械的サンプリングを実行するメニューです。
    /// </summary>
    public static class ReversalSamplingMenu
    {
        [MenuItem("DynamicHighlights/反転の機械的サンプリング", priority = 23)]
        public static void Run()
        {
            // ① 設定ファイルを探す（MappingGraphExporter と同じ方法）
            var config = Selection.activeObject as ExperimentConfig;
            if (config == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:ExperimentConfig");
                if (guids.Length > 0)
                {
                    config = AssetDatabase.LoadAssetAtPath<ExperimentConfig>(AssetDatabase.GUIDToAssetPath(guids[0]));
                }
            }
            if (config == null)
            {
                EditorUtility.DisplayDialog("反転の機械的サンプリング", "ExperimentConfig が見つかりません。先に「実験シーンを作成」を実行してください。", "OK");
                return;
            }

            // ② 設定ファイルの値を計算用の定数に移す（φ は見どころ側の向きとして絶対値を使う）
            var settings = new SamplingSettings
            {
                Phi = Mathf.Abs(config.Phi),
                Width = config.W,
                BezierLength = config.L,
                ReferenceSlope = config.SRef,
                StandardOmega = config.OmegaStd,
                FrameCount = Mathf.Max(1, config.velocityFrameCount),
            };

            string projectFolder = Path.GetDirectoryName(Application.dataPath) ?? ".";

            // ③ 参考：頭の動きの計測モードで記録したフレームログのピーク（試す α は ChosenAlphas のまま）
            string dataFolder = Path.Combine(projectFolder, "ExperimentData", HeadMotionMeasurementMode.FolderName);
            string[] logs = Directory.Exists(dataFolder)
                ? Directory.GetFiles(dataFolder, "*_frames.csv")
                : new string[0];
            MeasuredHeadMotion measured = HeadMotionMeasurement.Measure(logs, AlphaDefinition.PerFrame, settings.FrameCount);
            if (measured != null) settings.AttachMeasurement(measured);

            // ④ 計算して書き出す
            string folder = Path.Combine(projectFolder, "Docs", "反転の機械的サンプリング");
            // 5章：実際の頭の動き（制御なしの鑑賞のログ。無ければ頭の動きの計測のログを仮の入力にする）
            var angles = new ReplayAngles
            {
                Highlight = Mathf.Abs(config.highlightDirection),
                Before = Mathf.Abs(config.beforePatternHighlightAngle),
                Beyond = Mathf.Abs(config.beyondPatternHighlightAngle),
            };
            var recordings = new List<HeadRecording>();
            string[] viewingLogs = ReplaySampling.SelectInputFiles(Path.Combine(projectFolder, "ExperimentData"), out bool placeholder);
            foreach (string path in viewingLogs)
            {
                HeadRecording recording = ReplaySampling.Read(path, angles);
                if (recording != null) recordings.Add(recording);
            }

            var runs = ReversalSamplingReport.Write(folder, settings, config.experimentInfluences, recordings, placeholder);

            int reversedRuns = runs.FindAll(r => r.Stats.Reversed > 0).Count;
            Debug.Log($"[ReversalSampling] {runs.Count} 回計算し、反転があったのは {reversedRuns} 回でした。出力先：{folder}");

            // ⑤ レポートをブラウザで開く
            Application.OpenURL("file:///" + Path.Combine(folder, "report.html").Replace('\\', '/'));
        }
    }
}
