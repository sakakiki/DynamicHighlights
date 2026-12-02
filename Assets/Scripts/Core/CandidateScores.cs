// =====================================================================
// CandidateScores.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   影響度候補値評価モードの採点を集計するクラスです。
//   候補（影響度 k）ごとに、回数・平均・標準偏差を計算します。
//   評価モードの画面と、エディタの「候補値評価を集計」の両方で使います。
//
// 【CSV の形（Candidate_評価者ID_日時.csv）】
//   evaluator,round,order,influence_k,score,started_at,scored_at
//   基準（制御なし、5点）の行は influence_k が none なので、集計から除きます。
//
// 【標準偏差】
//   ばらつきの大きさを表す値です。ここでは「不偏分散」（n − 1 で割る）の平方根を使います。
//   Excel の STDEV.S と同じ計算です。回数が1回だけのときは 0 とします。
// =====================================================================

using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicHighlights.Core
{
    /// <summary>1つの影響度についての集計結果</summary>
    public struct ScoreSummary
    {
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
        public const string Header = "evaluator,round,order,influence_k,score,started_at,scored_at";

        /// <summary>基準（制御なし）の行の influence_k の値</summary>
        public const string BaselineLabel = "none";

        /// <summary>
        /// 採点の CSV の中身から、（影響度, 点数）の組を取り出します。基準の行・見出し・壊れた行は飛ばします。
        /// </summary>
        public static List<(float influence, float score)> ParseLines(IEnumerable<string> lines)
        {
            var result = new List<(float, float)>();
            foreach (string line in lines)
            {
                string[] columns = line.Split(',');
                if (columns.Length < 5 || columns[3] == BaselineLabel) continue;
                if (float.TryParse(columns[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float k) &&
                    float.TryParse(columns[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float score))
                {
                    result.Add((k, score));
                }
            }
            return result;
        }

        /// <summary>影響度ごとに集計します（影響度の小さい順）。</summary>
        public static List<ScoreSummary> Summarize(IEnumerable<(float influence, float score)> scores)
        {
            return scores
                .GroupBy(x => x.influence)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    float[] values = g.Select(x => x.score).ToArray();
                    float mean = values.Average();
                    double variance = values.Length > 1
                        ? values.Sum(v => (double)(v - mean) * (v - mean)) / (values.Length - 1)
                        : 0.0;
                    return new ScoreSummary
                    {
                        Influence = g.Key,
                        Count = values.Length,
                        Mean = mean,
                        StandardDeviation = (float)System.Math.Sqrt(variance),
                        Min = values.Min(),
                        Max = values.Max(),
                    };
                })
                .ToList();
        }

        /// <summary>集計結果の CSV の中身を作ります。</summary>
        public static List<string> ToCsvLines(IEnumerable<ScoreSummary> summaries)
        {
            var lines = new List<string> { "influence_k,count,mean,sd,min,max" };
            foreach (ScoreSummary s in summaries)
            {
                lines.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2:F3},{3:F3},{4},{5}",
                    s.Influence, s.Count, s.Mean, s.StandardDeviation, s.Min, s.Max));
            }
            return lines;
        }
    }
}
