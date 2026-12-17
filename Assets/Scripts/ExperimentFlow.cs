// =====================================================================
// ExperimentFlow.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   実験全体の「進行役」です。被験者ID の入力から、各セット・各試行の進行、終了までを管理します。
//   試行の並び（どの条件・どのパターンを、どの順番で、左右どちらで行うか）は ExperimentPlan.cs が作ります。
//
// 【実験の組み立て】
//   ・条件     … 先行研究の制御（制御一定）1つ ＋ 動的制御を影響度 k ごとに n 個（計 n+1 個）
//   ・パターン … 参加者に何を見てもらうか（見どころの鑑賞 / 見どころより手前の鑑賞 / 見どころより奥の鑑賞）
//   ・セット   … 同じ条件・同じパターンの試行のまとまり（初期値：右左交互に 6 試行）
//                セットが終わるたびに、HMD を外してアンケートに答えてもらう（3パターン × (n+1) 条件）
//   ・試行     … 「正面を向く → 合図で開始 → 対象を見る → 正面に戻る」の1回分
//
// 【試行の流れ（状態の移り変わり）】
//
//   [Setup 準備]  … PC 画面で被験者ID を入力して「実験を開始」
//        ↓
//   [Ready 待機] … VR 内に「次は右側の青い箱を見ます」などの指示を表示。オブジェクトは隠し、制御はかけない。
//        ↓ 実験者が Space キー
//   [Running 試行中] … リセンターして、その試行の条件・見どころの方向・影響度で視線方向制御をかける。
//                      オブジェクトを置いて表示する。ログを記録する。
//        ↓ 実験者が Space キー（被験者が鑑賞して正面に戻ったら。または制限時間）
//   （次の試行があれば Ready に戻る。セットの最後ならアンケートの案内も出す。全部終わったら↓）
//   [Finished 終了]
//
//   このように「いまどの状態か」によって処理を変える作り方を「状態機械（ステートマシン）」と呼びます。
//
// 【実験者のキー操作】
//   Space … 試行の開始 / 終了
//   R     … リセンター（いま向いている方向を正面にする）
//   O     … ω の揺れを取るフィルタ（One Euro）のオン・オフ（体験して比べる用）
//   1/2/3 … 待機中に、いまのセットの残りの試行の条件を強制的に変える（動作確認用）
//            1 = 通常（制御なし）、2 = 先行研究、3 = 動的制御（押すたびに影響度 k が次の値になる）
//
// 【体験のみ（記録を残さない）】
//   Setup 画面の「体験のみ」のボタンから、本番・k の比較・L の比較を、同じ流れで記録なしで体験できます。
//   ExperimentLogger.RecordingEnabled を false にして始め、Setup に戻ると true に戻します。
//
// 【試行の準備は他のモードでも使う】
//   Setup 画面から追加モード（頭の動きの計測など。Scripts/Modes/）も始められます。モードが動いている間は
//   実験の操作を受け付けず、実験者パネルはそのモードの画面になります。
//   PrepareTrialScene() / MeasureGaze() / ResetScene() は、影響度候補値評価モードでも使います
//   （同じ手順で試行を行うため）。
//
// 【他のファイルとの関係】
//   ExperimentPlan（試行の並び）、GazeDirectionController（条件・見どころの方向・影響度の切り替え、リセンター）、
//   ExperimentLogger（ログの保存）、TargetObject（配置・計測）、InstructionPanel（説明表示）を使います。
// =====================================================================

