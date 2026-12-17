// =====================================================================
// GazeDirectionController.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   このシステムの「心臓部」です。毎フレーム次の処理を行います。
//
//     ① HMD の向きを読む                     （HeadPoseSource）
//     ② 実視線方向 r を求める                 （開始時の正面を 0° とした角度）
//     ③ 角速度 ω を求める                     （AngularVelocityEstimator：直近 N フレームの単純平均。元研究と同じ）
//     ④ 傾き s を決める                       （条件によって 1 / s_ref / s(ω)。設定でオンなら、ω の揺れを
//                                              One Euro フィルタで取ってから s を決める）
//     ⑤ 仮想視線方向 v を求める               （HighlightMapping：スライド5の折れ線）
//     ⑥ カメラを「v の方向」に向ける
//
// 【カメラの向きの決め方（⑥の詳しい説明）】
//   HMD をかぶった人が右に 30° 向いたとき（r = 30°）、
//   画面には「右に v° 向いたときの景色」を映したい、というのが視線方向制御です。
//   そこで、カメラの回転を次のように作ります。
//
//     カメラの回転 = （ヨー方向に (v − r) だけ回す） × （HMD の実際の回転）
//
//   すると、カメラの左右の向きは r + (v − r) = v になります。
//   上下（ピッチ）と首のかしげ（ロール）は HMD のまま変わりません。
//
// 【いつ処理するか（Unity の実行順の話）】
//   Unity では1フレームの中で、だいたい次の順に関数が呼ばれます。
//     Update（全スクリプト） → LateUpdate（全スクリプト） → 描画の直前（BeforeRender） → 描画
//   ・LateUpdate：ω を計算して s を決め、v を計算します（1フレームに1回）。
//   ・BeforeRender：描画の直前に HMD の最新の向きがもう一度届くので、
//     同じ s のまま r と v だけ計算し直し、カメラに反映します。
//     こうすると、頭の動きと映像のズレ（遅延）が小さくなり、酔いにくくなります。
//     （HMD が無い模擬操作のときは BeforeRender の更新は来ないので LateUpdate だけで動きます）
//
//   ・ω の時刻：HMD を使っているときは、r と同じ「HMD の表示時刻」（Core/DisplayClock.cs）を使います。
//     描画が遅れたフレームで r が先へ飛んでも、時刻も同じだけ進むので ω が跳ねません（2026-12-11 の修正）。
//
//   [DefaultExecutionOrder(-100)] は「他のスクリプトより先に実行する」という指定です。
//   これにより、ExperimentFlow（ログ記録）より先に、このフレームの r, v, ω, s が計算されます。
//
// 【他のファイルとの関係】
//   ・ExperimentConfig     … パラメータ（φ, w, s_ref, ω_std, k, N）を読む
//   ・HeadPoseSource       … HMD の向きを読む
//   ・HighlightMapping     … 数式（スライド4・5・7）
//   ・AngularVelocityEstimator … 角速度 ω の推定
//   ・SlopeSmoother / SlopeRateLimiter … s の変化を滑らかにする（τ）／速さに上限をつける（L）
//   ・OneEuroFilter            … s を決める前に、ω の細かい揺れを取る
//   ・ExperimentFlow       … 条件の切り替え（SetCondition）とリセンター（Recenter）を呼ぶ
//   ・ExperimentLogger / DebugHud … RealYaw, VirtualYaw, Omega, Slope などを読む
// =====================================================================

