// =====================================================================
// CandidateEvaluationPlan.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「影響度候補値評価モード」で、候補の影響度 k をどの順番で評価するか、
//   1つの候補につきどんな試行をするかを作るクラスです。計算だけなので EditMode テストで確かめられます。
//
// 【並べ方】
//   ・1周の中で、候補はそれぞれ1回ずつ出る（順番はシャッフル）。1周が終わるまで次の周には進まない。
//   ・周の境目で同じ候補が続かないように、必要なら先頭を入れ替える。
//   ・乱数の種（シード）は評価者ID から作るので、同じ ID なら同じ順番になる。
//   ・1つの候補（基準も同じ）の試行は、3パターン × 左右1回 = 6試行。
//     パターンの順番はシャッフルし、左右は交互（同じパターンは1周目と2周目で左右が反対になる）。
//
// 【他のファイルとの関係】
//   CandidateEvaluationMode.cs が使います。1試行の中身は ExperimentPlan.CreateTrial() で作ります。
// =====================================================================

using System.Collections.Generic;
using System.Linq;
using DynamicHighlights.Core;

namespace DynamicHighlights
{
    /// <summary>評価する候補1つ分（何周目の何番目に、どの式のどの影響度を評価するか）</summary>
    public readonly struct CandidateItem
    {
        public readonly int Round;     // 何周目か（1 から）
        public readonly int Order;     // 全体で何番目か（1 から）
        public readonly float Influence; // 影響度 k
        public readonly DynamicModel Model; // 動的制御の式

        public CandidateItem(int round, int order, float influence, DynamicModel model = DynamicModel.Linear)
        {
            Model = model;
            Round = round;
            Order = order;
            Influence = influence;
        }
    }

    /// <summary>
    /// 影響度候補値評価モードの順番を作る static クラスです。
    /// </summary>
    public static class CandidateEvaluationPlan
    {
        /// <summary>
        /// 候補を評価する順番を作ります。
        /// </summary>
        /// <param name="evaluatorId">評価者ID（シードになる）</param>
        /// <param name="candidates">候補の影響度の一覧</param>
        /// <param name="rounds">何周するか</param>
        /// <param name="model">候補の影響度を評価する式</param>
        public static List<CandidateItem> BuildOrder(string evaluatorId, IReadOnlyList<float> candidates, int rounds,
            DynamicModel model = DynamicModel.Linear)
        {
            var random = new System.Random(ExperimentPlan.StableHash(evaluatorId));
            var result = new List<CandidateItem>();
            float previous = float.NaN;

            for (int round = 1; round <= rounds; round++)
            {
                var list = new List<float>(candidates);
                Shuffle(list, random);

                // 前の周の最後と同じ候補が続かないようにする
                if (list.Count > 1 && list[0] == previous)
                {
                    (list[0], list[1]) = (list[1], list[0]);
                }

                foreach (float k in list)
                {
                    result.Add(new CandidateItem(round, result.Count + 1, k, model));
                    previous = k;
                }
            }
            return result;
        }

        /// <summary>
        /// 式の型を比べるときの順番を作ります。影響度 k はそろえて、式だけを1周の中で重ならないように並べ替えます。
        /// </summary>
        public static List<CandidateItem> BuildComparisonOrder(string evaluatorId, IReadOnlyList<DynamicModel> models,
            float influence, int rounds)
        {
            // 「何番目の式か」を候補の値とみなして、影響度の候補と同じ並べ替えを使う
            float[] indices = Enumerable.Range(0, models.Count).Select(i => (float)i).ToArray();
            return BuildOrder(evaluatorId, indices, rounds)
                .Select(i => new CandidateItem(i.Round, i.Order, influence, models[(int)i.Influence]))
                .ToList();
        }

        /// <summary>
        /// 1つの候補（または基準）の試行を作ります。3パターン × 左右1回の6試行で、左右は交互です。
        /// </summary>
        /// <param name="config">設定ファイル（パターンの角度）</param>
        /// <param name="setNumber">セット番号（ログのファイル名に使う）</param>
        /// <param name="condition">視聴条件（基準は NoControl、候補は動的制御）</param>
        /// <param name="random">乱数</param>
        public static List<PlannedTrial> BuildTrials(ExperimentConfig config, int setNumber, ConditionSpec condition,
            System.Random random)
        {
            var patterns = new List<ViewingPattern>(ExperimentPlan.AllPatterns);
            Shuffle(patterns, random);
            int firstSide = random.Next(2) == 0 ? 1 : -1;

            var trials = new List<PlannedTrial>();
            int count = patterns.Count * 2;
            for (int i = 0; i < count; i++)
            {
                int side = i % 2 == 0 ? firstSide : -firstSide; // 左右交互
                trials.Add(ExperimentPlan.CreateTrial(config, i + 1, setNumber, i + 1, count,
                    condition, patterns[i % patterns.Count], side));
            }
            return trials;
        }

        /// <summary>一覧の順番をランダムに入れ替えます（フィッシャー–イェーツの方法）。</summary>
        private static void Shuffle<T>(List<T> list, System.Random random)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
    }
}
