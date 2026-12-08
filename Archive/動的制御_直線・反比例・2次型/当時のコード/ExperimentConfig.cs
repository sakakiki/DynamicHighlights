// =====================================================================
// ExperimentConfig.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   実験のパラメータ（φ, w, s_ref, ω_std, 影響度 k, N など）をまとめて保存しておく「設定ファイル」です。
//
// 【ScriptableObject（スクリプタブルオブジェクト）とは】
//   Unity で「データだけを入れておくファイル（アセット）」を作るための仕組みです。
//   普通のスクリプト（MonoBehaviour）はシーン内の GameObject に付けて使いますが、
//   ScriptableObject は Project ウィンドウに .asset ファイルとして保存されます。
//   → 「パラメータを変えるときはこのファイルだけ触ればよい」状態にできます。
//   → 設定違いのファイル（例：影響度の候補を変えた版）を複数作って切り替えることもできます。
//
//   作り方：Project ウィンドウで右クリック → Create → DynamicHighlights → 実験設定
//   （メニュー「DynamicHighlights → 実験シーンを作成」を実行すると自動で1つ作られます）
//
// 【他のファイルとの関係】
//   GazeDirectionController / ExperimentFlow / ExperimentLogger / DebugHud が
//   このファイルの値を読み取って動きます。
// =====================================================================

using DynamicHighlights.Core;
using UnityEngine;
using UnityEngine.Serialization;

namespace DynamicHighlights
{
    /// <summary>
    /// 視聴条件（実験で比較する3つの条件）です。
    /// <para>enum（列挙型）は「決まった選択肢のどれか」を表す型です。</para>
    /// </summary>
    public enum ViewingCondition
    {
        /// <summary>通常のVR視聴（視線方向制御なし。v = r）</summary>
        NoControl = 0,

        /// <summary>制御の強さが一定（元にした研究のシステム。s = s_ref で固定）</summary>
        FixedControl = 1,

        /// <summary>制御の強さが角速度で変わる（本研究で新しく作るシステム）</summary>
        DynamicControl = 2,
    }

    /// <summary>
    /// 実験のパラメータをまとめた設定ファイル（ScriptableObject）です。
    /// <para>
    /// [Header] は Inspector に見出しを表示し、[Tooltip] はマウスを乗せたときに説明を表示します。
    /// [Range(最小, 最大)] を付けると Inspector にスライダーが出ます。
    /// </para>
    /// </summary>
    [CreateAssetMenu(fileName = "ExperimentConfig", menuName = "DynamicHighlights/実験設定 (ExperimentConfig)")]
    public class ExperimentConfig : ScriptableObject
    {
        // -----------------------------------------------------------------
        [Header("■ 見どころの設定（元研究の論文 2.2〜2.3節。初期値は論文の評価2で使った最適値）")]

        [Tooltip("φ：見どころ方向 [度]。開始時の正面を 0°、右回りをプラスとした角度。\n見どころは1か所だけで、正なら右側、負なら左側の 0°〜90° だけを制御します（反対側は制御なし）。\n実験では「見どころの鑑賞」パターンの角度として使い（左右は試行ごとに交互）、カメラ挙動チェックではこの値（符号つき）を使います。\n元研究の評価2は 45°。")]
        [Range(-89f, 89f)]
        public float highlightDirection = 45f;

        [Tooltip("w：見どころ範囲 [度]（仮想視線方向上の幅）。見どころのオブジェクトが見える横幅に合わせます。\nw/2 が |φ| と (90−|φ|) より小さい必要があります。元研究の評価2は 20°（予備評価で実用的とされた範囲は 10〜20°）。")]
        [Range(1f, 88f)]
        public float highlightWidth = 20f;

        [Tooltip("見どころ範囲の幅を、どちらの視線方向で固定するか。違いが出るのは動的制御だけです。\nVirtual：仮想視線方向 v 上の幅を w に固定（元研究と同じ）。\nReal：実視線方向 r 上の幅を w/s_ref（s_ref=0.55、w=20 なら約 36.4°）に固定。s = s_ref のときは元研究と同じ形になります。")]
        public WidthReference widthReference = WidthReference.Virtual;

