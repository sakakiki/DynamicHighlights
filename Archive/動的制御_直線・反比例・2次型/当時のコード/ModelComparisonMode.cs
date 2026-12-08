// =====================================================================
// ModelComparisonMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「式の型の比較モード」です。動的制御の3つの式（直線型・反比例型・2次型）を、同じ影響度 k
//   （初期値 1）で本番と同じように鑑賞してもらい、0〜10 点で採点してもらいます。
//
// 【流れ】
//   影響度候補値評価モード（CandidateEvaluationMode）と同じです。違うのは「候補が k ではなく式」なことだけです。
//     ① 基準 … 制御なしで6試行（5 点とする）
//     ② 式の型を、1周の中で重ならないようにシャッフルした順番で、6試行ずつ鑑賞して採点
//     ③ 設定の回数（comparisonRounds）だけ繰り返す
//   被験者の画面（VR 内）には式の名前を出しません（思い込みで点が変わらないように）。
//   どの式かは、PC の実験者パネルにだけ表示します。
//
// 【保存するデータ】
//   ExperimentData/ModelCompare_評価者ID_日時.csv     … 採点（形は Candidate_*.csv と同じ）
//   ExperimentData/ModelCompareEval_…_frames.csv     … 各試行のフレームログ
//   集計と棒グラフは、メニュー「DynamicHighlights → 型の比較の採点を集計」で行います。
//
// 【継承について】
//   「class A : B」は「B の機能をすべて持った上で、一部を変えたクラス A を作る」という意味です。
//   override と付けた部分が、CandidateEvaluationMode から変えている所です。
// =====================================================================

using System.Collections.Generic;
using DynamicHighlights.Core;

namespace DynamicHighlights
{
    /// <summary>
    /// 動的制御の式の型を、同じ影響度 k で採点して比べるモードです。
    /// </summary>
    public class ModelComparisonMode : CandidateEvaluationMode
    {
        public override string ModeName => "式の型の比較";

        protected override string ScoreFilePrefix => "ModelCompare_";

        protected override string FrameLogPrefix => "ModelCompareEval_";

        public override string NotReadyReason
        {
            get
            {
                string reason = base.NotReadyReason;
                if (reason != "") return reason;
                // 反比例型は s_min < s_ref < 1 でないと式が作れないので、比べる前に確かめる
                ExperimentConfig config = flow.config;
                return config.SMin < config.SRef && config.SRef < 1f
                    ? ""
                    : "式の型を比べるには、s_min ＜ s_ref ＜ 1 にしてください。";
            }
        }

        protected override List<CandidateItem> BuildItems(string evaluatorId, ExperimentConfig config)
        {
            return CandidateEvaluationPlan.BuildComparisonOrder(
                evaluatorId, ModelComparison.AllModels, config.comparisonInfluence, config.comparisonRounds);
        }

        protected override string DescribeSettings(ExperimentConfig config)
        {
            return $"k = {config.comparisonInfluence:0.###} で比較";
        }

        protected override string DescribeCandidate(DynamicModel model, float influence)
        {
            return $"{ExperimentPlan.DescribeModel(model)} k = {influence:0.###}";
        }
    }
}
