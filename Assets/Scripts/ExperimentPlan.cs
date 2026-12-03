// =====================================================================
// ExperimentPlan.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   被験者1人分の「試行の並び（実験計画）」を作るクラスです。
//   どの条件・どのパターンを、どの順番で、左右どちら向きで行うかを決めます。
//   Unity のシーンには触らない純粋な計算なので、EditMode テストで並びを確かめられます。
//
// 【用語】
//   条件（ConditionSpec）… 「先行研究の制御（制御一定）」1つと、
//       「動的制御」を角速度の影響度 k の値ごとに n 個（本番で使う k は設定ファイルの一覧）。計 n+1 個。
//       通常のVR視聴（制御なし）は本番の条件に含めず、練習でだけ使います。
//   パターン（ViewingPattern）… 何を見てもらうか（参加者の「意図」）
//       見どころの鑑賞        … 見どころ（黄色い筒）を見る        （初期値：見どころ 45°）
//       見どころより手前の鑑賞 … 見どころより手前の青い箱を見る   （初期値：見どころ 60°、箱 30°）
//       見どころより奥の鑑賞   … 見どころより奥の青い箱を見る     （初期値：見どころ 30°、箱 60°）
//   セット … 同じ条件・同じパターンの試行のまとまり。セットが終わるたびにアンケートに答える。
//            1セット = 左右交互に（trialsPerSide × 2）試行。初期値は 3 × 2 = 6 試行。
//   試行   … 「正面 → 対象を見る → 正面に戻る」の1回分。
//
// 【並べ方】
//   元研究の評価1（見どころの大きさ w ごとにまとめ、その中で傾き s の順番を入れ替え）にならい、
//   「パターンごとにまとめ、その中で全条件を続けて行う」並べ方にしています。
//     例：見どころの鑑賞（動的 k=1 → 先行研究 → 動的 k=0.5 → …）→ 奥の鑑賞（…）→ 手前の鑑賞（…）
//   ・パターンの順番 … 被験者番号で、3パターンの並べ方6通りを順番に割り当てる
//   ・条件の順番     … 「釣り合い型ラテン方格（Williams 法）」の表の行を、被験者番号とパターンの位置で選ぶ。
//                       この表では、どの条件もすべての順番に同じ回数ずつ現れ、
//                       「どの条件の直後にどの条件が来るか」も同じ回数になる（順番の影響が打ち消される）。
//                       表の行数は、条件が偶数個なら条件の数、奇数個ならその2倍。
//   ・左右 … セットの中では右左交互。最初が右か左かは、被験者IDとセット番号から決めた乱数で選ぶ。
//   被験者を「6 と表の行数の公倍数」の人数集めると、パターンの順番も条件の順番も偏らなくなります。
//
// 【他のファイルとの関係】
//   ExperimentFlow.cs が実験の開始時に Build() を呼び、できた一覧の順に試行を進めます。
//   ExperimentLogger.cs は、各試行の情報（PlannedTrial）を CSV に書き出します。
//   CandidateEvaluationMode.cs（影響度候補値評価モード）も CreateTrial() で試行を作ります。
// =====================================================================

using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicHighlights.Core;
using UnityEngine;

namespace DynamicHighlights
{
    /// <summary>
    /// 試行のパターン（参加者に何を見てもらうか）です。
    /// </summary>
    public enum ViewingPattern
    {
        /// <summary>見どころの鑑賞：見どころ（黄色い筒）を見る</summary>
        Highlight = 0,

        /// <summary>見どころより手前の鑑賞：見どころより正面寄りにある鑑賞対象（青い箱）を見る</summary>
        BeforeHighlight = 1,

        /// <summary>見どころより奥の鑑賞：見どころより外側にある鑑賞対象（青い箱）を見る</summary>
        BeyondHighlight = 2,
    }

    /// <summary>
    /// 本番で比べる条件の1つです（先行研究の制御、または影響度 k の動的制御）。
    /// </summary>
    public readonly struct ConditionSpec
    {
        /// <summary>視聴条件</summary>
        public readonly ViewingCondition Condition;

        /// <summary>角速度の影響度 k（動的制御のときだけ値がある）</summary>
        public readonly float? Influence;

        public ConditionSpec(ViewingCondition condition, float? influence = null)
        {
            Condition = condition;
            Influence = influence;
        }
    }

    /// <summary>
    /// 1回の試行の計画です。
    /// <para>
    /// class（クラス）にしているのは、ExperimentFlow で一部（条件）を書き換えるときに、
    /// 取り出して入れ直す手間を省くためです（struct は値のコピーになるため）。
    /// </para>
    /// </summary>
    public class PlannedTrial
    {
        /// <summary>通し番号（1 から。練習も含めて数える）</summary>
        public int Number;