        [Tooltip("L：折れ点の近くをベジェ曲線で置き換える長さ [度]（r-v グラフ上の長さ）。0 にすると角のある折れ線になります。\n元研究では、傾きの変化が滑らかに感じられる最小の値として 5 に固定。")]
        [Range(0f, 15f)]
        public float bezierLength = HighlightMapping.DefaultBezierLength;

        // -----------------------------------------------------------------
        [Header("■ 動的制御のパラメータ（進捗報告2のモデル）")]

        [Tooltip("角速度 ω から傾き s を決める式。\nLinear（直線型）：ω に比例して s を変え、s_min と 1 で打ち切る。影響度 k は 0 以上。\nHyperbolic（反比例型）：なめらかな曲線。影響度 k は 0〜1。s_min には近づくだけで打ち切りは起きない。\nQuadratic（2次型）：ω の2乗で下がる放物線を s_min で打ち切る。影響度 k は 0〜1。\nどの式も ω = ω_std で先行研究と同じ、k = 0 で先行研究と完全に一致します。\n本番の実験と評価モードは、ここで選んだ式を使います。")]
        public DynamicModel dynamicModel = DynamicModel.Linear;

        [Tooltip("s_ref：基準の傾き。先行研究（制御一定）の条件ではこの値で固定され、動的制御では ω = ω_std のときにこの値になります。\n元研究の最適値（w = 20 で見どころの見やすさを重視したとき）の 0.55。")]
        [Range(0.05f, 1f)]
        [FormerlySerializedAs("minSlope")] // 以前の項目名（minSlope）で保存された値を引き継ぐ
        public float referenceSlope = 0.55f;

        [Tooltip("ω_std：標準角速度 [度/秒]。ふつうに見回すときの速さ。この速さのとき、動的制御は元研究と同じ強さになります。\n「標準角速度測定モード」で測った値に合わせてください（初期値の 60 は仮の値）。")]
        [Min(1f)]
        public float standardOmega = 60f;

        [Tooltip("s_min：傾きの下限（強い制御の頭打ち）。元研究の予備評価で実用的とされた範囲の下限が 0.4 です。")]
        [Range(0.05f, 1f)]
        public float slopeLowerLimit = 0.4f;

        [Tooltip("【直線型】本番の実験で使う「角速度の影響度 k」の一覧。動的制御の条件はこの数だけでき、先行研究の条件と合わせて n+1 条件になります。\nk = 0 は先行研究と完全に一致するので入れないでください。評価モードで絞り込んだ3つを入れる想定（初期値は仮）。")]
        public float[] experimentInfluences = { 0.5f, 1.0f, 1.5f };

        [Tooltip("【反比例型】本番の実験で使う影響度 k の一覧（0〜1）。考え方は直線型の一覧と同じです（初期値は仮）。")]
        public float[] hyperbolicExperimentInfluences = { 0.4f, 0.7f, 1.0f };

        [Tooltip("【2次型】本番の実験で使う影響度 k の一覧（0〜1）。考え方は直線型の一覧と同じです（初期値は仮）。")]
        public float[] quadraticExperimentInfluences = { 0.4f, 0.7f, 1.0f };

        [Header("■ 影響度候補値評価モード")]

        [Tooltip("【直線型】評価モードで試す「角速度の影響度 k」の候補の一覧。")]
        public float[] candidateInfluences = { 0.25f, 0.5f, 0.75f, 1.0f, 1.25f, 1.5f, 1.75f, 2.0f, 2.25f };

        [Tooltip("【反比例型】評価モードで試す影響度 k の候補の一覧（0〜1）。")]
        public float[] hyperbolicCandidateInfluences = { 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1.0f };

        [Tooltip("【2次型】評価モードで試す影響度 k の候補の一覧（0〜1）。")]
        public float[] quadraticCandidateInfluences = { 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1.0f };

        [Tooltip("候補を何周評価するか。1周の中では同じ候補は2回出ません。")]
        [Range(1, 5)]
        public int candidateRounds = 2;

