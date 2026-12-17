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
        [Header("■ 動的制御のパラメータ（節点が2つある折れ線の式）")]

        [Tooltip("s_ref：基準の傾き。先行研究（制御一定）の条件ではこの値で固定され、動的制御では ω が ω_std 以上のときにこの値になります。\n元研究の最適値（w = 20 で見どころの見やすさを重視したとき）の 0.55。")]
        [Range(0.05f, 1f)]
        [FormerlySerializedAs("minSlope")] // 以前の項目名（minSlope）で保存された値を引き継ぐ
        public float referenceSlope = 0.55f;

        [Tooltip("ω_std：標準角速度 [度/秒]。ふつうに見回すときの速さ。この速さ以上では、動的制御は元研究と同じ強さになり、これより遅いと弱くなります。\n「頭の動きの計測モード」で測った値に合わせてください（初期値は測定した 45）。")]
        [Min(1f)]
        public float standardOmega = 45f;

        [Tooltip("本番の実験で使う「角速度の影響度 k」の一覧。動的制御の条件はこの数だけでき、先行研究の条件と合わせて n+1 条件になります。\nk は s-ω グラフの直線部分の傾き [1/(度/秒)] で、(1 − s_ref)/ω_std 以上にします（ω_std=45 なら 0.01 以上）。\nk が下限のとき ω = 0 でだけ制御なし、大きいほど制御なしの範囲が広がります。評価モードで絞り込んだ3つを入れる想定（初期値は仮）。")]
        public float[] experimentInfluences = { 0.01f, 0.02f, 0.04f };

        [Header("■ 影響度候補値評価モード")]

        [Tooltip("評価モードで試す「角速度の影響度 k」の候補の一覧（どれも (1 − s_ref)/ω_std 以上）。\n初期値は予備実験の粗い3段階で、左の節点（制御なしになる角速度）が 0, 22.5, 33.75°/秒 になる値です（ω_std=45 のとき）。\n本実験では、予備実験で良さそうだった値の周辺を細かく調べます。")]
        public float[] candidateInfluences = { 0.01f, 0.02f, 0.04f };

        [Tooltip("「線形の上限 L 候補値評価モード」で試す、傾き s の変化の速さの上限 L [1/秒] の一覧。\n" +
                 "s は 1 秒あたり L までしか変わりません（L=3 なら、72Hz で 1 フレーム 0.042 まで。0.45 の変化に 0.15 秒）。\n" +
                 "小さいほど飛びは小さく、遅れは大きくなります。負の値は「無制限」（いままでの動的制御）です。0 は使えません。")]
        public float[] candidateRateLimits = { 1f, 2f, 3f, -1f };

        [Tooltip("L の候補を比べるときに固定する、角速度の影響度 k（(1 − s_ref)/ω_std 以上）。")]
        public float rateLimitInfluence = 0.02f;

        [Tooltip("本実験と k の比較の動的制御にかける、s の変化の速さの上限 L [1/秒]。0 はかけない（いままでと同じ）。\n" +
                 "L の比較で決めた値を入れます。L の比較の試行には影響しません（そちらは Candidate Rate Limits）。")]
        [Min(0f)]
        public float fixedRateLimit = 0f;

        [Tooltip("候補を何周評価するか（k の比較と L の比較の両方で使います）。1周の中では同じ候補は2回出ません。")]
        [Range(1, 5)]
        public int candidateRounds = 2;

        [Tooltip("オン：6試行のたびに、VR 内の画面で「見やすさ」を 0〜10 点で採点します。\nオフ（予備実験）：採点画面は出さず、HMD を外してアンケートに答えてもらいます（回答は Excel に記録）。")]
        public bool candidateScoreInVr = false;

        [Header("■ 角速度の計算")]

        [Tooltip("N：角速度の計算に使うフレーム数。直近 N フレームの角速度を単純平均します（元研究と同じく 5）。")]
        [Range(1, 30)]
        public int velocityFrameCount = 5;

        [Tooltip("τ：傾き s の変化を滑らかにする時定数 [秒]（動的制御のときだけ効きます）。0 で滑らかにしない（いままでと同じ）。\n" +
                 "s は ω で決まるので、頭を急に動かす・止めると 1 フレームで大きく変わり、視界が飛ぶ（かくかくする）ことがあります。\n" +
                 "τ を 0.05〜0.2 にすると、s が目標に追いつくまで τ 秒かけます（s の平均は変わらず、遅れるだけ）。\n" +
                 "体験して確かめるためのものです。確かめたら 0 に戻してください（再生中に変えた値は、アセットに残ります）。")]
        [Range(0f, 1f)]
        public float slopeSmoothingSeconds = 0f;

        // -----------------------------------------------------------------
        [Header("■ ω の揺れを取る前処理（One Euro フィルタ）")]
        // -----------------------------------------------------------------

        [Tooltip("オンにすると、5フレーム平均の ω の細かい揺れを One Euro フィルタで取ってから s を決めます。\n" +
                 "再生中は O キーでも切り替えて比べられます。")]
        public bool useOmegaOneEuro = false;

        [Tooltip("変化が無いときのカットオフ周波数 [Hz]。小さいほど揺れが減りますが、ゆっくりの動きで遅れます。")]
        [Range(0.1f, 10f)]
        public float oneEuroMinCutoff = 1f;

        [Tooltip("ω の変化が速いほどカットオフを上げる割合。大きいほど速い動きで遅れませんが、揺れも残ります。")]
        [Range(0f, 0.1f)]
        public float oneEuroBeta = 0.01f;

        // -----------------------------------------------------------------
        [Header("■ 見回し方3パターンの計測（角速度・角加速度）")]
        // -----------------------------------------------------------------

        [Tooltip("1回の計測の長さ [秒]")]
        [Range(5f, 60f)]
        public float lookAroundSeconds = 15f;

        [Tooltip("1つのパターンを何回測るか")]
        [Range(1, 5)]
        public int lookAroundTrialsPerPattern = 2;

        [Tooltip("揺れを除いた ω・α（smooth）を求めるとき、前後に使う時間 [秒]。後から変えて「集計し直す」もできます。")]
        [Range(0.03f, 0.5f)]
        public float lookAroundSmoothingHalfWindow = 0.1f;

        [Tooltip("区間の分け方：0.2 秒間の速さの変化が、いまの速さのこの割合以内なら「速度維持」にします（それ以外は加速中・減速中）。")]
        [Range(0.05f, 0.5f)]
        public float lookAroundSteadyTolerance = 0.2f;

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

        /// <summary>L：ベジェ曲線で置き換える長さ [度]</summary>
        public float L => bezierLength;

        /// <summary>ω_std：標準角速度 [度/秒]</summary>
        public float OmegaStd => standardOmega;

        /// <summary>影響度 k の下限 (1 − s_ref)/ω_std</summary>
        public float MinInfluence => HighlightMapping.MinimumInfluence(standardOmega, referenceSlope);

        /// <summary>
        /// 影響度を指定していないとき（カメラ挙動チェックなど）に使う k。本番で使う k の真ん中の値です。
        /// </summary>
        public float DefaultInfluence => experimentInfluences != null && experimentInfluences.Length > 0
            ? experimentInfluences[experimentInfluences.Length / 2]
            : MinInfluence;

        /// <summary>
        /// パラメータが正しいかを調べます。問題があれば message に理由が入ります。
        /// </summary>
        public bool IsValid(out string message)
        {
            // ⓪ 傾きと角速度の設定
            if (referenceSlope >= 1f)
            {
                message = $"基準の傾き s_ref={referenceSlope} は 1 より小さくしてください（1 だと制御がありません）。";
                return false;
            }
            if (standardOmega <= 0f)
            {
                message = "標準角速度 ω_std は 0 より大きくしてください。";
                return false;
            }
            if (!AreValidInfluences(experimentInfluences, "本番で使う影響度", MinInfluence, out message) ||
                !AreValidInfluences(candidateInfluences, "候補の影響度", MinInfluence, out message) ||
                !AreValidInfluences(new[] { rateLimitInfluence }, "L の比較で固定する影響度", MinInfluence, out message) ||
                !AreValidRateLimits(candidateRateLimits, out message))
            {
                return false;
            }

            // ① 基本の φ（見どころの鑑賞パターン・カメラ挙動チェック用）
            //    実際に使う傾きで一番小さいのは s_ref なので、s_ref で制御関数が作れるかを調べる
            if (!HighlightMapping.Validate(highlightDirection, highlightWidth, referenceSlope, bezierLength, out message))
            {
                return false;
            }

            // ② 手前・奥のパターンの見どころの角度でも、制御関数が成り立つか
            //    （φ の値によって s の下限や L の上限が変わるため、パターンごとに調べる）
            foreach (float angle in new[] { beforePatternHighlightAngle, beyondPatternHighlightAngle })
            {
                if (!HighlightMapping.Validate(angle, highlightWidth, referenceSlope, bezierLength, out string detail))
                {
                    message = $"パターンの見どころの角度 {angle}° では制御関数が作れません：{detail}";
                    return false;
                }
            }

            // ②' 実視線方向 r で幅を固定するモード：r 上の幅 w/s_ref で、制御関数が成り立つか
            //     （仮想視線方向の幅は s によって変わるので、一番広い s = 1 を調べる。s = s_ref は ①② と同じ形）
            if (widthReference == WidthReference.Real)
            {
                foreach (float angle in new[] { highlightDirection, beforePatternHighlightAngle, beyondPatternHighlightAngle })
                {
                    if (!HighlightMapping.Validate(angle, RealW, 1f, bezierLength, out string detail))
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
        /// 影響度の一覧が正しいか（空でなく、すべて下限 min 以上で、重複がないか）を調べます。
        /// </summary>
        private bool AreValidInfluences(float[] values, string name, float min, out string message)
        {
            if (values == null || values.Length == 0)
            {
                message = $"{name}の一覧が空です。1つ以上入れてください。";
                return false;
            }
            for (int i = 0; i < values.Length; i++)
            {
                // 小数の計算の誤差で、下限ちょうどの値がはじかれないように、わずかに余裕を持たせる
                if (values[i] < min * 0.9999f)
                {
                    message = $"{name}の値 {values[i]} が下限より小さいです。ω_std={standardOmega}、s_ref={referenceSlope} では " +
                              $"{min:0.#####} 以上にしてください。";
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
        /// L の候補の一覧が正しいか（空でなく、0 がなく、重複がないか）を調べます。負の値はどれも「無制限」なので、1つまでです。
        /// </summary>
        private static bool AreValidRateLimits(float[] values, out string message)
        {
            if (values == null || values.Length == 0)
            {
                message = "L の候補の一覧が空です。1つ以上入れてください。";
                return false;
            }
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] == 0f)
                {
                    message = "L の候補に 0 は使えません（s が動かなくなります）。上限をつけないときは負の値を入れてください。";
                    return false;
                }
                for (int j = i + 1; j < values.Length; j++)
                {
                    bool bothUnlimited = values[i] < 0f && values[j] < 0f;
                    if (bothUnlimited || Mathf.Approximately(values[i], values[j]))
                    {
                        message = bothUnlimited
                            ? "L の候補に負の値（無制限）が2つあります。1つにしてください。"
                            : $"L の候補に同じ値（{values[i]}）が2回あります。";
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