        /// <summary>セット番号（0 = 練習、本番は 1 から）</summary>
        public int SetNumber;

        /// <summary>セットの中で何回目の試行か（1 から）</summary>
        public int TrialInSet;

        /// <summary>そのセットの試行数</summary>
        public int TrialsInSet;

        /// <summary>視聴条件</summary>
        public ViewingCondition Condition;

        /// <summary>角速度の影響度 k（動的制御のときだけ値がある。null ならそれ以外）</summary>
        public float? Influence;

        /// <summary>動的制御の式（直線型 / 反比例型 / 2次型）。試行を作ったときの設定が入る</summary>
        public DynamicModel Model;

        /// <summary>見どころ範囲の幅を v と r のどちらで固定するか。試行を作ったときの設定が入る</summary>
        public WidthReference WidthReference;

        /// <summary>パターン</summary>
        public ViewingPattern Pattern;

        /// <summary>向き：右なら +1、左なら −1</summary>
        public int Side;

        /// <summary>見どころの方向 φ [度]（符号つき。左なら負）</summary>
        public float HighlightYaw;

        /// <summary>鑑賞対象（青い箱）の方向 [度]（符号つき）。見どころの鑑賞パターンでは使わない</summary>
        public float ObjectYaw;

        /// <summary>練習かどうか</summary>
        public bool IsPractice => SetNumber == 0;

        /// <summary>鑑賞対象（青い箱）を置くか（手前・奥のパターンなら true）</summary>
        public bool HasObject => Pattern != ViewingPattern.Highlight;

        /// <summary>この試行で見てもらうオブジェクトの ID（TargetObject.targetId と同じ）</summary>
        public string IntendedTargetId => HasObject ? ExperimentPlan.ObjectTargetId : ExperimentPlan.HighlightTargetId;
    }

    /// <summary>
    /// 試行の並びを作る static クラスです。
    /// </summary>
    public static class ExperimentPlan
    {
        /// <summary>見どころのオブジェクトの ID</summary>
        public const string HighlightTargetId = "Highlight";

        /// <summary>鑑賞対象（青い箱）の ID</summary>
        public const string ObjectTargetId = "Object";

        // 3つのパターンの並べ方6通り（0, 1, 2 の並び）。パターンの順番に使います。
        private static readonly int[][] PatternOrders =
        {
            new[] { 0, 1, 2 },
            new[] { 1, 2, 0 },
            new[] { 2, 0, 1 },
            new[] { 0, 2, 1 },
            new[] { 1, 0, 2 },
            new[] { 2, 1, 0 },
        };

        private static readonly ViewingPattern[] Patterns =
        {
            ViewingPattern.Highlight, ViewingPattern.BeforeHighlight, ViewingPattern.BeyondHighlight,
        };

        /// <summary>3つのパターン（表示順）</summary>
        public static ViewingPattern[] AllPatterns => (ViewingPattern[])Patterns.Clone();

        /// <summary>
        /// 被験者1人分の試行の一覧を作ります。
        /// </summary>
        /// <param name="participantId">被験者ID（例：P01）。数字の部分で順番が決まる</param>
        /// <param name="config">設定ファイル（パターンの角度、影響度の一覧、1セットの試行数、練習の有無）</param>
        public static List<PlannedTrial> Build(string participantId, ExperimentConfig config)
        {
            var trials = new List<PlannedTrial>();
            int number = 1;

            // ① 練習セット：通常のVR視聴で、3パターンを1回ずつ（右・左・右）
            if (config.includePracticeTrial)
            {
                for (int i = 0; i < Patterns.Length; i++)
                {
                    int side = i % 2 == 0 ? 1 : -1;
                    trials.Add(CreateTrial(config, number++, 0, i + 1, Patterns.Length,
                        new ConditionSpec(ViewingCondition.NoControl), Patterns[i], side));
                }
            }

            // ② 本番：パターンごとにまとめ、その中で全条件を1セットずつ行う
            ViewingPattern[] patternOrder = GetPatternOrder(participantId);
            int setNumber = 1;
            int trialsInSet = Mathf.Max(1, config.trialsPerSide) * 2;

            for (int p = 0; p < patternOrder.Length; p++)
            {
                ConditionSpec[] conditionOrder = GetConditionOrder(participantId, p, config);
                foreach (ConditionSpec condition in conditionOrder)
                {
                    // 最初の向き（右か左か）を、被験者とセットごとに決まった乱数で選ぶ
                    var random = new System.Random(StableHash(participantId) * 31 + setNumber);
                    int firstSide = random.Next(2) == 0 ? 1 : -1;

                    for (int t = 0; t < trialsInSet; t++)
                    {
                        int side = t % 2 == 0 ? firstSide : -firstSide; // 右左交互
                        trials.Add(CreateTrial(config, number++, setNumber, t + 1, trialsInSet,
                            condition, patternOrder[p], side));
                    }
                    setNumber++;
                }
            }

            return trials;
        }

