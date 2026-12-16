// =====================================================================
// RateLimitEvaluationMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「線形の上限 L 候補値評価モード」です。傾き s の変化の速さの上限 L（Core/SlopeRateLimiter.cs）の候補を、
//   影響度 k の比較（CandidateEvaluationMode）と同じ流れで見比べます。
//
// 【流れ】（k の比較と同じ）
//   基準（制御なし、6試行）→ 候補の L を1周の中で重ならない順にシャッフルして6試行ずつ
//   → 6試行ごとにアンケート → 設定の回数（Candidate Rounds）だけ繰り返す
//
// 【k の比較と違うところ】
//   ・比べる値は設定の Candidate Rate Limits（L）。負の値は「無制限」（いままでの動的制御）
//   ・k は設定の Rate Limit Influence に固定する
//   ・τ（Slope Smoothing Seconds）は使わない（L だけの違いになるように）
//
// 【保存するデータ】
//   ExperimentData/RateLimit_評価者ID_日時.csv          … 1行 = 1まとまり（L の順番の記録）
//   ExperimentData/RateLimitEval_…_L3_…_frames.csv      … 各試行のフレームログ（slope_rate_limit の列に L）
// =====================================================================

using System.Globalization;

namespace DynamicHighlights
{
    /// <summary>
    /// s の変化の速さの上限 L の候補を見比べて評価するモードです。
    /// </summary>
    public class RateLimitEvaluationMode : CandidateEvaluationMode
    {
        /// <summary>順番の記録の CSV の見出し（L の比較用）</summary>
        public const string Header =
            "evaluator,round,order,slope_rate_limit,score,started_at,scored_at,width_reference,influence_k";

        public override string ModeName => "線形の上限 L 候補値評価";

        protected override float[] Candidates => flow.config.candidateRateLimits;

        protected override ConditionSpec CandidateCondition(float value) =>
            new ConditionSpec(ViewingCondition.DynamicControl, flow.config.rateLimitInfluence);

        protected override void SetupCandidateTrial(PlannedTrial trial, float value)
        {
            trial.RateLimit = value;
        }

        protected override string DescribeCandidate(float value) =>
            (value < 0f ? "L = 無制限" : $"L = {value:0.###} /秒") + $"（k = {flow.config.rateLimitInfluence:0.#####}）";

        protected override string ScoreFilePrefix => "RateLimit_";

        protected override string FrameFilePrefix => "RateLimitEval_";

        protected override string ScoreHeader => Header;

        protected override string CandidateText(float value) =>
            value < 0f ? "unlimited" : value.ToString("0.###", CultureInfo.InvariantCulture);

        protected override string ExtraColumns =>
            "," + flow.config.rateLimitInfluence.ToString("0.#####", CultureInfo.InvariantCulture);
    }
}