        [Header("■ 式の型の比較モード（直線型・反比例型・2次型を同じ k で採点する）")]

        [Tooltip("比べるときの影響度 k（すべての型で同じ値を使う）。")]
        [Range(0f, 1f)]
        public float comparisonInfluence = 1f;

        [Tooltip("3つの型を何周評価するか。1周の中では同じ型は2回出ません。")]
        [Range(1, 5)]
        public int comparisonRounds = 2;

        [Header("■ 角速度の計算")]

        [Tooltip("N：角速度の計算に使うフレーム数。直近 N フレームの角速度を単純平均します（元研究と同じく 5）。")]
        [Range(1, 30)]
        public int velocityFrameCount = 5;

        // -----------------------------------------------------------------
        [Header("■ 試行のパターン（角度は正面からの大きさ [度]。左右は試行ごとに交互）")]

        [Tooltip("「見どころより手前の鑑賞」パターンの見どころの角度 [度]。鑑賞対象（青い箱）はこれより手前に置きます。")]
        [Range(1f, 89f)]
        public float beforePatternHighlightAngle = 60f;

        [Tooltip("「見どころより手前の鑑賞」パターンの鑑賞対象（青い箱）の角度 [度]。見どころ範囲の外にしてください。")]
        [Range(1f, 89f)]
        public float beforePatternObjectAngle = 30f;

        [Tooltip("「見どころより奥の鑑賞」パターンの見どころの角度 [度]。鑑賞対象（青い箱）はこれより奥に置きます。")]
        [Range(1f, 89f)]
        public float beyondPatternHighlightAngle = 30f;

        [Tooltip("「見どころより奥の鑑賞」パターンの鑑賞対象（青い箱）の角度 [度]。見どころ範囲の外にしてください。")]
        [Range(1f, 89f)]
        public float beyondPatternObjectAngle = 60f;

        [Tooltip("1セット（同じ条件・同じパターン）の中で、左右それぞれ何回ずつ試行するか。\n1セットの試行数はこの2倍（右左交互）になります。")]
        [Range(1, 10)]
        public int trialsPerSide = 3;

        // -----------------------------------------------------------------
        [Header("■ 実験の進行")]

        [Tooltip("ON：本番の前に「通常のVR視聴」で練習セット（3パターンを1回ずつ）を行う（練習のログも保存されます）。")]
        public bool includePracticeTrial = true;

        [Tooltip("1試行の制限時間 [秒]。0 にすると制限なし（実験者が Space キーで終了する）。")]
        [Min(0f)]
        public float trialDurationSeconds = 0f;

        [Tooltip("オブジェクトを「見ている」と判定する角度 [度]。視野の中心からこの角度以内にあれば注視中とみなします。")]
        [Range(1f, 45f)]
        public float gazeAngleThreshold = 10f;

        [Tooltip("ON：注視中のオブジェクトの色を変える（動作確認用。本番では OFF 推奨：被験者の行動に影響するため）。")]
        public bool highlightGazedTarget = false;

        // -----------------------------------------------------------------
        // 以下は「プロパティ」です。スライドと同じ記号の名前で値を読めるようにしています。
        // 例：config.Phi は config.highlightDirection と同じ値です。

        /// <summary>φ：見どころ方向 [度]</summary>
        public float Phi => highlightDirection;

        /// <summary>w：見どころ範囲 [度]</summary>
        public float W => highlightWidth;

        /// <summary>「r で固定」するときの、実視線方向上の幅 w/s_ref [度]</summary>
        public float RealW => HighlightMapping.RealWidth(highlightWidth, referenceSlope);

        /// <summary>s_ref：基準の傾き（先行研究の s）</summary>
        public float SRef => referenceSlope;

        /// <summary>s_min：傾きの下限</summary>
        public float SMin => slopeLowerLimit;

        /// <summary>L：ベジェ曲線で置き換える長さ [度]</summary>
        public float L => bezierLength;

        /// <summary>ω_std：標準角速度 [度/秒]</summary>
        public float OmegaStd => standardOmega;