        /// <summary>
        /// 1回の試行の計画を作ります。パターンに応じて見どころと鑑賞対象の角度を決めます。
        /// （影響度候補値評価モードでも使うので public にしています）
        /// </summary>
        public static PlannedTrial CreateTrial(ExperimentConfig config, int number, int setNumber, int trialInSet,
            int trialsInSet, ConditionSpec condition, ViewingPattern pattern, int side)
        {
            float highlightAngle;
            float objectAngle;
            switch (pattern)
            {
                case ViewingPattern.BeforeHighlight:
                    highlightAngle = config.beforePatternHighlightAngle;
                    objectAngle = config.beforePatternObjectAngle;
                    break;
                case ViewingPattern.BeyondHighlight:
                    highlightAngle = config.beyondPatternHighlightAngle;
                    objectAngle = config.beyondPatternObjectAngle;
                    break;
                default:
                    highlightAngle = Mathf.Abs(config.highlightDirection);
                    objectAngle = 0f;
                    break;
            }

            return new PlannedTrial
            {
                Number = number,
                SetNumber = setNumber,
                TrialInSet = trialInSet,
                TrialsInSet = trialsInSet,
                Condition = condition.Condition,
                Influence = condition.Influence,
                Model = config.dynamicModel,
                WidthReference = config.widthReference,
                Pattern = pattern,
                Side = side,
                HighlightYaw = side * highlightAngle,
                ObjectYaw = side * objectAngle,
            };
        }

        /// <summary>
        /// 被験者ID から、パターンの順番を決めます。
        /// 例："P01" → 1番目の並べ方（見どころ → 手前 → 奥）
        /// </summary>
        public static ViewingPattern[] GetPatternOrder(string participantId)
        {
            int[] order = PatternOrders[Mod(ExtractNumber(participantId) - 1, PatternOrders.Length)];
            return new[] { Patterns[order[0]], Patterns[order[1]], Patterns[order[2]] };
        }

        /// <summary>
        /// 本番で比べる条件の一覧を返します。0 番目が先行研究の制御、1 番目以降が動的制御（影響度の一覧の順）。
        /// </summary>
        public static List<ConditionSpec> ExperimentConditions(ExperimentConfig config)
        {
            var list = new List<ConditionSpec> { new ConditionSpec(ViewingCondition.FixedControl) };
            foreach (float k in config.ActiveExperimentInfluences)
            {
                list.Add(new ConditionSpec(ViewingCondition.DynamicControl, k));
            }
            return list;
        }

        /// <summary>
        /// 被験者ID と「何番目のパターンか」から、そのパターンの中での条件の順番を決めます。
        /// パターンの位置ごとに表の行をずらすので、同じ被験者でもパターンごとに順番が変わります。
        /// </summary>
        /// <param name="participantId">被験者ID</param>
        /// <param name="patternPosition">何番目のパターンか（0, 1, 2）</param>
        /// <param name="config">設定ファイル（条件の一覧を作るのに使う）</param>
        public static ConditionSpec[] GetConditionOrder(string participantId, int patternPosition,
            ExperimentConfig config)
        {
            List<ConditionSpec> conditions = ExperimentConditions(config);
            int[][] square = BalancedLatinSquare(conditions.Count);

            int row = Mod(ExtractNumber(participantId) - 1 + patternPosition, square.Length);
            var order = new ConditionSpec[conditions.Count];
            for (int i = 0; i < order.Length; i++) order[i] = conditions[square[row][i]];
            return order;
        }