using DynamicHighlights.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace DynamicHighlights
{
    /// <summary>
    /// HMD の向きから仮想視線方向 v を計算し、カメラに反映するコンポーネントです。
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class GazeDirectionController : MonoBehaviour
    {
        // =================================================================
        // Inspector で設定する項目
        // =================================================================

        [Header("■ 参照（シーン作成メニューで自動設定されます）")]

        [Tooltip("実験パラメータの設定ファイル")]
        public ExperimentConfig config;

        [Tooltip("頭の向きを取得するコンポーネント")]
        public HeadPoseSource headPose;

        [Tooltip("向きを制御するカメラの Transform")]
        public Transform viewCamera;

        [Header("■ 現在の条件")]

        [Tooltip("視聴条件。実験中は ExperimentFlow が自動で切り替えます。動作確認のときは手動で変えてもOK。")]
        public ViewingCondition condition = ViewingCondition.NoControl;

        // =================================================================
        // 外から読める「いまの状態」（プロパティ）
        // { get; private set; } は「外からは読むだけ、書き換えはこのクラスの中だけ」という意味です。
        // =================================================================

        /// <summary>実視線方向 r [度]（開始時の正面が 0°、右回りがプラス、-180〜180）</summary>
        public float RealYaw { get; private set; }

        /// <summary>仮想視線方向 v [度]（画面に映っている向き）</summary>
        public float VirtualYaw { get; private set; }

        /// <summary>
        /// 角速度 ω [度/秒]。HMD を使っているときは、r と同じ「表示時刻」（Core/DisplayClock.cs）で求めます。
        /// </summary>
        public float Omega { get; private set; }

        /// <summary>
        /// s を決めるのに使う ω [度/秒]。One Euro フィルタがオンならフィルタをかけた値、オフなら Omega と同じ。
        /// （Omega はフィルタをかける前の N フレーム平均のまま。頭の動きの計測はそちらを使う）
        /// </summary>
        public float ControlOmega { get; private set; }

        // ω の揺れを取るフィルタ（オンのときだけ持つ）
        private OneEuroFilter _omegaFilter;

        /// <summary>
        /// 設定の useOmegaOneEuro を一時的に変えるための上書き値（体験して比べるときに O キーで切り替える）。
        /// null なら設定の値。
        /// </summary>
        public bool? OmegaFilterOverride { get; set; }

        /// <summary>いま ω のフィルタをかける設定になっているか</summary>
        public bool OmegaFilterEnabled => OmegaFilterOverride ?? (config != null && config.useOmegaOneEuro);

        /// <summary>いまかけているフィルタの f_min [Hz] と β（かけていないときは 0）。ログに書く。</summary>
        public float OmegaFilterMinCutoffInUse => _omegaFilter != null ? _omegaFilter.MinCutoff : 0f;
        public float OmegaFilterBetaInUse => _omegaFilter != null ? _omegaFilter.Beta : 0f;

        /// <summary>ω を求めたときの時刻 [秒]（表示時刻か Unity の時刻か は UsesDisplayTime で分かる）</summary>
        public double OmegaTime { get; private set; }

        /// <summary>ω の時刻に表示時刻を使っているか（HMD を使っているとき true。模擬操作・自動再生では false）</summary>
        public bool UsesDisplayTime { get; private set; }

        /// <summary>
        /// 確認用：修正前と同じ Unity の時刻（Time.timeAsDouble）で求めた ω [度/秒]。制御には使わない。
        /// ログに並べて書き、表示時刻に替えた効果を確かめるためのもの（2026-12-11）。
        /// </summary>
        public float OmegaUnityTime { get; private set; }

        /// <summary>見どころ範囲内の傾き s（1 = 制御なし）</summary>
        public float Slope { get; private set; } = 1f;

        /// <summary>
        /// ω から決めた「目標の」傾き s*（滑らかにする前の値）。
        /// 設定の slopeSmoothingSeconds が 0 のとき、または動的制御でないときは Slope と同じです。
        /// </summary>
        public float SlopeTarget { get; private set; } = 1f;

        // s の変化を滑らかにする計算機（動的制御で slopeSmoothingSeconds > 0 のときだけ持つ）
        private SlopeSmoother _slopeSmoother;

        /// <summary>いま s の平滑化に使っている時定数 τ [秒]（平滑化していないときは 0）。ログに書く。</summary>
        public float SmoothingSecondsInUse => _slopeSmoother != null ? _slopeSmoother.TimeConstant : 0f;

        // s の変化の速さの上限をかける計算機（動的制御で上限があるときだけ持つ）
        private SlopeRateLimiter _rateLimiter;

        /// <summary>
        /// 試行ごとに「s の変化の速さの上限 L」[1/秒] を決める値（線形モデル。Core/SlopeRateLimiter.cs）。
        /// null または 0 以下なら上限なしです。「線形の上限 L 候補値評価モード」の試行で使います。
        /// </summary>
        public float? RateLimitOverride { get; set; }

        /// <summary>いま s にかけている変化の速さの上限 L [1/秒]（上限をかけていないときは 0）。ログに書く。</summary>
        public float RateLimitInUse => _rateLimiter != null ? _rateLimiter.RatePerSecond : 0f;

        /// <summary>
        /// 設定の時定数 τ（slopeSmoothingSeconds）を一時的に変えるための上書き値 [秒]。null なら設定の値。
        /// L の比較の試行では 0 にして、L だけの違いになるようにします。
        /// </summary>
        public float? SmoothingOverride { get; set; }

        /// <summary>
        /// 試行ごとに見どころ方向 φ を変えるための上書き値 [度]（符号つき。左なら負）。
        /// <para>
        /// null なら設定ファイルの φ（highlightDirection）を使います。
        /// 実験では、ExperimentFlow が試行の開始時に、その試行の見どころの方向を入れます。
        /// 「float?」の「?」は「値が無い（null）こともある」という意味です（Nullable 型）。
        /// </para>
        /// </summary>
        public float? PhiOverride { get; set; }

        /// <summary>いま使っている見どころ方向 φ [度]（上書き値があればそれ、無ければ設定ファイルの値）</summary>
        public float CurrentPhi => PhiOverride ?? (config != null ? config.Phi : 45f);
        // 「A ?? B」は「A が null でなければ A、null なら B」という意味の書き方です。

        /// <summary>
        /// 試行ごとに「角速度の影響度 k」を変えるための上書き値。動的制御のときだけ使います。
        /// null なら設定ファイルの値（本番で使う k の真ん中）を使います。考え方は PhiOverride と同じです。
        /// </summary>
        public float? InfluenceOverride { get; set; }

        /// <summary>いま使っている角速度の影響度 k</summary>
        public float CurrentInfluence => InfluenceOverride ?? (config != null ? config.DefaultInfluence : 0f);

        /// <summary>
        /// 見どころ範囲の幅を v と r のどちらで固定するかを、一時的に変えるための上書き値。
        /// null なら設定ファイルの値（widthReference）を使います。考え方は PhiOverride と同じです。
        /// </summary>
        public WidthReference? WidthReferenceOverride { get; set; }

        /// <summary>いま使っている「幅の固定のしかた」</summary>
        public WidthReference CurrentWidthReference =>
            WidthReferenceOverride ?? (config != null ? config.widthReference : WidthReference.Virtual);

        /// <summary>
        /// いま計算に使っている、仮想視線方向上の見どころ範囲の幅 [度]。
        /// ふつうは w のままです。動的制御で「r で固定」するときだけ、傾き s に応じて変わります。
        /// </summary>
        public float CurrentWidth
        {
            get
            {
                if (config == null) return 20f;
                return condition == ViewingCondition.DynamicControl
                    ? HighlightMapping.EffectiveWidth(CurrentWidthReference, config.W, config.SRef, Slope)
                    : config.W;
            }
        }

        /// <summary>制御強度 c = (1 − s)/(1 − s_ref)（0 = 制御なし、1 = 元研究と同じ強さ、1 より大きいとより強い）</summary>
        public float ControlStrength => condition == ViewingCondition.NoControl
            ? 0f
            : HighlightMapping.ControlStrength(Slope, config != null ? config.SRef : 1f);

        /// <summary>上下の向き（ピッチ角）[度]。上を向くとプラス。</summary>
        public float Pitch { get; private set; }

        /// <summary>v − r：実際の向きと画面の向きのズレ [度]</summary>
        public float Offset => HighlightMapping.WrapAngle(VirtualYaw - RealYaw);

        // =================================================================
        // 内部で使う変数
        // =================================================================

        private AngularVelocityEstimator _estimator; // 角速度 ω を推定する計算機
        private AngularVelocityEstimator _unityTimeEstimator; // 確認用：Unity の時刻で ω を求める計算機（制御には使わない）
        private readonly DisplayClock _displayClock = new DisplayClock(); // HMD の表示時刻を組み立てる時計
        private double _lastUnitySampleTime = double.NegativeInfinity;  // 確認用の計算機に最後に記録した Unity の時刻
        private float _startYawRaw;   // リセンターしたときの HMD のヨー角（これを r = 0° とする）
        private float _lastRawYaw;    // 前回の HMD のヨー角（真上を向いたときの予備）
        private bool _needsRecenter = true; // 最初のフレームで自動的にリセンターする
        private double _lastSampleTime = double.NegativeInfinity; // 最後に角速度の計算機に記録したゲーム内時刻 [秒]

        // =================================================================
        // Unity が自動で呼ぶ関数
        // =================================================================

        /// <summary>
        /// OnEnable はコンポーネントが有効になったときに呼ばれます。
        /// ここで「入力システムの更新が終わったら OnInputAfterUpdate を呼んでね」と登録します。
        /// （+= はイベントに関数を登録する書き方です）
        /// </summary>
        private void OnEnable()
        {
            CreateEstimator();
            InputSystem.onAfterUpdate += OnInputAfterUpdate;
        }

        /// <summary>
        /// OnDisable はコンポーネントが無効になったときに呼ばれます。登録を解除します（-=）。
        /// 解除しないと、オブジェクトが消えた後も呼ばれ続けてエラーになります。
        /// </summary>
        private void OnDisable()
        {
            InputSystem.onAfterUpdate -= OnInputAfterUpdate;
        }

        /// <summary>
        /// LateUpdate は、全スクリプトの Update が終わった後に毎フレーム呼ばれます。
        /// ここで ω と s を更新し、v を計算します。
        /// </summary>
        private void LateUpdate()
        {
            Step(updateVelocity: true);
        }

        /// <summary>
        /// 入力システムの更新が終わるたびに呼ばれます。
        /// 更新の種類が「BeforeRender（描画直前）」のときだけ、最新の HMD の向きで v を計算し直します。
        /// </summary>
        private void OnInputAfterUpdate()
        {
            if (InputState.currentUpdateType == InputUpdateType.BeforeRender && headPose != null && headPose.IsHmdActive)
            {
                // ω と s は LateUpdate で計算した値のまま。r と v だけ最新にする。
                Step(updateVelocity: false);
            }
        }

        // =================================================================
        // 外から呼ぶ関数
        // =================================================================

        /// <summary>
        /// リセンター：いま向いている方向を「正面（r = 0°）」にし直します。
        /// 各試行の開始前に、被験者に正面を向いてもらってから呼びます。
        /// </summary>
        public void Recenter()
        {
            _needsRecenter = true;
        }

        /// <summary>
        /// 視聴条件を切り替えます。
        /// </summary>
        public void SetCondition(ViewingCondition newCondition)
        {
            condition = newCondition;
            // 角速度 ω は「頭がどう動いているか」で決まり、条件とは関係ないので、履歴はそのまま使い続けます。
            // （消してしまうと、カメラ挙動チェックで一時停止中に条件を切り替えたとき ω が 0 になってしまう）
        }

        /// <summary>
        /// 設定（N）を変えたときに、角速度の計算機を作り直します。
        /// </summary>
        public void CreateEstimator()
        {
            int frames = config != null ? config.velocityFrameCount : 5;
            _estimator = new AngularVelocityEstimator(frames);
            _unityTimeEstimator = new AngularVelocityEstimator(frames);
        }

        // =================================================================
        // メインの処理
        // =================================================================

        /// <summary>
        /// 1回分の計算を行い、カメラの向きを更新します。
        /// </summary>
        /// <param name="updateVelocity">true なら ω と s も更新する（LateUpdate のとき）</param>
        private void Step(bool updateVelocity)
        {
            if (config == null || headPose == null || viewCamera == null) return;

            // 設定ファイルの N が変わっていたら、角速度の計算機を作り直す
            if (_estimator == null || _estimator.FrameCount != Mathf.Max(1, config.velocityFrameCount))
            {
                CreateEstimator();
            }

            // ---- ① HMD の向きを読む ----
            if (!headPose.TryGetRotation(out Quaternion rawRotation)) return;

            float rawYaw = HighlightMapping.YawOf(rawRotation, _lastRawYaw); // HMD の生のヨー角
            _lastRawYaw = rawYaw;
            Pitch = HighlightMapping.PitchOf(rawRotation);

            // リセンターが必要なら、いまの向きを正面（r = 0, v = 0）にする
            if (_needsRecenter)
            {
                _startYawRaw = rawYaw;
                VirtualYaw = 0f;
                _estimator.Reset();
                Omega = 0f;
                ControlOmega = 0f;
                _omegaFilter?.Reset();
                _unityTimeEstimator.Reset();
                OmegaUnityTime = 0f;
                _lastUnitySampleTime = double.NegativeInfinity;
                _lastSampleTime = double.NegativeInfinity; // 次のフレームは必ず角速度の計算機に記録する
                _slopeSmoother?.Reset(); // s の平滑化も、次のフレームの目標にそのまま合わせて始め直す
                _rateLimiter?.Reset();
                _needsRecenter = false;
            }

            // ---- ② 実視線方向 r を求める ----
            // 「開始時の向き」から「いまの向き」への角度差。DeltaAngle で -180〜180 に収まる。
            float r = Mathf.DeltaAngle(_startYawRaw, rawYaw);
            RealYaw = r;

            // ---- ③ 角速度 ω を求める（1フレームに1回）----
            if (updateVelocity)
            {
                // 【ω の時刻をどれにするか】
                // ・HMD を使っているとき：r と同じ「表示時刻」（HMD が報告する画面の更新の速さから組み立てる。
                //   Core/DisplayClock.cs）。r は「その絵が表示される予定の時刻」の頭の向きなので、時刻もそろえる。
                //   描画が間に合わないフレームでは、表示が画面の更新の数回分先になり r もその分先へ進むが、
                //   表示時刻も同じだけ進むので ω が跳ねない（2026-12-11 の調査）。
                // ・模擬操作・カメラ挙動チェックの自動再生：Time.timeAsDouble（ゲーム開始からの「ゲーム内時間」）。
                //   スロー再生（Time.timeScale を 0.25 などにする）では、ゲーム内時間がゆっくり進むので、
                //   映像はゆっくりでも ω は「本来の速さ」で計算されます。
                bool useDisplayTime = headPose.IsHmdActive;
                if (useDisplayTime != UsesDisplayTime)
                {
                    // 時刻の基準が変わった（HMD をつないだ・外した）ので、角速度の計算はやり直す
                    _estimator.Reset();
                    Omega = 0f;
                    _omegaFilter?.Reset();
                    _lastSampleTime = double.NegativeInfinity;
                    _slopeSmoother?.Reset(); // 時刻の基準が変わるので、s の平滑化も始め直す
                    _rateLimiter?.Reset();
                    UsesDisplayTime = useDisplayTime;
                }

                double now;
                if (useDisplayTime)
                {
                    if (!_displayClock.Started) _displayClock.Start(Time.unscaledTimeAsDouble);
                    float? refresh = XRFrameStats.TryGetRefreshRate(out float hz) ? hz : (float?)null;
                    now = _displayClock.Advance(refresh, Time.unscaledDeltaTime);
                }
                else
                {
                    _displayClock.Stop();
                    now = Time.timeAsDouble;
                }

                // 時刻が進んでいないフレーム（カメラ挙動チェックの一時停止中など）では、
                // 角速度の計算機に記録せず、ω は前の値のまま保ちます。
                // もし記録してしまうと「同じ時刻のデータ」ばかりになって速さが計算できなくなり、
                // ω = 0 → s = 1 となって、止めているはずなのに視界が動いてしまいます。
                if (now > _lastSampleTime)
                {
                    _estimator.AddSample(now, r);
                    Omega = _estimator.Omega;
                    OmegaTime = now;
                    _lastSampleTime = now;
                }

                // 確認用：修正前と同じ Unity の時刻でも ω を求めておく（ログで比べるため。制御には使わない）
                double unityNow = Time.timeAsDouble;
                if (unityNow > _lastUnitySampleTime)
                {
                    _unityTimeEstimator.AddSample(unityNow, r);
                    OmegaUnityTime = _unityTimeEstimator.Omega;
                    _lastUnitySampleTime = unityNow;
                }

                // ---- ④ 傾き s を決める ----
                // ω が同じでも、一時停止中に条件を切り替えたときに s が変わるように、毎フレーム計算し直す
                ControlOmega = FilterOmega(Omega);
                SlopeTarget = ComputeSlope(ControlOmega);
                // 動的制御で slopeSmoothingSeconds > 0 のときだけ、s の変化を滑らかにする（それ以外は SlopeTarget のまま）
                // 上限 L があるとき（L の比較の試行）は、s の変化の速さも抑える
                Slope = LimitSlope(SmoothSlope(SlopeTarget));
            }

            // ---- ⑤ 仮想視線方向 v を求める ----
            VirtualYaw = ComputeVirtualYaw(r);

            // ---- ⑥ カメラを v の方向に向ける ----
            // ヨー方向に (v − r − 開始時の向き) だけ回してから、HMD の回転をかける。
            //   → カメラの左右の向き ＝ 開始時の向き + r + (v − r − 開始時の向き) ＝ v
            // Quaternion.AngleAxis(角度, 軸) は「軸のまわりに角度だけ回す回転」を作る関数。
            // クォータニオン同士の掛け算 A * B は「B の回転をしてから A の回転をする」という意味。
            float yawCorrection = VirtualYaw - r - _startYawRaw;
            viewCamera.localRotation = Quaternion.AngleAxis(yawCorrection, Vector3.up) * rawRotation;
        }

        /// <summary>
        /// 設定（または O キー）でオンのとき、ω の細かい揺れを One Euro フィルタで取ります（Core/OneEuroFilter.cs）。
        /// ω は条件に関係なく求めているので、どの条件でもかけ続けます。
        /// </summary>
        private float FilterOmega(float omega)
        {
            if (!OmegaFilterEnabled)
            {
                _omegaFilter = null; // 次にオンにしたときは、そのときの ω から始める
                return omega;
            }

            if (_omegaFilter == null || !Mathf.Approximately(_omegaFilter.MinCutoff, config.oneEuroMinCutoff) ||
                !Mathf.Approximately(_omegaFilter.Beta, config.oneEuroBeta))
            {
                _omegaFilter = new OneEuroFilter(config.oneEuroMinCutoff, config.oneEuroBeta);
            }
            return _omegaFilter.Step(omega, OmegaTime);
        }

        /// <summary>
        /// 動的制御のとき、設定の時定数 τ（slopeSmoothingSeconds）で s の変化を滑らかにします（Core/SlopeSmoother.cs）。
        /// τ = 0 や動的制御以外のときは、平滑化せずに目標をそのまま返します。
        /// 平滑化の時刻には、ω を求めたときの時刻（OmegaTime）を使います（r・ω と同じ時計）。
        /// </summary>
        private float SmoothSlope(float target)
        {
            float tau = SmoothingOverride ?? config.slopeSmoothingSeconds;
            if (condition != ViewingCondition.DynamicControl || tau <= 0f)
            {
                _slopeSmoother = null; // 次に使うときは、目標に合わせて始め直す
                return target;
            }

            if (_slopeSmoother == null || !Mathf.Approximately(_slopeSmoother.TimeConstant, tau))
            {
                _slopeSmoother = new SlopeSmoother(tau);
            }
            return _slopeSmoother.Step(target, OmegaTime);
        }

        /// <summary>
        /// 動的制御で上限 L（RateLimitOverride）があるとき、s の変化の速さを L までにします（Core/SlopeRateLimiter.cs）。
        /// </summary>
        private float LimitSlope(float target)
        {
            float rate = RateLimitOverride ?? 0f;
            if (condition != ViewingCondition.DynamicControl || rate <= 0f)
            {
                _rateLimiter = null; // 次に使うときは、目標に合わせて始め直す
                return target;
            }

            if (_rateLimiter == null || !Mathf.Approximately(_rateLimiter.RatePerSecond, rate))
            {
                _rateLimiter = new SlopeRateLimiter(rate);
            }
            return _rateLimiter.Step(target, OmegaTime);
        }

        /// <summary>
        /// 条件に応じて傾き s を決めます。
        /// </summary>
        private float ComputeSlope(float omega)
        {
            switch (condition)
            {
                case ViewingCondition.NoControl:
                    return 1f; // 制御なし
                case ViewingCondition.FixedControl:
                    return config.SRef; // 元にした研究：常に s_ref
                case ViewingCondition.DynamicControl:
                    // 標準角速度 ω_std 以上では元研究と同じ（s_ref）。遅いと弱くなり、左の節点より遅いと制御なし
                    return HighlightMapping.SlopeFromOmega(omega, config.OmegaStd, config.SRef, CurrentInfluence);
                default:
                    return 1f;
            }
        }

        /// <summary>
        /// 条件に応じて仮想視線方向 v を計算します。
        /// </summary>
        /// <param name="r">実視線方向 r [度]</param>
        private float ComputeVirtualYaw(float r)
        {
            switch (condition)
            {
                case ViewingCondition.NoControl:
                    // 通常のVR視聴：v = r
                    return r;

                case ViewingCondition.FixedControl:
                    // 元にした研究：s = s_ref 固定の絶対写像
                    return HighlightMapping.MapAbsolute(r, CurrentPhi, config.W, config.SRef, config.L);

                case ViewingCondition.DynamicControl:
                    // 本研究：s = s(ω) の絶対写像   v = F(r; s(ω))
                    // ※ 頭を急に止めると ω が下がって s が大きくなり、r が同じでも v が少し戻る（既知の挙動。実験前に口頭で注意する）
                    // 幅は CurrentWidth：v で固定なら w のまま、r で固定なら傾きに応じて変わる
                    return HighlightMapping.MapAbsolute(r, CurrentPhi, CurrentWidth, Slope, config.L);

                default:
                    return r;
            }
        }
    }
}