        /// <summary>指定した式で、本番の実験に使う影響度の一覧</summary>
        public float[] ExperimentInfluencesFor(DynamicModel model)
        {
            switch (model)
            {
                case DynamicModel.Hyperbolic: return hyperbolicExperimentInfluences;
                case DynamicModel.Quadratic: return quadraticExperimentInfluences;
                default: return experimentInfluences;
            }
        }

        /// <summary>指定した式で、評価モードに使う影響度の候補の一覧</summary>
        public float[] CandidateInfluencesFor(DynamicModel model)
        {
            switch (model)
            {
                case DynamicModel.Hyperbolic: return hyperbolicCandidateInfluences;
                case DynamicModel.Quadratic: return quadraticCandidateInfluences;
                default: return candidateInfluences;
            }
        }

        /// <summary>いま選んでいる式（dynamicModel）の、本番で使う影響度の一覧</summary>
        public float[] ActiveExperimentInfluences => ExperimentInfluencesFor(dynamicModel);

        /// <summary>いま選んでいる式の、影響度の候補の一覧</summary>
        public float[] ActiveCandidateInfluences => CandidateInfluencesFor(dynamicModel);

        /// <summary>
        /// 影響度を指定していないとき（カメラ挙動チェックなど）に使う k。その式で本番に使う k の真ん中の値です。
        /// </summary>
        public float DefaultInfluenceFor(DynamicModel model)
        {
            float[] values = ExperimentInfluencesFor(model);
            return values != null && values.Length > 0 ? values[values.Length / 2] : 1f;
        }

        /// <summary>
        /// パラメータが正しいかを調べます。問題があれば message に理由が入ります。
        /// </summary>
        public bool IsValid(out string message)
        {
            // ⓪ 傾きと角速度の設定
            if (slopeLowerLimit > referenceSlope)
            {
                message = $"傾きの下限 s_min={slopeLowerLimit} は、基準の傾き s_ref={referenceSlope} 以下にしてください。";
                return false;
            }
            if (standardOmega <= 0f)
            {
                message = "標準角速度 ω_std は 0 より大きくしてください。";
                return false;
            }
            if (dynamicModel == DynamicModel.Hyperbolic &&
                (referenceSlope >= 1f || slopeLowerLimit >= referenceSlope))
            {
                message = $"反比例型の式では、s_min={slopeLowerLimit} ＜ s_ref={referenceSlope} ＜ 1 にしてください。";
                return false;
            }
            if (!AreValidInfluences(experimentInfluences, "本番で使う影響度（直線型）", float.MaxValue, out message) ||
                !AreValidInfluences(candidateInfluences, "候補の影響度（直線型）", float.MaxValue, out message) ||
                !AreValidInfluences(hyperbolicExperimentInfluences, "本番で使う影響度（反比例型）", 1f, out message) ||
                !AreValidInfluences(hyperbolicCandidateInfluences, "候補の影響度（反比例型）", 1f, out message) ||
                !AreValidInfluences(quadraticExperimentInfluences, "本番で使う影響度（2次型）", 1f, out message) ||
                !AreValidInfluences(quadraticCandidateInfluences, "候補の影響度（2次型）", 1f, out message))
            {
                return false;
            }

            // ① 基本の φ（見どころの鑑賞パターン・カメラ挙動チェック用）
            //    実際に使う傾きで一番小さいのは下限 s_min なので、s_min で制御関数が作れるかを調べる
            if (!HighlightMapping.Validate(highlightDirection, highlightWidth, slopeLowerLimit, bezierLength, out message))
            {
                return false;
            }

            // ② 手前・奥のパターンの見どころの角度でも、制御関数が成り立つか
            //    （φ の値によって s の下限や L の上限が変わるため、パターンごとに調べる）
            foreach (float angle in new[] { beforePatternHighlightAngle, beyondPatternHighlightAngle })
            {
                if (!HighlightMapping.Validate(angle, highlightWidth, slopeLowerLimit, bezierLength, out string detail))
                {
                    message = $"パターンの見どころの角度 {angle}° では制御関数が作れません：{detail}";
                    return false;
                }
            }

            // ②' 実視線方向 r で幅を固定するモード：r 上の幅 w/s_ref で、制御関数が成り立つか
            //     （仮想視線方向の幅は s によって変わるので、一番広い s = 1 と、一番強い s = s_min の両方を調べる）
            if (widthReference == WidthReference.Real)
            {
                foreach (float angle in new[] { highlightDirection, beforePatternHighlightAngle, beyondPatternHighlightAngle })
                {
                    float narrow = HighlightMapping.EffectiveWidth(widthReference, highlightWidth, referenceSlope, slopeLowerLimit);
                    if (!HighlightMapping.Validate(angle, RealW, 1f, bezierLength, out string detail) ||
                        !HighlightMapping.Validate(angle, narrow, slopeLowerLimit, bezierLength, out detail))
                    {
                        message = $"w を r で固定するモード（r 上の幅 {RealW:F1}°）では、見どころの角度 {angle}° で制御関数が作れません：{detail}";
                        return false;
                    }
                }
            }

            // ③ 鑑賞対象（青い箱）が見どころ範囲（φ ± w/2）の中に入っていないか
            if (!IsOutsideHighlight(beforePatternObjectAngle, beforePatternHighlightAngle, out message) ||
                !IsOutsideHighlight(beyondPatternObjectAngle, beyondPatternHighlightAngle, out message))
            {
                return false;
            }

            // ④ 手前・奥の向きが名前どおりか
            if (beforePatternObjectAngle >= beforePatternHighlightAngle)
            {
                message = "「手前の鑑賞」では、鑑賞対象の角度を見どころより小さくしてください。";
                return false;
            }
            if (beyondPatternObjectAngle <= beyondPatternHighlightAngle)
            {
                message = "「奥の鑑賞」では、鑑賞対象の角度を見どころより大きくしてください。";
                return false;
            }

            message = string.Empty;
            return true;
        }