        /// <summary>
        /// 釣り合い型ラテン方格（Williams 法）の表を作ります。
        /// <para>
        /// 返すのは「順番の表」で、1行が1人分の順番、中身は条件の番号（0 〜 n−1）です。<br/>
        /// ・どの列（何番目か）にも、各条件が同じ回数ずつ現れます。<br/>
        /// ・「条件 a の直後に条件 b」という組が、すべての (a, b) で同じ回数ずつ現れます。<br/>
        /// n が偶数なら n 行、奇数なら 2n 行（逆順の行を足して釣り合わせる）です。
        /// </para>
        /// <para>
        /// 作り方：1行目を 0, 1, n−1, 2, n−2, 3, …とし、i 行目はそのすべての数に i を足して n で割った余りにします。
        /// 例（n = 4）：0 1 3 2 ／ 1 2 0 3 ／ 2 3 1 0 ／ 3 0 2 1
        /// </para>
        /// </summary>
        /// <param name="n">条件の数（1 以上）</param>
        public static int[][] BalancedLatinSquare(int n)
        {
            // 1行目を作る：小さい方から 1, 2, …、大きい方から n−1, n−2, … を交互に取る
            var first = new int[n];
            int low = 1, high = n - 1;
            for (int j = 1; j < n; j++)
            {
                first[j] = j % 2 == 1 ? low++ : high--;
            }

            var rows = new List<int[]>();
            for (int i = 0; i < n; i++)
            {
                var row = new int[n];
                for (int j = 0; j < n; j++) row[j] = (first[j] + i) % n;
                rows.Add(row);
            }

            // 条件が奇数個のときは、そのままだと「直後に来る組」の回数が偏るので、逆順の行も使う
            if (n % 2 == 1 && n > 1)
            {
                int count = rows.Count;
                for (int i = 0; i < count; i++)
                {
                    var reversed = (int[])rows[i].Clone();
                    System.Array.Reverse(reversed);
                    rows.Add(reversed);
                }
            }
            return rows.ToArray();
        }

        /// <summary>割り算の余り（負の数でも 0 以上になる）</summary>
        private static int Mod(int value, int divisor)
        {
            return ((value % divisor) + divisor) % divisor;
        }

        /// <summary>
        /// 文字列の中の数字だけを取り出して整数にします。数字が無ければ 1 を返します。
        /// 例："P07" → 7
        /// </summary>
        public static int ExtractNumber(string id)
        {
            var digits = new StringBuilder();
            foreach (char c in id ?? "")
            {
                if (char.IsDigit(c)) digits.Append(c);
            }
            return int.TryParse(digits.ToString(), out int value) ? value : 1;
        }

        /// <summary>
        /// 文字列から、毎回同じになる整数（ハッシュ値）を作ります。
        /// （string.GetHashCode() は環境によって実行のたびに値が変わることがあるため、自分で計算します）
        /// </summary>
        public static int StableHash(string text)
        {
            unchecked // 計算の途中で int の範囲を超えてもエラーにしない（あふれた分は捨てる）
            {
                int hash = 17;
                foreach (char c in text ?? "") hash = hash * 31 + c;
                return hash;
            }
        }

        /// <summary>パターンの日本語名を返します。</summary>
        public static string DescribePattern(ViewingPattern pattern)
        {
            switch (pattern)
            {
                case ViewingPattern.Highlight: return "見どころの鑑賞";
                case ViewingPattern.BeforeHighlight: return "見どころより手前の鑑賞";
                case ViewingPattern.BeyondHighlight: return "見どころより奥の鑑賞";
                default: return pattern.ToString();
            }
        }

        /// <summary>
        /// 条件の名前を CSV やファイル名用の文字にします（例：Fixed、Dynamic_k0.5、反比例型は Hyperbolic_k0.5、2次型は Quadratic_k0.5）。
        /// </summary>
        public static string ConditionCode(ViewingCondition condition, float? influence,
            DynamicModel model = DynamicModel.Linear)
        {
            switch (condition)
            {
                case ViewingCondition.NoControl: return "NoControl";
                case ViewingCondition.FixedControl: return "Fixed";
                default:
                    string name = model == DynamicModel.Linear ? "Dynamic_k" : model + "_k"; // 直線型は以前からの名前
                    return name + (influence ?? 0f).ToString("0.###", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>動的制御の式の日本語名を返します。</summary>
        public static string DescribeModel(DynamicModel model)
        {
            switch (model)
            {
                case DynamicModel.Hyperbolic: return "反比例型";
                case DynamicModel.Quadratic: return "2次型";
                default: return "直線型";
            }
        }

        /// <summary>見どころ範囲の幅の固定のしかたの日本語名を返します。</summary>
        public static string DescribeWidthReference(WidthReference reference)
        {
            return reference == WidthReference.Real ? "w を r で固定" : "w を v で固定";
        }

        /// <summary>向きの日本語名を返します（+1 → 右、−1 → 左）。</summary>
        public static string DescribeSide(int side)
        {
            return side >= 0 ? "右" : "左";
        }

        /// <summary>向きを CSV 用の1文字で返します（+1 → R、−1 → L）。</summary>
        public static string SideCode(int side)
        {
            return side >= 0 ? "R" : "L";
        }
    }
}
