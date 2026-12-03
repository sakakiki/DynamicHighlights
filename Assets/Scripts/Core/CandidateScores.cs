// =====================================================================
// CandidateScores.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   影響度候補値評価モードの採点を集計するクラスです。
//   候補（式の種類・幅の固定のしかた・影響度 k の組）ごとに、回数・平均・標準偏差を計算します。
//   影響度候補値評価モードと式の型の比較モードの画面、エディタの集計ウィンドウで使います。
//
// 【CSV の形（Candidate_評価者ID_日時.csv と ModelCompare_評価者ID_日時.csv は同じ形）】
//   evaluator,round,order,influence_k,score,started_at,scored_at,dynamic_model,width_reference
//   基準（制御なし、5点）の行は influence_k が none なので、集計から除きます。
//   dynamic_model は動的制御の式（Linear / Hyperbolic / Quadratic）です。この列が無い古いファイルは Linear とみなします。
//   width_reference は幅の固定のしかた（Virtual / Real）です。この列が無い古いファイルは Virtual とみなします。
//   同じ k でも式や幅の固定のしかたが違えば制御が違うので、分けて集計します。
//
// 【標準偏差】
//   ばらつきの大きさを表す値です。ここでは「不偏分散」（n − 1 で割る）の平方根を使います。
//   Excel の STDEV.S と同じ計算です。回数が1回だけのときは 0 とします。
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicHighlights.Core
{
    /// <summary>採点1回分</summary>
    public struct ScoreEntry
    {
        public DynamicModel Model;    // 動的制御の式
        public WidthReference Width;  // 幅の固定のしかた
        public float Influence;       // 影響度 k
        public float Score;           // 点数

        public ScoreEntry(DynamicModel model, float influence, float score, WidthReference width = WidthReference.Virtual)
        {
            Model = model;
            Width = width;
            Influence = influence;
            Score = score;
        }
    }

    /// <summary>1つの候補についての集計結果</summary>
    public struct ScoreSummary
    {
        public DynamicModel Model; // 動的制御の式
        public WidthReference Width; // 幅の固定のしかた
        public float Influence; // 影響度 k
        public int Count;       // 採点の回数
        public float Mean;      // 平均点
        public float StandardDeviation; // 標準偏差
        public float Min;
        public float Max;
    }

    /// <summary>
    /// 採点を集計する static クラスです。
    /// </summary>
    public static class CandidateScores
    {
        /// <summary>CSV の見出し行</summary>
        public const string Header = "evaluator,round,order,influence_k,score,started_at,scored_at,dynamic_model,width_reference";

        /// <summary>基準（制御なし）の行の influence_k の値</summary>
        public const string BaselineLabel = "none";

        /// <summary>
        /// 採点の CSV の中身から、採点を1回ずつ取り出します。基準の行・見出し・壊れた行は飛ばします。
        /// </summary>
        public static List<ScoreEntry> ParseLines(IEnumerable<string> lines)
        {
            var result = new List<ScoreEntry>();
            foreach (string line in lines)
            {
                string[] columns = line.Split(',');
                if (columns.Length < 5 || columns[3] == BaselineLabel) continue;
                if (float.TryParse(columns[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float k) &&
                    float.TryParse(columns[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float score))
                {
                    // 8列目が式の名前、9列目が幅の固定のしかた。列が無い（古い形式の）行は直線型・v で固定
                    DynamicModel model = DynamicModel.Linear;
                    if (columns.Length > 7 && Enum.TryParse(columns[7].Trim(), out DynamicModel parsedModel)) model = parsedModel;
                    WidthReference width = WidthReference.Virtual;
                    if (columns.Length > 8 && Enum.TryParse(columns[8].Trim(), out WidthReference parsedWidth)) width = parsedWidth;
                    result.Add(new ScoreEntry(model, k, score, width));
                }
            }
            return result;
        }

        /// <summary>式・幅の固定のしかた・影響度の組ごとに集計します（この順に並べ、影響度は小さい順）。</summary>
        public static List<ScoreSummary> Summarize(IEnumerable<ScoreEntry> scores)
        {
            return scores
                .GroupBy(x => (x.Model, x.Width, x.Influence))
                .OrderBy(g => g.Key.Model).ThenBy(g => g.Key.Width).ThenBy(g => g.Key.Influence)
                .Select(g =>
                {
                    float[] values = g.Select(x => x.Score).ToArray();
                    float mean = values.Average();
                    double variance = values.Length > 1
                        ? values.Sum(v => (double)(v - mean) * (v - mean)) / (values.Length - 1)
                        : 0.0;
                    return new ScoreSummary
                    {
                        Model = g.Key.Model,
                        Width = g.Key.Width,
                        Influence = g.Key.Influence,
                        Count = values.Length,
                        Mean = mean,
                        StandardDeviation = (float)Math.Sqrt(variance),
                        Min = values.Min(),
                        Max = values.Max(),
                    };
                })
                .ToList();
        }

        /// <summary>集計結果の CSV の中身を作ります。</summary>
        public static List<string> ToCsvLines(IEnumerable<ScoreSummary> summaries)
        {
            var lines = new List<string> { "dynamic_model,width_reference,influence_k,count,mean,sd,min,max" };
            foreach (ScoreSummary s in summaries)
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4:F3},{5:F3},{6},{7}",
                    s.Model, s.Width, s.Influence, s.Count, s.Mean, s.StandardDeviation, s.Min, s.Max));
            }
            return lines;
        }
    }
}