        /// <summary>
        /// 影響度の一覧が正しいか（空でなく、すべて 0 以上 max 以下で、重複がないか）を調べます。
        /// </summary>
        private static bool AreValidInfluences(float[] values, string name, float max, out string message)
        {
            if (values == null || values.Length == 0)
            {
                message = $"{name}の一覧が空です。1つ以上入れてください。";
                return false;
            }
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] < 0f)
                {
                    message = $"{name}に負の値（{values[i]}）があります。0 以上にしてください。";
                    return false;
                }
                if (values[i] > max)
                {
                    message = $"{name}に {max} より大きい値（{values[i]}）があります。反比例型と2次型の影響度は 0〜1 にしてください。";
                    return false;
                }
                for (int j = i + 1; j < values.Length; j++)
                {
                    if (Mathf.Approximately(values[i], values[j]))
                    {
                        message = $"{name}に同じ値（{values[i]}）が2回あります。";
                        return false;
                    }
                }
            }
            message = string.Empty;
            return true;
        }

        /// <summary>
        /// 鑑賞対象の角度が、見どころ範囲（仮想視線方向で φ − w/2 〜 φ + w/2）の外にあるかを調べます。
        /// r で固定するモードでは、仮想視線方向の幅が最大で w/s_ref まで広がるので、その幅で調べます。
        /// </summary>
        private bool IsOutsideHighlight(float objectAngle, float highlightAngle, out string message)
        {
            float widest = widthReference == WidthReference.Real ? RealW : highlightWidth;
            if (Mathf.Abs(objectAngle - highlightAngle) <= widest / 2f)
            {
                message = $"鑑賞対象の角度 {objectAngle}° が、見どころ（{highlightAngle}°）の見どころ範囲（幅 {widest:F1}°）の中に入っています。";
                return false;
            }
            message = string.Empty;
            return true;
        }

        /// <summary>
        /// OnValidate は、Inspector で値を変更したときに Unity が自動で呼ぶ関数です。
        /// ここでパラメータをチェックし、間違っていれば Console に警告を出します。
        /// </summary>
        private void OnValidate()
        {
            if (!IsValid(out string message))
            {
                Debug.LogWarning($"[ExperimentConfig] パラメータに問題があります：{message}", this);
            }
        }
    }
}
