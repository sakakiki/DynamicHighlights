// =====================================================================
// MappingGraphExporter.cs（エディタ拡張）
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   メニュー「DynamicHighlights → r-v-ω グラフ用CSVを出力」を押すと、
//   いろいろな r と ω の組み合わせについて v を計算し、表（CSV）として保存します。
//
// 【何に使うか】
//   先生のコメント「グラフは r-v-ω の3次元グラフになる。3次元グラフや v-ω グラフを作ってもいい」
//   に対応するためのデータです。Excel や Python でグラフを描けます。
//   （グラフの描き方は Docs/使い方ガイド.md を参照）
//
// 【出力される列】
//   dynamic_model   … 動的制御の式（Linear = 直線型、Hyperbolic = 反比例型、Quadratic = 2次型）。すべての式を出力します
//   width_reference … 幅の固定のしかた（Virtual = v で固定、Real = r で固定）。設定ファイルの値を使います
//   omega_deg_per_s … 角速度 ω [度/秒]
//   influence_k     … 角速度の影響度 k（その式の本番の一覧と、k = 0（先行研究と同じ）を出力）
//   s               … その ω と k のときの傾き s
//   c               … 制御強度 c = (1 − s)/(1 − s_ref)
//   r_deg           … 実視線方向 r [度]
//   v_deg           … 仮想視線方向 v [度]（v = F(r; s(ω))）
// =====================================================================

using System.Globalization;
using System.IO;
using System.Text;
using DynamicHighlights.Core;
using UnityEditor;
using UnityEngine;

namespace DynamicHighlights.EditorTools
{
    /// <summary>
    /// r-v-ω グラフ用の表を CSV に書き出すエディタ拡張です。
    /// </summary>
    public static class MappingGraphExporter
    {
        [MenuItem("DynamicHighlights/r-v-ω グラフ用CSVを出力", priority = 20)]
        public static void Export()
        {
            // ① 使う設定ファイルを決める（Project で選択中のものがあればそれ、無ければ最初に見つかったもの）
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
                EditorUtility.DisplayDialog("CSV出力", "ExperimentConfig が見つかりません。先に「実験シーンを作成」を実行してください。", "OK");
                return;
            }

            // ② 保存先
            string projectFolder = Path.GetDirectoryName(Application.dataPath) ?? ".";
            string folder = Path.Combine(projectFolder, "ExperimentData");
            Directory.CreateDirectory(folder);
            string fileName = string.Format(CultureInfo.InvariantCulture,
                "mapping_grid_phi{0}_w{1}_sref{2}_L{3}_omegastd{4}_{5}.csv", config.Phi, config.W, config.SRef, config.L, config.OmegaStd,
                config.widthReference == WidthReference.Real ? "rfixed" : "vfixed");
            string path = Path.Combine(folder, fileName);

            // ③ 表を作る
            //    式：直線型・反比例型・2次型のすべて
            //    k：0（先行研究と同じ）と、その式の本番で使う影響度の一覧
            //    ω：0 から ω_std の 5 倍まで、ω_std の 1/12 刻み（ω_std=60 なら 5°/s 刻みで 300°/s まで）
            //       （反比例型は速い側でもゆっくり変化し続けるので、広めに出します）
            //    r：見どころ側の 0〜90°（φ が負なら −90〜0°）を 1° 刻み（反対側は制御なしで v = r なので出さない）
            var builder = new StringBuilder();
            builder.AppendLine("dynamic_model,width_reference,influence_k,omega_deg_per_s,s,c,r_deg,v_deg");

            float omegaStep = config.OmegaStd / 12f;
            int rStart = config.Phi >= 0f ? 0 : -90;
            int rEnd = config.Phi >= 0f ? 90 : 0;
            foreach (DynamicModel model in (DynamicModel[])System.Enum.GetValues(typeof(DynamicModel)))
            {
                var influences = new System.Collections.Generic.List<float> { 0f };
                influences.AddRange(config.ExperimentInfluencesFor(model));
                foreach (float k in influences)
                {
                    for (int i = 0; i <= 60; i++)
                    {
                        float omega = i * omegaStep;
                        float s = HighlightMapping.DynamicSlope(model, omega, config.OmegaStd, config.SRef, k, config.SMin);
                        float c = HighlightMapping.ControlStrength(s, config.SRef);
                        float width = HighlightMapping.EffectiveWidth(config.widthReference, config.W, config.SRef, s);
                        for (int r = rStart; r <= rEnd; r++)
                        {
                            float v = HighlightMapping.MapAbsolute(r, config.Phi, width, s, config.L);
                            builder.AppendLine(string.Format(CultureInfo.InvariantCulture,
                                "{0},{1},{2},{3:F2},{4:F4},{5:F4},{6},{7:F4}", model, config.widthReference, k, omega, s, c, r, v));
                        }
                    }
                }
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
            Debug.Log($"[MappingGraphExporter] 出力しました：{path}");
            EditorUtility.RevealInFinder(path); // エクスプローラーでファイルの場所を開く
        }

        /// <summary>
        /// 実験データのフォルダをエクスプローラーで開きます。
        /// </summary>
        [MenuItem("DynamicHighlights/実験データのフォルダを開く", priority = 21)]
        public static void OpenDataFolder()
        {
            string folder = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "ExperimentData");
            Directory.CreateDirectory(folder);
            EditorUtility.RevealInFinder(folder);
        }
    }
}