using System.Collections.Generic;
using System.Linq;
using DynamicHighlights.Core;
using DynamicHighlights.Util;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DynamicHighlights
{
    /// <summary>
    /// 実験の進行を管理するコンポーネントです。
    /// </summary>
    public class ExperimentFlow : MonoBehaviour
    {
        /// <summary>実験の状態</summary>
        public enum State
        {
            Setup,    // 被験者ID の入力待ち
            Ready,    // 試行の開始待ち
            Running,  // 試行中
            Finished, // 全試行が終了
        }

        // =================================================================
        // Inspector で設定する項目
        // =================================================================

        [Header("■ 参照（シーン作成メニューで自動設定されます）")]
        public ExperimentConfig config;
        public GazeDirectionController controller;
        public ExperimentLogger logger;
        public InstructionPanel instructionPanel;

        [Tooltip("鑑賞対象のオブジェクトの一覧（見どころ Highlight と、鑑賞対象 Object の2つ）")]
        public List<TargetObject> targets = new List<TargetObject>();

        [Header("■ 追加モード（シーン作成メニューで自動設定されます）")]
        [Tooltip("視界に固定した表示（カメラの子に置いたパネル）。追加モードで使います。")]
        public InstructionPanel headDisplay;

        [Tooltip("コントローラーの入力")]
        public ControllerInput controllerInput;

        [Tooltip("影響度候補値評価モード")]
        public CandidateEvaluationMode candidateMode;

        [Tooltip("線形の上限 L 候補値評価モード（無ければ実行時に自動で追加します）")]
        public RateLimitEvaluationMode rateLimitMode;

        [Tooltip("頭の動きの計測モード（標準角速度 ω_std と角加速度 α）")]
        public HeadMotionMeasurementMode measurementMode;

        [Tooltip("見回し方3パターンの計測モード（無ければ実行時に自動で追加します）")]
        public LookAroundMeasurementMode lookAroundMode;

        [Header("■ 被験者")]
        [Tooltip("被験者ID（例：P01）。数字の部分でパターンと条件の順番が決まります。")]
        public string participantId = "P01";

        // =================================================================
        // 内部の状態
        // =================================================================

        /// <summary>いまの状態</summary>
        public State CurrentState { get; private set; } = State.Setup;

        /// <summary>体験だけ（記録を残さない）で動いているか</summary>
        public bool IsTrialRun => logger != null && !logger.RecordingEnabled;

        /// <summary>いまの試行（または次に行う試行）。Setup 中は null</summary>
        public PlannedTrial CurrentTrial =>
            _trialIndex >= 0 && _trialIndex < _trials.Count ? _trials[_trialIndex] : null;

        /// <summary>この被験者の試行の数（練習を含む）</summary>
        public int TrialCount => _trials.Count;

        /// <summary>動いている追加モード（無ければ null）</summary>
        public ExperimentModeBase ActiveMode => Modes.FirstOrDefault(m => m != null && m.IsActive);

        private IEnumerable<ExperimentModeBase> Modes => new ExperimentModeBase[] { candidateMode, rateLimitMode, measurementMode, lookAroundMode };

        private List<PlannedTrial> _trials = new List<PlannedTrial>(); // この被験者の試行の一覧
        private int _trialIndex;      // いま何番目の試行か（0 から数える）
        private float _trialTime;     // 試行開始からの経過時間 [秒]
        private string _gazedTargetId = ""; // いま見ているオブジェクト
        private string _lastSavedMessage = "";
        private Vector2 _panelScroll; // 実験者パネルのスクロール位置

        // =================================================================
        // Unity が自動で呼ぶ関数
        // =================================================================

        private void Awake()
        {
            // 後から足したモードは、足す前に作ったシーンでも使えるように、無ければここで追加する
            if (rateLimitMode == null)
            {
                rateLimitMode = gameObject.AddComponent<RateLimitEvaluationMode>();
                rateLimitMode.flow = this;
            }
            if (lookAroundMode == null)
            {
                lookAroundMode = gameObject.AddComponent<LookAroundMeasurementMode>();
                lookAroundMode.flow = this;
            }
        }

        private void Start()
        {
            // 最初は制御なし。オブジェクトは隠しておく。
            ResetScene();
            if (headDisplay != null) headDisplay.Hide();
            ShowPreparingMessage();

            if (config != null && !config.IsValid(out string message))
            {
                Debug.LogError($"[ExperimentFlow] 設定ファイルに問題があります：{message}");
            }
        }

        /// <summary>
        /// 毎フレーム、実験者のキー操作を調べます。
        /// </summary>
        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;

            // R キー：リセンター（どの状態でも使える）
            if (keyboard.rKey.wasPressedThisFrame)
            {
                controller.Recenter();
            }

            // O キー：ω の揺れを取るフィルタ（One Euro）のオン・オフ（体験して比べる用。どの状態でも使える）
            if (keyboard.oKey.wasPressedThisFrame && GUIUtility.keyboardControl == 0) // 被験者ID などの入力中は切り替えない
            {
                controller.OmegaFilterOverride = !controller.OmegaFilterEnabled;
            }

            // 追加モードが動いている間は、実験の操作は受け付けない（モードが自分で入力を読む）
            if (ActiveMode != null) return;

            switch (CurrentState)
            {
                case State.Ready:
                    if (keyboard.spaceKey.wasPressedThisFrame) StartTrial();
                    // 1/2/3 キー：いまのセットの残りの試行の条件を強制的に変える（動作確認用）
                    if (keyboard.digit1Key.wasPressedThisFrame) OverrideCondition(ViewingCondition.NoControl);
                    if (keyboard.digit2Key.wasPressedThisFrame) OverrideCondition(ViewingCondition.FixedControl);
                    if (keyboard.digit3Key.wasPressedThisFrame) OverrideCondition(ViewingCondition.DynamicControl);
                    break;

                case State.Running:
                    if (keyboard.spaceKey.wasPressedThisFrame) EndTrial();
                    break;
            }
        }

        /// <summary>
        /// LateUpdate：GazeDirectionController の計算（実行順 -100）が終わった後に呼ばれるので、
        /// このフレームの最新の値で計測とログ記録ができます。
        /// </summary>
        private void LateUpdate()
        {
            if (CurrentState != State.Running) return;

            _trialTime += Time.deltaTime;

            // ① どのオブジェクトを見ているかを調べる
            _gazedTargetId = MeasureGaze(_trialTime);

            // ② ログに1行書く
            logger.LogFrame(_trialTime, _gazedTargetId);

            // ③ 制限時間があれば、時間が来たら自動で終了
            if (config.trialDurationSeconds > 0f && _trialTime >= config.trialDurationSeconds)
            {
                EndTrial();
            }
        }

        // =================================================================
        // 実験の進行
        // =================================================================

        /// <summary>正面の説明パネルに「準備中」を表示します。</summary>
        public void ShowPreparingMessage()
        {
            instructionPanel.Show("実験の準備中です。\nしばらくお待ちください。");
        }

        /// <summary>
        /// 実験を開始します（被験者ID を確定し、試行の一覧を作る）。
        /// </summary>
        public void BeginExperiment()
        {
            logger.RecordingEnabled = true;
            StartExperiment();
        }

        /// <summary>本番と同じ流れを、記録を残さずに始めます（体験用）。</summary>
        public void BeginTrialRun()
        {
            logger.RecordingEnabled = false;
            StartExperiment();
        }

        /// <summary>影響度 k・上限 L の比較を、記録を残さずに始めます（体験用）。</summary>
        public void BeginTrialRun(CandidateEvaluationMode mode)
        {
            StartMode(mode, record: false);
        }

        private void StartMode(ExperimentModeBase mode, bool record)
        {
            GUIUtility.keyboardControl = 0; // ID の入力欄の選択を外す（外さないと O キーが効かないまま）
            logger.RecordingEnabled = record;
            _lastSavedMessage = "";
            mode.Begin();
        }

        /// <summary>試行の流れを終えて、Setup 画面に戻ります。</summary>
        public void EndExperiment()
        {
            CurrentState = State.Setup;
            _trials.Clear();
            _trialIndex = 0;
            _lastSavedMessage = "";
            FinishTrialRun();
            ResetScene();
            ShowPreparingMessage();
        }

        /// <summary>
        /// 記録する状態に戻します。体験だけのときは、O キーで切り替えた ω のフィルタも設定の値に戻します
        /// （体験で入れたフィルタが、その後のデータを取る回に残らないように）。
        /// </summary>
        public void FinishTrialRun()
        {
            if (IsTrialRun) controller.OmegaFilterOverride = null;
            logger.RecordingEnabled = true;
        }

        private void StartExperiment()
        {
            GUIUtility.keyboardControl = 0; // ID の入力欄の選択を外す（外さないと O キーが効かないまま）
            _trials = ExperimentPlan.Build(participantId, config);

            _trialIndex = 0;
            _lastSavedMessage = "";
            EnterReady(previous: null);
        }

        /// <summary>
        /// 待機状態に入ります。VR 内に、次の試行で何を見るかを表示します。
        /// </summary>
        /// <param name="previous">直前に終わった試行（実験の最初なら null）</param>
        private void EnterReady(PlannedTrial previous)
        {
            CurrentState = State.Ready;
            ResetScene(); // 待機中は制御せず、オブジェクトも隠す

            PlannedTrial trial = CurrentTrial;

            // セットが変わるときの案内（前のセットが終わったら、アンケートに答えてもらう）
            string header = "";
            if (previous != null && previous.SetNumber != trial.SetNumber)
            {
                header = previous.IsPractice
                    ? "練習は終わりです。\n次から本番が始まります。\n\n"
                    : "このセットは終わりです。お疲れさまでした。\nHMD を外して、アンケートに答えてください。\n\n";
            }

            string setTitle = trial.IsPractice
                ? $"練習　{trial.TrialInSet} / {trial.TrialsInSet}"
                : $"セット {trial.SetNumber} / {SetCount}　試行 {trial.TrialInSet} / {trial.TrialsInSet}";

            instructionPanel.Show(
                header +
                $"【{setTitle}】\n" +
                DescribeInstruction(trial) +
                "\nこの表示が正面に見えるように体と顔を向けて、\n準備ができたら実験者に合図してください。");
        }

        /// <summary>被験者向けの「次に何を見るか」の文章</summary>
        public static string DescribeInstruction(PlannedTrial trial)
        {
            string target = trial.HasObject ? "「青い箱」" : "「見どころ（黄色い筒）」";
            return $"次は {ExperimentPlan.DescribeSide(trial.Side)}側 の {target} を見ます。";
        }

        /// <summary>本番のセットの数</summary>
        private int SetCount => _trials.Count == 0 ? 0 : _trials.Max(t => t.SetNumber);

        /// <summary>
        /// 試行を開始します（待機中に Space キーで呼ばれます。テストからも呼べるよう public にしています）。
        /// </summary>
        public void StartTrial()
        {
            if (CurrentState != State.Ready) return; // 待機中以外は何もしない

            PlannedTrial trial = CurrentTrial;

            PrepareTrialScene(trial);

            // ログの記録を開始
            logger.BeginTrial(participantId, trial);

            instructionPanel.Hide();
            _trialTime = 0f;
            CurrentState = State.Running;
        }

        /// <summary>
        /// 試行を終了します（試行中に Space キーまたは制限時間で呼ばれます）。
        /// </summary>
        public void EndTrial()
        {
            if (CurrentState != State.Running) return; // 試行中以外は何もしない

            PlannedTrial finished = CurrentTrial;
            logger.EndTrial(finished, VisibleTargets, _trialTime, config);
            _lastSavedMessage = IsTrialRun ? "" : $"保存しました：{logger.LastFramesFilePath}";

            _trialIndex++;
            if (_trialIndex < _trials.Count)
            {
                EnterReady(previous: finished);
            }
            else
            {
                CurrentState = State.Finished;
                ResetScene();
                instructionPanel.Show(
                    "すべての試行が終了しました。\nご協力ありがとうございました。\n\n" +
                    "HMD を外して、最後のアンケートに答えてください。");
            }
        }

        // =================================================================
        // 試行の準備と計測（影響度候補値評価モードでも使う）
        // =================================================================

        /// <summary>いま表示している（試行で使っている）オブジェクト</summary>
        public IEnumerable<TargetObject> VisibleTargets => targets.Where(t => t.IsVisible);

        /// <summary>
        /// 試行を始める準備をします。いま向いている方向を正面にし、その試行の条件・見どころの方向・影響度を設定して、
        /// オブジェクトを置いて表示します。
        /// </summary>
        public void PrepareTrialScene(PlannedTrial trial)
        {
            // ① いま向いている方向を正面にし、この試行の見どころの方向と条件を設定
            controller.Recenter();
            Time.timeScale = 1f; // カメラ挙動チェックのスロー再生が残っていても、本番は必ず等速にする
            controller.PhiOverride = trial.HighlightYaw;
            controller.InfluenceOverride = trial.Influence;
            controller.WidthReferenceOverride = trial.WidthReference; // 幅を v と r のどちらで固定するか
            // 固定の上限 L（本実験と k の比較の動的制御）。L の比較の試行は値が決まっているので、そのまま使う
            if (!trial.RateLimit.HasValue && trial.Condition == ViewingCondition.DynamicControl && config.fixedRateLimit > 0f)
            {
                trial.RateLimit = config.fixedRateLimit; // 記録（ファイル名・まとめ）にも残る
            }
            controller.RateLimitOverride = trial.RateLimit;
            controller.SmoothingOverride = trial.RateLimit.HasValue ? 0f : (float?)null; // 上限 L をかけるときは τ を使わない
            controller.SetCondition(trial.Condition);

            // ② オブジェクトを置いて表示する
            foreach (TargetObject target in targets)
            {
                bool isHighlight = target.targetId == ExperimentPlan.HighlightTargetId;
                bool used = isHighlight || trial.HasObject;
                target.SetVisible(used);
                if (!used) continue;

                target.PlaceAtYaw(isHighlight ? trial.HighlightYaw : trial.ObjectYaw);
                target.ResetMeasurement();
            }
        }

        /// <summary>
        /// どのオブジェクトを見ているかを調べ、表示中のオブジェクトの計測を進めます。
        /// </summary>
        /// <param name="trialTime">試行開始からの時間 [秒]</param>
        /// <returns>見ているオブジェクトの ID（見ていなければ空文字）</returns>
        public string MeasureGaze(float trialTime)
        {
            Transform cameraTransform = controller.viewCamera;

            // 表示中のオブジェクトの中で、視野の中心に一番近いものを探す
            TargetObject closest = null;
            float closestAngle = float.MaxValue;
            foreach (TargetObject target in VisibleTargets)
            {
                float angle = target.AngleFromView(cameraTransform);
                if (angle < closestAngle)
                {
                    closestAngle = angle;
                    closest = target;
                }
            }

            // しきい値以内なら「見ている」
            TargetObject gazed = closestAngle <= config.gazeAngleThreshold ? closest : null;

            foreach (TargetObject target in VisibleTargets)
            {
                target.Measure(target == gazed, Time.deltaTime, trialTime, config.highlightGazedTarget);
            }

            return gazed != null ? gazed.targetId : "";
        }

        /// <summary>
        /// 試行をしていないときの状態に戻します（制御なし、上書きの値を消す、オブジェクトを隠す）。
        /// </summary>
        public void ResetScene()
        {
            controller.PhiOverride = null;
            controller.InfluenceOverride = null;
            controller.WidthReferenceOverride = null;
            controller.RateLimitOverride = null;
            controller.SmoothingOverride = null;
            controller.SetCondition(ViewingCondition.NoControl);
            foreach (TargetObject target in targets) target.SetVisible(false);
        }

        // =================================================================
        // 動作確認用
        // =================================================================

        /// <summary>
        /// 待機中に、いまのセットの残りの試行の条件を強制的に変えます（動作確認用）。
        /// </summary>
        private void OverrideCondition(ViewingCondition condition)
        {
            float? influence = null;
            if (condition == ViewingCondition.DynamicControl)
            {
                // 押すたびに、本番で使う影響度の一覧の次の値にする
                float[] values = config.experimentInfluences;
                PlannedTrial now = CurrentTrial;
                int index = now.Condition == ViewingCondition.DynamicControl && now.Influence.HasValue
                    ? System.Array.FindIndex(values, k => Mathf.Approximately(k, now.Influence.Value))
                    : -1;
                influence = values[(index + 1) % values.Length];
            }

            int setNumber = CurrentTrial.SetNumber;
            for (int i = _trialIndex; i < _trials.Count && _trials[i].SetNumber == setNumber; i++)
            {
                _trials[i].Condition = condition; // PlannedTrial は class なので、直接書き換えられる
                _trials[i].Influence = influence;
            }
            Debug.Log($"[ExperimentFlow] セット {setNumber} の残りの試行の条件を {DescribeCondition(condition, influence)} に変更しました。");
        }

        // =================================================================
        // 実験者用の操作パネル（PC 画面にだけ表示。HMD の中には映らない）
        // =================================================================

        // OnGUI は Unity の古い UI の仕組み（IMGUI）で、毎フレーム画面に直接ボタンや文字を描きます。
        // 見た目は簡素ですが、少ないコードで操作パネルが作れるので実験者用に使っています。
        private void OnGUI()
        {
            GUI.skin.font = JapaneseFont.Get();
            GUI.skin.label.fontSize = 16;
            GUI.skin.button.fontSize = 16;
            GUI.skin.textField.fontSize = 16;

            GUILayout.BeginArea(new Rect(10, 10, 460, Screen.height - 20), GUI.skin.box);
            // 画面が小さいと下が切れるので、はみ出すときは縦にスクロールできるようにする（横は出さない）
            _panelScroll = GUILayout.BeginScrollView(_panelScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
            DrawPanelContents();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawPanelContents()
        {
            GUILayout.Label("<b>実験者パネル</b>", new GUIStyle(GUI.skin.label) { richText = true, fontSize = 18 });
            DrawOmegaFilterState(); // スクロールしなくても見えるように、いちばん上に出す
            if (config != null)
            {
                GUILayout.Label("固定の上限 L（本実験・k の比較）：" +
                                (config.fixedRateLimit > 0f ? $"{config.fixedRateLimit:0.###} /秒" : "なし"),
                    new GUIStyle(GUI.skin.label) { fontSize = 14 });
            }

            if (IsTrialRun)
            {
                var banner = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
                banner.normal.textColor = Color.yellow;
                GUILayout.Label("体験のみ：記録は残りません", banner);
            }

            // 追加モードが動いている間は、そのモードの画面を出す
            ExperimentModeBase active = ActiveMode;
            if (active != null)
            {
                active.DrawPanel();
                GUILayout.Space(8);
                if (GUILayout.Button("このモードを終了（Setup に戻る）", GUILayout.Height(32))) active.End();
                return;
            }

            switch (CurrentState)
            {
                case State.Setup:
                    DrawSetupPanel();
                    break;

                case State.Ready:
                case State.Running:
                    DrawTrialPanel();
                    if (IsTrialRun && GUILayout.Button("体験を終了（Setup に戻る）", GUILayout.Height(32))) EndExperiment();
                    break;

                case State.Finished:
                    GUILayout.Label("全試行が終了しました。最後のアンケートをお願いします。");
                    GUILayout.Label(IsTrialRun ? "記録はしていません。" : $"データの保存先：\n{logger.OutputDirectory}");
                    if (GUILayout.Button(IsTrialRun ? "Setup に戻る" : "次の被験者へ（Setup に戻る）", GUILayout.Height(32)))
                    {
                        EndExperiment();
                    }
                    break;
            }

            if (_lastSavedMessage != "")
            {
                GUILayout.Space(8);
                GUILayout.Label(_lastSavedMessage, new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true });
            }

            GUILayout.Space(8);
            GUILayout.Label("Space：開始/終了　R：リセンター\n1/2/3：このセットの条件を変更（待機中・動作確認用）\nH：デバッグ表示の切り替え",
                new GUIStyle(GUI.skin.label) { fontSize = 13 });
        }

        /// <summary>ω のフィルタがオンかオフかを出します（切り替えたまま忘れないように、オンのときは色を変える）。</summary>
        private void DrawOmegaFilterState()
        {
            bool on = controller.OmegaFilterEnabled;
            var style = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = on ? FontStyle.Bold : FontStyle.Normal };
            if (on) style.normal.textColor = Color.yellow;
            GUILayout.Label($"ω フィルタ（One Euro）：{(on ? "オン" : "オフ")}　O キーで切り替え", style);
        }

        private void DrawSetupPanel()
        {
            GUILayout.Label("被験者ID を入力して「実験を開始」を押してください。");
            GUILayout.BeginHorizontal();
            GUILayout.Label("被験者ID", GUILayout.Width(90)); // 評価モードでは評価者ID として使う
            participantId = GUILayout.TextField(participantId, GUILayout.Width(150));
            GUILayout.EndHorizontal();

            // この被験者の順番（パターンごとに、その中の条件の順番）
            ViewingPattern[] patterns = ExperimentPlan.GetPatternOrder(participantId);
            var small = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            GUILayout.Label($"動的制御：{ExperimentPlan.DescribeWidthReference(config.widthReference)}　" +
                            $"ω_std = {config.OmegaStd:F0}°/秒（ExperimentConfig で変更）", small);
            GUILayout.Label("順番：");
            for (int p = 0; p < patterns.Length; p++)
            {
                ConditionSpec[] conditions = ExperimentPlan.GetConditionOrder(participantId, p, config);
                GUILayout.Label($"　{p + 1}. {ExperimentPlan.DescribePattern(patterns[p])}：" +
                                string.Join(" → ", conditions.Select(c => ShortCondition(c.Condition, c.Influence))), small);
            }
            if (GUILayout.Button("実験を開始", GUILayout.Height(36))) BeginExperiment();

            // 体験のみ：本番・k の比較・L の比較と同じ流れを、記録を残さずに行う
            GUILayout.Space(12);
            GUILayout.Label("体験のみ（流れは同じで、記録を一切残さない）：");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("本番の流れ", GUILayout.Height(32))) BeginTrialRun();
            foreach (CandidateEvaluationMode mode in new[] { candidateMode, rateLimitMode })
            {
                if (mode == null) continue;
                if (!GUILayout.Button(mode == rateLimitMode ? "L の比較" : "k の比較", GUILayout.Height(32))) continue;
                string reason = mode.NotReadyReason;
                if (reason == "") BeginTrialRun(mode);
                else _lastSavedMessage = reason;
            }
            GUILayout.EndHorizontal();

            // 追加モード（標準角速度の測定など）
            GUILayout.Space(12);
            GUILayout.Label("追加モード：");
            bool anyMode = false;
            foreach (ExperimentModeBase mode in Modes)
            {
                if (mode == null) continue;
                anyMode = true;
                if (GUILayout.Button(mode.ModeName + "モードを開始", GUILayout.Height(28)))
                {
                    string reason = mode.NotReadyReason;
                    if (reason == "") StartMode(mode, record: true);
                    else _lastSavedMessage = reason;
                }
            }
            if (!anyMode)
            {
                GUILayout.Label("追加モードの部品が無いシーンです。「実験シーンを作成」で作り直してください。", small);
            }
        }

        /// <summary>実験者が口頭で伝える「何を見るか」を、大きく表示します。</summary>
        public static void DrawSpokenTarget(PlannedTrial trial)
        {
            GUILayout.Label($"指示：「{ExperimentPlan.DescribeSpokenTarget(trial)}」を見てください",
                new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, wordWrap = true });
        }

        private void DrawTrialPanel()
        {
            PlannedTrial trial = CurrentTrial;
            DrawSpokenTarget(trial);
            GUILayout.Label($"被験者：{participantId}　通し {trial.Number}/{_trials.Count}");
            GUILayout.Label(trial.IsPractice
                ? $"練習　{trial.TrialInSet}/{trial.TrialsInSet}"
                : $"セット {trial.SetNumber}/{SetCount}　試行 {trial.TrialInSet}/{trial.TrialsInSet}");
            GUILayout.Label($"パターン：{ExperimentPlan.DescribePattern(trial.Pattern)}");
            GUILayout.Label($"条件：{DescribeCondition(trial.Condition, trial.Influence)}" +
                            (trial.Condition == ViewingCondition.DynamicControl && trial.WidthReference == WidthReference.Real
                                ? "（w を r で固定）" : ""));
            GUILayout.Label($"向き：{ExperimentPlan.DescribeSide(trial.Side)}　見どころ {trial.HighlightYaw:F0}°" +
                            (trial.HasObject ? $"　青い箱 {trial.ObjectYaw:F0}°" : ""));

            if (CurrentState == State.Ready)
            {
                GUILayout.Label("状態：待機中（被験者が正面を向いたら Space で開始）");
                if (trial.TrialInSet == 1 && !trial.IsPractice && trial.SetNumber > 1)
                {
                    GUILayout.Label("※ 前のセットのアンケートが終わってから始めてください",
                        new GUIStyle(GUI.skin.label) { fontSize = 14 });
                }
            }
            else
            {
                GUILayout.Label($"状態：試行中 {_trialTime:F1} 秒（鑑賞して正面に戻ったら Space で終了）");
                GUILayout.Label($"注視中：{(_gazedTargetId == "" ? "なし" : _gazedTargetId)}");
                foreach (TargetObject target in VisibleTargets)
                {
                    string reached = target.FirstReachTime >= 0f ? $"{target.FirstReachTime:F1}秒で到達" : "未到達";
                    GUILayout.Label($"　{target.displayName}：{reached}　注視 {target.DwellTime:F1}秒");
                }
            }
        }

        /// <summary>条件の日本語名を返します。</summary>
        public static string DescribeCondition(ViewingCondition condition)
        {
            switch (condition)
            {
                case ViewingCondition.NoControl: return "通常（制御なし）";
                case ViewingCondition.FixedControl: return "先行研究（制御一定）";
                case ViewingCondition.DynamicControl: return "動的制御（本研究）";
                default: return condition.ToString();
            }
        }

        /// <summary>条件の日本語名を、影響度 k も付けて返します。</summary>
        public static string DescribeCondition(ViewingCondition condition, float? influence)
        {
            string name = DescribeCondition(condition);
            if (condition != ViewingCondition.DynamicControl || !influence.HasValue) return name;
            return $"{name} k = {influence.Value:0.#####}";
        }

        /// <summary>条件の短い名前（実験者パネルの一覧用）</summary>
        private static string ShortCondition(ViewingCondition condition, float? influence)
        {
            switch (condition)
            {
                case ViewingCondition.NoControl: return "通常";
                case ViewingCondition.FixedControl: return "先行研究";
                default: return $"動的 k={influence:0.#####}";
            }
        }
    }
}
